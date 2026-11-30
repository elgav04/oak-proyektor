using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using OakProyektor.Core.Media;
using OakProyektor.Core.Presentations;

namespace OakProyektor.App.Presentations;

public sealed record RenderJob(RenderRoute Route, string InputPath, string OutDir, string WorkDir, int LongSidePx, int MaxSlides, long JpegOverBytes);

public sealed record RenderedSlide(int Index, string ImagePath, string? ThumbPath, int Width, int Height, long Bytes);

/// <param name="HiddenSkipped">Diapositivas ocultas de PowerPoint que se omitieron.</param>
/// <param name="FailedPages">Páginas de un PDF que no se pudieron convertir y se sustituyeron por una imagen gris.</param>
public sealed record RenderResult(bool Ok, string? ErrorCode, string? Hresult, IReadOnlyList<RenderedSlide> Slides, int HiddenSkipped, int FailedPages, string? PowerPointVersion, string? PowerPointBuild)
{
    public static RenderResult Fail(string code, string? hresult = null) => new(false, code, hresult, [], 0, 0, null, null);
}

/// <summary>El conversor de presentaciones. La implementación real corre un PROCESO HIJO supervisado; las pruebas la sustituyen.</summary>
public interface IRenderWorker
{
    /// <summary>¿Está el ejecutable del conversor? Si no (instalación dañada) la aplicación sigue funcionando, solo no se importan presentaciones.</summary>
    bool IsAvailable { get; }
    /// <summary>Comprobaciones baratas ANTES de copiar nada: conversor ausente, o PowerPoint abierto. Devuelve el código del rechazo o nulo.</summary>
    string? Preflight(RenderRoute route);
    Task<RenderResult> RunAsync(RenderJob job, Action<WorkerEvent>? onEvent, CancellationToken ct);
}

/// <summary>Un proceso hijo en marcha, tal como lo ve el supervisor (el real envuelve un <see cref="Process"/>).</summary>
public interface IWorkerProcess : IDisposable
{
    Task<string?> ReadLineAsync();
    bool HasExited { get; }
    int ExitCode { get; }
    void KillTree();
    Task WaitForExitAsync(CancellationToken ct);
}

public interface IWorkerLauncher
{
    /// <summary>Lanza el conversor. Lanza <see cref="Win32Exception"/>, <see cref="IOException"/> o similar si el ejecutable falta o está dañado.</summary>
    IWorkerProcess Start(RenderJob job);
}

public sealed record SupervisorOptions
{
    /// <summary>Los tiempos límite medidos (por omisión los de <see cref="RenderTimeouts.For"/>); las pruebas los acortan.</summary>
    public Func<RenderRoute, RenderTimeouts> Timeouts { get; init; } = RenderTimeouts.For;
    /// <summary>Cada cuánto se miran los tiempos y la cancelación.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(200);
    /// <summary>Cuánto se espera a que un PowerPoint propio que ya debería haber salido termine antes de cerrarlo a la fuerza.</summary>
    public TimeSpan PowerPointExitGrace { get; init; } = TimeSpan.FromSeconds(8);
}

