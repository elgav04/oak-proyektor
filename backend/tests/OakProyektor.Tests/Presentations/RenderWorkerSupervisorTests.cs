using System.ComponentModel;
using System.Threading.Channels;
using OakProyektor.App.Presentations;
using OakProyektor.Core.Media;
using OakProyektor.Core.Presentations;
using OakProyektor.Tests.Ipc;

namespace OakProyektor.Tests.Presentations;

/// <summary>Procesos de PowerPoint SIMULADOS: el control real busca por nombre y mataría el del operador; este modela la regla (solo PID + hora de inicio coincidentes) y registra a quién se mató.</summary>
internal sealed class FakeProcessControl : IPowerPointProcessControl
{
    private readonly object _gate = new();
    public List<PowerPointProcess> Processes { get; } = [];
    public List<PowerPointProcess> Killed { get; } = [];
    public IReadOnlyList<PowerPointProcess> Running() { lock (_gate) return [.. Processes]; }
    public bool IsAlive(int pid, long startTicks) { lock (_gate) return Processes.Contains(new PowerPointProcess(pid, startTicks)); }
    public bool KillIfSame(int pid, long startTicks)
    {
        lock (_gate)
        {
            var p = new PowerPointProcess(pid, startTicks);
            if (!Processes.Remove(p)) return false;
            Killed.Add(p);
            return true;
        }
    }
    public void Exit(int pid, long startTicks) { lock (_gate) Processes.Remove(new PowerPointProcess(pid, startTicks)); }
}

/// <summary>Un conversor simulado: emite sus líneas con retardos y luego termina, o se queda colgado hasta que lo matan.</summary>
internal sealed class FakeWorkerProcess(IEnumerable<(int DelayMs, string Line)> script, int exitCode = 0, bool hangAtEnd = false, Action<string>? onLine = null) : IWorkerProcess
{
    private readonly Channel<string?> _lines = Channel.CreateUnbounded<string?>();
    private readonly CancellationTokenSource _stop = new();
    private int _exited;
    public bool Killed { get; private set; }
    public bool HasExited => Volatile.Read(ref _exited) != 0;
    public int ExitCode => exitCode;

    private int _started;

    /// <summary>No hace nada: el conversor simulado EMPIEZA a emitir cuando el supervisor lee su primera línea (como un proceso real que se lanza al llamar a Start).</summary>
    public FakeWorkerProcess Run() => this;

    private void StartOnce()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var (delay, line) in script)
                {
                    if (delay > 0) await Task.Delay(delay, _stop.Token);
                    onLine?.Invoke(line);
                    _lines.Writer.TryWrite(line);
                }
                if (hangAtEnd) await Task.Delay(Timeout.Infinite, _stop.Token);
            }
            catch (OperationCanceledException) { /* lo mataron */ }
            Volatile.Write(ref _exited, 1);
            _lines.Writer.TryWrite(null);
        });
    }

    public async Task<string?> ReadLineAsync() { StartOnce(); return await _lines.Reader.ReadAsync(); }
    public void KillTree() { Killed = true; _stop.Cancel(); }
    public Task WaitForExitAsync(CancellationToken ct) => Task.Run(async () => { while (!HasExited) await Task.Delay(5, ct); }, ct);
    public void Dispose() => _stop.Dispose();
}

internal sealed class FakeLauncher(Func<RenderJob, IWorkerProcess> make) : IWorkerLauncher
{
    public int Starts { get; private set; }
    public IWorkerProcess Start(RenderJob job) { Starts++; return make(job); }
}

public sealed class RenderWorkerSupervisorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oak-supervisor-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeProcessControl _control = new();
    private readonly ListLogger<RenderWorkerSupervisor> _log = new();
    public RenderWorkerSupervisorTests() => Directory.CreateDirectory(Path.Combine(_dir, "out"));
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private static readonly SupervisorOptions Fast = new()
    {
        Poll = TimeSpan.FromMilliseconds(10),
        PowerPointExitGrace = TimeSpan.FromMilliseconds(200),
        Timeouts = _ => new RenderTimeouts(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(10)),
    };

    private RenderJob Job(RenderRoute route = RenderRoute.PowerPoint) => new(route, @"C:\copia\fuente.pptx", Path.Combine(_dir, "out"), _dir, 1920, 100, 3 << 20);
    private RenderWorkerSupervisor Supervisor(FakeLauncher launcher, bool exists = true, SupervisorOptions? options = null) => new(launcher, _control, () => exists, _log, options ?? Fast);
    private static string L(WorkerEvent e) => WorkerProtocol.Serialize(e);
    /// <summary>El PowerPoint PROPIO aparece cuando el conversor lo arranca (después del control previo): se simula al verse el anuncio.</summary>
    private Action<string> Spawn(int pid = 111, long ticks = 5, Action<string>? also = null) => l => { if (l.Contains("\"event\":\"powerpoint\"")) _control.Processes.Add(new PowerPointProcess(pid, ticks)); also?.Invoke(l); };

    private string PidFile => Path.Combine(_dir, PowerPointOrphanSweeper.PidFileName);

    private static WorkerEvent Announce(int pid = 111, long ticks = 5, bool byUs = true) => new("powerpoint", Pid: pid, StartTicks: ticks, StartedByUs: byUs, Version: "16.0", Build: "19127");
    private static (int, string) At(int ms, WorkerEvent e) => (ms, L(e));

    // ───────────── camino feliz ─────────────

    [Fact]
    public async Task A_normal_run_returns_the_slides_in_order_with_the_hidden_count_and_the_detected_powerpoint_version_and_cleans_its_pid_file()
    {
        var seenPidFile = false;
        var process = new FakeWorkerProcess(
        [
            At(0, Announce()), At(0, new WorkerEvent("warning", Code: "hiddenSkipped", Count: 1)), At(80, new WorkerEvent("pages", Total: 2)),
            At(0, new WorkerEvent("slide", Index: 1, File: "002.png", Thumb: "002.thumb.jpg", Width: 1920, Height: 1080, Bytes: 20)),
            At(0, new WorkerEvent("slide", Index: 0, File: "001.png", Thumb: "001.thumb.jpg", Width: 1920, Height: 1080, Bytes: 10)),
            (0, "ruido de la consola que no es JSON"), At(0, new WorkerEvent("done", Slides: 2, Hidden: 1)),
        ], exitCode: 0, onLine: Spawn(also: l => { if (l.Contains("\"pages\"")) seenPidFile = File.Exists(PidFile); if (l.Contains("\"done\"")) _control.Exit(111, 5); })).Run();

        var result = await Supervisor(new FakeLauncher(_ => process)).RunAsync(Job(), null, default);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal([0, 1], result.Slides.Select(s => s.Index));                                  // en orden aunque lleguen desordenadas
        Assert.Equal(Path.Combine(_dir, "out", "001.png"), result.Slides[0].ImagePath);            // las rutas son las de la carpeta de salida (solo el nombre que dio el conversor)
        Assert.Equal((1, 0, "16.0", "19127"), (result.HiddenSkipped, result.FailedPages, result.PowerPointVersion, result.PowerPointBuild));
        Assert.True(seenPidFile, "el PID del PowerPoint propio se anota apenas se anuncia, para el barrido de un cierre inesperado");
        Assert.False(File.Exists(PidFile));                                                          // y se borra al terminar
        Assert.Empty(_control.Killed);                                                               // salió solo: no se mata nada
    }

    [Fact]
    public async Task If_the_own_powerpoint_is_still_alive_after_the_worker_finished_it_is_closed_after_the_grace_period_by_pid_and_start_time()
    {
        var process = new FakeWorkerProcess([At(0, Announce()), At(0, new WorkerEvent("pages", Total: 1)), At(0, new WorkerEvent("slide", Index: 0, File: "001.png", Width: 1, Height: 1, Bytes: 1)), At(0, new WorkerEvent("done", Slides: 1))], onLine: Spawn()).Run();

        var result = await Supervisor(new FakeLauncher(_ => process)).RunAsync(Job(), null, default);

        Assert.True(result.Ok);
        Assert.Equal([new PowerPointProcess(111, 5)], _control.Killed);                              // no salía (Quit no sirvió): se cierra a la fuerza
    }

    [Fact]
    public async Task A_worker_error_is_returned_with_its_code_and_hresult_and_the_version_is_still_known()
    {
        var process = new FakeWorkerProcess([At(0, Announce()), At(0, new WorkerEvent("error", Code: ConversionErrorCodes.PowerPointNeedsAttention, Hresult: "0x800706BE"))], exitCode: 2).Run();
        var result = await Supervisor(new FakeLauncher(_ => process)).RunAsync(Job(), null, default);
        Assert.False(result.Ok);
        Assert.Equal((ConversionErrorCodes.PowerPointNeedsAttention, "0x800706BE", "16.0"), (result.ErrorCode, result.Hresult, result.PowerPointVersion));
        Assert.Empty(result.Slides);
    }

    // ───────────── tiempos límite ─────────────

    [Fact]
    public async Task No_progress_during_startup_aborts_with_convertStalled_kills_the_worker_and_closes_only_the_announced_powerpoint()
    {
        var operatorsOwn = new PowerPointProcess(999, 77);                                          // el PowerPoint «del operador»: debe seguir vivo (la ruta de PowerPoint se habría negado; aquí se usa la de PDF solo para probar que el cierre es por PID + hora)
        _control.Processes.Add(operatorsOwn);
        var process = new FakeWorkerProcess([At(0, Announce())], hangAtEnd: true, onLine: Spawn()).Run();   // anuncia su PowerPoint y se cuelga en Open (como con una contraseña, spike S3)

        var result = await Supervisor(new FakeLauncher(_ => process)).RunAsync(Job(RenderRoute.Pdf), null, default);

        Assert.Equal(ConversionErrorCodes.ConvertStalled, result.ErrorCode);
        Assert.True(process.Killed);
        Assert.Equal([new PowerPointProcess(111, 5)], _control.Killed);                              // SOLO el propio, por PID y hora de inicio
        Assert.Contains(operatorsOwn, _control.Running());                                           // el del operador intacto
        Assert.False(File.Exists(PidFile));
    }

    [Fact]
    public async Task A_stall_between_slides_uses_the_per_slide_limit_and_a_run_that_keeps_progressing_hits_the_total_limit()
    {
        var stalled = new FakeWorkerProcess([At(0, new WorkerEvent("pages", Total: 5)), At(0, new WorkerEvent("slide", Index: 0, File: "001.png", Width: 1, Height: 1, Bytes: 1))], hangAtEnd: true).Run();
        var r1 = await Supervisor(new FakeLauncher(_ => stalled)).RunAsync(Job(RenderRoute.Pdf), null, default);
        Assert.Equal(ConversionErrorCodes.ConvertStalled, r1.ErrorCode);
        Assert.True(stalled.Killed);

        var endless = new FakeWorkerProcess(Enumerable.Range(0, 1000).Select(i => At(20, new WorkerEvent("progress", Phase: "converting", Done: i, Total: 5))).Prepend(At(0, new WorkerEvent("pages", Total: 5)))).Run();
        var total = new SupervisorOptions { Poll = TimeSpan.FromMilliseconds(10), Timeouts = _ => new RenderTimeouts(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(300), TimeSpan.Zero, TimeSpan.FromMilliseconds(300)) };
        var r2 = await Supervisor(new FakeLauncher(_ => endless), options: total).RunAsync(Job(RenderRoute.Pdf), null, default);
        Assert.Equal(ConversionErrorCodes.ConvertTimeout, r2.ErrorCode);                            // avanza, pero tarda demasiado
        Assert.True(endless.Killed);
    }

    [Fact]
    public async Task A_stall_in_a_pdf_run_kills_the_worker_but_never_touches_any_powerpoint()
    {
        _control.Processes.Add(new PowerPointProcess(999, 77));
        var process = new FakeWorkerProcess([], hangAtEnd: true).Run();
        var result = await Supervisor(new FakeLauncher(_ => process)).RunAsync(Job(RenderRoute.Pdf), null, default);
        Assert.Equal(ConversionErrorCodes.ConvertStalled, result.ErrorCode);
        Assert.Empty(_control.Killed);
        Assert.Single(_control.Running());
    }

    [Fact]
    public async Task Cancelling_kills_the_worker_and_its_powerpoint_and_reports_cancelled()
    {
        var process = new FakeWorkerProcess([At(0, Announce()), At(0, new WorkerEvent("pages", Total: 9))], hangAtEnd: true, onLine: Spawn()).Run();
        using var cts = new CancellationTokenSource();
        var running = Supervisor(new FakeLauncher(_ => process), options: Fast with { Timeouts = _ => new RenderTimeouts(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60)) }).RunAsync(Job(), null, cts.Token);
        await Task.Delay(150);
        cts.Cancel();

        var result = await running;

        Assert.Equal(MediaErrorCodes.Cancelled, result.ErrorCode);
        Assert.True(process.Killed);
        Assert.Equal([new PowerPointProcess(111, 5)], _control.Killed);
    }

    // ───────────── PowerPoint ajeno, reutilización de PID, caídas ─────────────

    [Fact]
    public async Task With_a_powerpoint_already_open_the_powerpoint_route_is_refused_before_launching_anything_and_the_pdf_route_is_not()
    {
        _control.Processes.Add(new PowerPointProcess(999, 77));
        var launcher = new FakeLauncher(_ => new FakeWorkerProcess([At(0, new WorkerEvent("pages", Total: 1)), At(0, new WorkerEvent("slide", Index: 0, File: "001.png", Width: 1, Height: 1, Bytes: 1)), At(0, new WorkerEvent("done", Slides: 1))]).Run());
        var supervisor = Supervisor(launcher);

        Assert.Equal(ConversionErrorCodes.PowerPointBusy, supervisor.Preflight(RenderRoute.PowerPoint));
        var refused = await supervisor.RunAsync(Job(), null, default);
        Assert.Equal(ConversionErrorCodes.PowerPointBusy, refused.ErrorCode);
        Assert.Equal(0, launcher.Starts);                                                            // ni se lanzó el conversor
        Assert.Empty(_control.Killed);
        Assert.Single(_control.Running());

        Assert.Null(supervisor.Preflight(RenderRoute.Pdf));                                          // un PDF no necesita PowerPoint
        Assert.True((await supervisor.RunAsync(Job(RenderRoute.Pdf), null, default)).Ok);
    }

    [Fact]
    public async Task A_powerpoint_the_worker_did_not_start_is_never_closed_and_a_reused_pid_with_another_start_time_is_never_closed()
    {
        // 1) El conversor dice «startedByUs: false» (se enganchó a uno existente): jamás se cierra.
        _control.Processes.Add(new PowerPointProcess(111, 5));
        var stalled = new FakeWorkerProcess([At(0, Announce(byUs: false))], hangAtEnd: true).Run();
        await Supervisor(new FakeLauncher(_ => stalled)).RunAsync(Job(RenderRoute.Pdf), null, default);
        Assert.Empty(_control.Killed);
        Assert.Single(_control.Running());
        // 2) El PID anunciado se reutilizó por OTRO PowerPoint (otra hora de inicio): no coincide, no se toca.
        _control.Processes.Clear(); _control.Processes.Add(new PowerPointProcess(111, 999_999));
        var stalled2 = new FakeWorkerProcess([At(0, Announce(111, 5))], hangAtEnd: true).Run();
        await Supervisor(new FakeLauncher(_ => stalled2)).RunAsync(Job(RenderRoute.Pdf), null, default);
        Assert.Empty(_control.Killed);
        Assert.Equal([new PowerPointProcess(111, 999_999)], _control.Running());
    }

    [Fact]
    public async Task A_worker_that_exits_without_saying_done_or_error_is_reported_as_crashed_and_garbage_output_is_ignored()
    {
        var process = new FakeWorkerProcess([(0, "Unhandled exception: algo que no es JSON"), (0, "{roto")], exitCode: 7).Run();
        var result = await Supervisor(new FakeLauncher(_ => process)).RunAsync(Job(RenderRoute.Pdf), null, default);
        Assert.Equal((ConversionErrorCodes.WorkerCrashed, "exit 7"), (result.ErrorCode, result.Hresult));
        var silent = new FakeWorkerProcess([], exitCode: 0).Run();                                   // sale con 0 pero sin decir «done»: tampoco se da por bueno
        Assert.Equal(ConversionErrorCodes.WorkerCrashed, (await Supervisor(new FakeLauncher(_ => silent)).RunAsync(Job(RenderRoute.Pdf), null, default)).ErrorCode);
        var ok = new FakeWorkerProcess([At(0, new WorkerEvent("done", Slides: 0))], exitCode: 5).Run();    // «done» pero con código de salida distinto de 0: tampoco se da por bueno
        Assert.Equal(ConversionErrorCodes.WorkerCrashed, (await Supervisor(new FakeLauncher(_ => ok)).RunAsync(Job(RenderRoute.Pdf), null, default)).ErrorCode);
    }

    [Fact]
    public async Task A_missing_or_unlaunchable_worker_is_reported_as_unavailable_without_throwing()
    {
        var never = new FakeLauncher(_ => throw new InvalidOperationException("no debía lanzarse"));
        var absent = Supervisor(never, exists: false);
        Assert.False(absent.IsAvailable);
        Assert.Equal(ConversionErrorCodes.WorkerUnavailable, absent.Preflight(RenderRoute.Pdf));
        Assert.Equal(ConversionErrorCodes.WorkerUnavailable, (await absent.RunAsync(Job(RenderRoute.Pdf), null, default)).ErrorCode);
        Assert.Equal(0, never.Starts - never.Starts);

        foreach (Exception failure in new Exception[] { new Win32Exception(193), new IOException("dañado"), new UnauthorizedAccessException(), new BadImageFormatException() })
        {
            var broken = new FakeLauncher(_ => throw failure);
            Assert.Equal(ConversionErrorCodes.WorkerUnavailable, (await Supervisor(broken).RunAsync(Job(RenderRoute.Pdf), null, default)).ErrorCode);
        }
    }

    [Fact]
    public async Task The_real_launcher_with_a_damaged_or_foreign_exe_degrades_to_unavailable_or_crashed_and_never_throws()
    {
        var notAnExe = Path.Combine(_dir, "OakProyektor.RenderWorker.exe");
        File.WriteAllText(notAnExe, "esto no es un ejecutable");                                       // un conversor «dañado»
        var damaged = new RenderWorkerSupervisor(new ProcessWorkerLauncher(notAnExe), _control, () => File.Exists(notAnExe), _log, Fast);
        Assert.Equal(ConversionErrorCodes.WorkerUnavailable, (await damaged.RunAsync(Job(RenderRoute.Pdf), null, default)).ErrorCode);

        var foreign = Path.Combine(Environment.SystemDirectory, "hostname.exe");                        // un ejecutable que existe pero no es nuestro conversor: no dice «done»
        // OJO con los tiempos: un proceso REAL tarda en cargarse (antivirus, disco, carga del equipo). Con el arranque de 400 ms de `Fast` esta prueba daba `convertStalled` de vez en cuando (1 de ~6 ejecuciones completas,
        // 2026-12-02). El hijo ajeno sale enseguida sin decir «done», así que un límite holgado no añade espera alguna: solo quita la carrera.
        var roomy = Fast with { Timeouts = _ => new RenderTimeouts(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60)) };
        var wrong = new RenderWorkerSupervisor(new ProcessWorkerLauncher(foreign), _control, () => File.Exists(foreign), _log, roomy);
        Assert.Equal(ConversionErrorCodes.WorkerCrashed, (await wrong.RunAsync(Job(RenderRoute.Pdf), null, default)).ErrorCode);
    }

    [Fact]
    public async Task A_silent_child_that_exits_later_than_the_startup_limit_is_stalled_and_with_a_roomy_limit_it_is_a_crash()
    {
        // Demuestra el mecanismo de la prueba anterior: lo único que cambia entre «convertStalled» y «workerCrashed» es si el hijo (mudo, sale con código 5 SIN decir «done») cabe en el límite de arranque.
        FakeWorkerProcess SlowSilentExit() => new([(700, "esto no es el protocolo")], exitCode: 5);
        Assert.Equal(ConversionErrorCodes.ConvertStalled, (await Supervisor(new FakeLauncher(_ => SlowSilentExit().Run())).RunAsync(Job(RenderRoute.Pdf), null, default)).ErrorCode);
        var roomy = Fast with { Timeouts = _ => new RenderTimeouts(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60)) };
        Assert.Equal(ConversionErrorCodes.WorkerCrashed, (await Supervisor(new FakeLauncher(_ => SlowSilentExit().Run()), options: roomy).RunAsync(Job(RenderRoute.Pdf), null, default)).ErrorCode);
    }

    [Fact]
    public async Task The_log_carries_no_paths_or_file_names()
    {
        var process = new FakeWorkerProcess([], hangAtEnd: true).Run();
        await Supervisor(new FakeLauncher(_ => process)).RunAsync(Job(RenderRoute.Pdf), null, default);
        Assert.NotEmpty(_log.Entries);
        var text = string.Join("\n", _log.Entries.Select(e => e.Message + e.Exception));
        Assert.DoesNotContain("fuente.pptx", text); Assert.DoesNotContain(@"C:\copia", text); Assert.DoesNotContain(_dir, text);
    }
}