/// <summary>
/// El SUPERVISOR del conversor (docs/DISENO_PRESENTACIONES.md §1.3 y §1.5): lanza el proceso hijo y lo vigila desde FUERA, porque dentro de una llamada COM el hijo puede quedarse colgado. Reglas (todas de los spikes):
/// <list type="bullet">
/// <item>Si el operador ya tiene un PowerPoint abierto, se NIEGA antes de lanzar nada (<see cref="ConversionErrorCodes.PowerPointBusy"/>); nunca se usa ni se cierra esa instancia.</item>
/// <item>Sin avance durante el tiempo de arranque (45 s PowerPoint / 20 s PDF) o de una diapositiva (20 s), o pasado el total (<c>60 s + 5 s × diapositivas</c>, tope 10 min), se cancela: se mata el hijo y su árbol.</item>
/// <item>El <c>POWERPNT</c> que arrancó el conversor NO es hijo suyo: se anota (<c>powerpoint.pid</c>) y se cierra por <b>PID + hora de inicio</b>, solo si el conversor dijo que lo arrancó él. Nunca por nombre.</item>
/// <item>Si el hijo termina sin <c>done</c> ni <c>error</c> (se cayó), <see cref="ConversionErrorCodes.WorkerCrashed"/>. Un ejecutable que falta o no arranca: <see cref="ConversionErrorCodes.WorkerUnavailable"/>.</item>
/// </list>
/// Los registros llevan solo conteos, códigos y la VERSIÓN de PowerPoint detectada (números), nunca nombres ni rutas.
/// </summary>
public sealed class RenderWorkerSupervisor(
    IWorkerLauncher launcher, IPowerPointProcessControl control, Func<bool> workerExists, ILogger<RenderWorkerSupervisor> logger, SupervisorOptions? options = null, TimeProvider? clock = null) : IRenderWorker
{
    private readonly SupervisorOptions _options = options ?? new SupervisorOptions();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public bool IsAvailable => workerExists();

    public string? Preflight(RenderRoute route)
    {
        if (!IsAvailable) return ConversionErrorCodes.WorkerUnavailable;
        if (route == RenderRoute.PowerPoint && control.Running().Count > 0) return ConversionErrorCodes.PowerPointBusy;
        return null;
    }

    public async Task<RenderResult> RunAsync(RenderJob job, Action<WorkerEvent>? onEvent, CancellationToken ct)
    {
        if (Preflight(job.Route) is { } refused) return RenderResult.Fail(refused);
        IWorkerProcess process;
        try { process = launcher.Start(job); }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or BadImageFormatException)
        {
            logger.LogWarning("No se pudo lanzar el conversor de presentaciones ({Type})", ex.GetType().Name);
            return RenderResult.Fail(ConversionErrorCodes.WorkerUnavailable);
        }

        using (process)
        {
            var timeouts = _options.Timeouts(job.Route);
            var state = new State(_clock.GetTimestamp());
            var pidFile = Path.Combine(job.WorkDir, PowerPointOrphanSweeper.PidFileName);
            var reader = Task.Run(async () =>
            {
                string? line;
                while ((line = await process.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    if (WorkerProtocol.TryParse(line) is not { } e) continue;
                    lock (state) Apply(state, e, pidFile, job);
                    try { onEvent?.Invoke(e); } catch (Exception ex) { logger.LogWarning(ex, "El observador de la conversión falló"); }
                }
            });

            string? abort = null;
            while (true)
            {
                var finished = await Task.WhenAny(reader, Task.Delay(_options.Poll, _clock, CancellationToken.None)).ConfigureAwait(false);
                if (finished == reader) break;
                if (ct.IsCancellationRequested) { abort = MediaErrorCodes.Cancelled; break; }
                TimeSpan sinceProgress, total; int? slides;
                lock (state) { sinceProgress = _clock.GetElapsedTime(state.LastProgress); total = _clock.GetElapsedTime(state.Started); slides = state.TotalSlides; }
                if (sinceProgress > (slides is null ? timeouts.StartupNoProgress : timeouts.PerSlideNoProgress)) { abort = ConversionErrorCodes.ConvertStalled; break; }
                if (total > (slides is null ? TimeSpan.FromTicks(Math.Max(timeouts.TotalFor(0).Ticks, timeouts.StartupNoProgress.Ticks)) : timeouts.TotalFor(slides.Value))) { abort = ConversionErrorCodes.ConvertTimeout; break; }
            }

            if (abort is not null)
            {
                logger.LogWarning("Conversión abortada: {Code}", abort);
                Abort(process, state);
                await Task.WhenAny(reader, Task.Delay(TimeSpan.FromSeconds(2), _clock, CancellationToken.None)).ConfigureAwait(false);
                CleanPidFile(pidFile, state);
                return RenderResult.Fail(abort);
            }

            // El hijo terminó (o cerró su salida): ver cómo.
            try { await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token).ConfigureAwait(false); } catch (OperationCanceledException) { process.KillTree(); }
            await reader.ConfigureAwait(false);
            EnsureOwnPowerPointGone(state);
            CleanPidFile(pidFile, state);
            lock (state) return Conclude(state, process.HasExited ? process.ExitCode : -1);
        }
    }

    private sealed class State(long started)
    {
        public long Started { get; } = started;
        public long LastProgress { get; set; } = started;
        public int? TotalSlides { get; set; }
        public List<RenderedSlide> Slides { get; } = [];
        public int Hidden, Failed;
        public string? ErrorCode, ErrorHresult, Version, Build;
        public bool Done;
        public PowerPointProcess? Own;   // solo si el conversor dijo que LO ARRANCÓ ÉL
    }

    private void Apply(State s, WorkerEvent e, string pidFile, RenderJob job)
    {
        s.LastProgress = _clock.GetTimestamp();
        switch (e.Event)
        {
            case "pages": s.TotalSlides = e.Total; break;
            case "slide" when e.File is not null:
                s.Slides.Add(new RenderedSlide(e.Index ?? s.Slides.Count, Path.Combine(job.OutDir, Path.GetFileName(e.File)), e.Thumb is null ? null : Path.Combine(job.OutDir, Path.GetFileName(e.Thumb)), e.Width ?? 0, e.Height ?? 0, e.Bytes ?? 0));
                break;
            case "warning":
                if (e.Code == "hiddenSkipped") s.Hidden += e.Count ?? 0;
                else if (e.Code == ConversionErrorCodes.PageFailed) s.Failed++;
                break;
            case "powerpoint":
                s.Version = e.Version; s.Build = e.Build;
                if (e.StartedByUs == true && e.Pid is > 0 && e.StartTicks is > 0)
                {
                    s.Own = new PowerPointProcess(e.Pid.Value, e.StartTicks.Value);
                    try { Directory.CreateDirectory(job.WorkDir); File.WriteAllText(pidFile, PowerPointOrphanSweeper.Format(e.Pid.Value, e.StartTicks.Value)); }   // para el barrido del siguiente arranque si la aplicación muere ahora
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("No se pudo anotar el PowerPoint propio ({Type})", ex.GetType().Name); }
                }
                break;
            case "done": s.Done = true; break;
            case "error": s.ErrorCode = e.Code; s.ErrorHresult = e.Hresult; break;
        }
    }

    private RenderResult Conclude(State s, int exitCode)
    {
        if (s.ErrorCode is not null) return new RenderResult(false, s.ErrorCode, s.ErrorHresult, [], 0, 0, s.Version, s.Build);
        if (s.Done && exitCode == 0) return new RenderResult(true, null, null, [.. s.Slides.OrderBy(x => x.Index)], s.Hidden, s.Failed, s.Version, s.Build);
        logger.LogWarning("El conversor terminó sin informar (código de salida {ExitCode})", exitCode);
        return new RenderResult(false, ConversionErrorCodes.WorkerCrashed, "exit " + exitCode, [], 0, 0, s.Version, s.Build);
    }

    /// <summary>Tiempo límite o cancelación: se mata el hijo y su árbol y, si lo arrancó él, SU PowerPoint (por PID + hora de inicio).</summary>
    private void Abort(IWorkerProcess process, State state)
    {
        try { process.KillTree(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { /* ya salió */ }
        PowerPointProcess? own; lock (state) own = state.Own;
        if (own is { } p) control.KillIfSame(p.Pid, p.StartTicks);
    }

    /// <summary>El hijo ya terminó: su PowerPoint propio debería haber salido (≈ 2,5 s tras <c>Quit</c>). Si sigue vivo pasado el margen, se cierra.</summary>
    private void EnsureOwnPowerPointGone(State state)
    {
        PowerPointProcess? own; lock (state) own = state.Own;
        if (own is not { } p) return;
        var waited = _clock.GetTimestamp();
        while (control.IsAlive(p.Pid, p.StartTicks) && _clock.GetElapsedTime(waited) < _options.PowerPointExitGrace) Thread.Sleep(50);
        if (control.IsAlive(p.Pid, p.StartTicks)) control.KillIfSame(p.Pid, p.StartTicks);
    }

    private static void CleanPidFile(string pidFile, State state)
    {
        try { File.Delete(pidFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* el barrido lo recoge */ }
    }
}

// ───────────────────────────── el proceso real ─────────────────────────────

/// <summary>Dónde está el conversor: <c>&lt;carpeta del ejecutable&gt;\worker\OakProyektor.RenderWorker.exe</c> (lo copia el build y el publish).</summary>
public static class RenderWorkerLocator
{
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, WorkerProtocol.ExePath, WorkerProtocol.ExeName);
}

/// <summary>Lanza el conversor real: salida estándar redirigida, sin ventana, prioridad por debajo de lo normal (no le quita CPU al video de fondo) y dentro de un Job de Windows que lo mata si la aplicación muere.</summary>
public sealed class ProcessWorkerLauncher(string exePath, ILogger<ProcessWorkerLauncher>? logger = null) : IWorkerLauncher
{
    public IWorkerProcess Start(RenderJob job)
    {
        var psi = new ProcessStartInfo(exePath) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exePath) ?? "" };
        foreach (var a in new[] { job.Route == RenderRoute.Pdf ? "--pdf" : "--pptx", job.InputPath, job.OutDir, "--long", job.LongSidePx.ToString(), "--max-slides", job.MaxSlides.ToString(), "--jpeg-over", job.JpegOverBytes.ToString(), "--parent", Environment.ProcessId.ToString() })
            psi.ArgumentList.Add(a);
        var process = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo lanzar el conversor.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { logger?.LogWarning("No se pudo bajar la prioridad del conversor"); }
        if (!WorkerJob.TryAssign(process)) logger?.LogWarning("El conversor no entró en el Job de Windows: si la aplicación muere, su vigilante del padre lo cerrará");
        return new ProcessWorker(process);
    }

    private sealed class ProcessWorker(Process process) : IWorkerProcess
    {
        public Task<string?> ReadLineAsync() => process.StandardOutput.ReadLineAsync();
        public bool HasExited { get { try { return process.HasExited; } catch (InvalidOperationException) { return true; } } }
        public int ExitCode { get { try { return process.ExitCode; } catch (InvalidOperationException) { return -1; } } }
        public void KillTree() { try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { } }
        public Task WaitForExitAsync(CancellationToken ct) => process.WaitForExitAsync(ct);
        public void Dispose() => process.Dispose();
    }
}

/// <summary>Un Job de Windows compartido con <c>KILL_ON_JOB_CLOSE</c>: los conversores que entran en él mueren cuando muere la aplicación (verificado en el spike S3; PowerPoint NO es hijo del conversor y se recoge con el barrido).</summary>
internal static class WorkerJob
{
    private static readonly Lazy<IntPtr> Handle = new(Create);

    public static bool TryAssign(Process process)
    {
        try { return Handle.Value != IntPtr.Zero && AssignProcessToJobObject(Handle.Value, process.Handle); }
        catch (Exception) { return false; }
    }

    private static IntPtr Create()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;
        var info = new JobExtended();
        info.Basic.Flags = 0x2000 | 0x100;                                   // KILL_ON_JOB_CLOSE | PROCESS_MEMORY
        info.ProcMem = (UIntPtr)(2UL * 1024 * 1024 * 1024);                  // 2 GiB por proceso (medido: pico de 330 MiB)
        return SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<JobExtended>()) ? job : IntPtr.Zero;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JobExtended info, int length);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [StructLayout(LayoutKind.Sequential)] private struct JobBasic { public long PerProcessTime, PerJobTime; public uint Flags; public nuint MinWs, MaxWs; public uint ActiveLimit; public nuint Affinity; public uint Priority, Sched; }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)] private struct JobExtended { public JobBasic Basic; public IoCounters Io; public UIntPtr ProcMem, JobMem, PeakProc, PeakJob; }
}
