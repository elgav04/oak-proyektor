using OakProyektor.App.Presentations;

namespace OakProyektor.Tests.Presentations;

/// <summary>El barrido de PowerPoint huérfanos, el detector (sin lanzar PowerPoint) y el control de procesos. Sin PowerPoint real.</summary>
public sealed class PowerPointSupportTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "oak-sweep-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeProcessControl _control = new();
    public PowerPointSupportTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, recursive: true); } catch (IOException) { } }

    private string WorkDir(string name, string? pidFileContent = null)
    {
        var d = Path.Combine(_tmp, name); Directory.CreateDirectory(Path.Combine(d, "out"));
        File.WriteAllText(Path.Combine(d, "out", "001.png"), "x");
        if (pidFileContent is not null) File.WriteAllText(Path.Combine(d, PowerPointOrphanSweeper.PidFileName), pidFileContent);
        return d;
    }

    [Fact]
    public void The_sweep_closes_the_orphan_powerpoint_of_an_interrupted_import_by_pid_and_start_time_and_removes_its_folder()
    {
        _control.Processes.AddRange([new PowerPointProcess(111, 5), new PowerPointProcess(999, 77)]);          // el propio huérfano y el del operador
        var interrupted = WorkDir("pres-a", PowerPointOrphanSweeper.Format(111, 5));

        var (killed, removed) = new PowerPointOrphanSweeper(_control).Sweep(_tmp);

        Assert.Equal((1, 1), (killed, removed));
        Assert.Equal([new PowerPointProcess(111, 5)], _control.Killed);
        Assert.Equal([new PowerPointProcess(999, 77)], _control.Running());                                    // el del operador, intacto
        Assert.False(Directory.Exists(interrupted));
    }

    [Fact]
    public void A_pid_that_now_belongs_to_another_powerpoint_is_not_closed_and_a_dead_one_just_cleans_up()
    {
        _control.Processes.Add(new PowerPointProcess(111, 999_999));                                           // mismo PID, otra hora de inicio: otro PowerPoint
        WorkDir("pres-reused", PowerPointOrphanSweeper.Format(111, 5));
        WorkDir("pres-dead", PowerPointOrphanSweeper.Format(222, 5));                                          // ya no existe
        var (killed, removed) = new PowerPointOrphanSweeper(_control).Sweep(_tmp);
        Assert.Equal((0, 2), (killed, removed));
        Assert.Empty(_control.Killed);
        Assert.Single(_control.Running());
    }

    [Fact]
    public void Corrupt_pid_files_missing_files_other_folders_and_a_missing_tmp_never_break_the_sweep_and_never_touch_what_is_not_an_import_folder()
    {
        _control.Processes.Add(new PowerPointProcess(111, 5));
        WorkDir("pres-corrupt", "esto no es un pid");
        WorkDir("pres-nopid");
        WorkDir("pres-negative", "-4 -9");
        var other = Path.Combine(_tmp, "otra-cosa"); Directory.CreateDirectory(other); File.WriteAllText(Path.Combine(other, "dato.txt"), "no tocar");
        File.WriteAllText(Path.Combine(_tmp, "suelto.partial"), "no tocar");

        var (killed, removed) = new PowerPointOrphanSweeper(_control).Sweep(_tmp);

        Assert.Equal((0, 3), (killed, removed));
        Assert.Empty(_control.Killed);
        Assert.True(File.Exists(Path.Combine(other, "dato.txt")));                                             // solo carpetas «pres-*»
        Assert.True(File.Exists(Path.Combine(_tmp, "suelto.partial")));
        Assert.Equal((0, 0), new PowerPointOrphanSweeper(_control).Sweep(Path.Combine(_tmp, "no-existe")));
    }

    [Theory]
    [InlineData("1234 639316102588781644", true, 1234, 639316102588781644)]
    [InlineData("  1234   5  ", true, 1234, 5)]
    [InlineData("1234", false, 0, 0)]
    [InlineData("", false, 0, 0)]
    [InlineData(null, false, 0, 0)]
    [InlineData("0 5", false, 0, 5)]
    [InlineData("abc 5", false, 0, 0)]
    public void The_pid_file_format_round_trips_and_garbage_is_rejected(string? text, bool ok, int pid, long ticks)
    {
        Assert.Equal(ok, PowerPointOrphanSweeper.TryParse(text, out var p, out var t));
        if (ok) Assert.Equal((pid, ticks), (p, t));
        Assert.Equal("111 5", PowerPointOrphanSweeper.Format(111, 5));
    }

    // ───────────── detector ─────────────

    [Fact]
    public void The_detector_says_not_installed_for_a_missing_registry_entry_a_missing_exe_or_a_throwing_reader_and_never_throws()
    {
        Assert.False(new RegistryPowerPointDetector(() => null).Detect().Installed);
        Assert.False(new RegistryPowerPointDetector(() => "").Detect().Installed);
        Assert.False(new RegistryPowerPointDetector(() => @"C:\no\existe\POWERPNT.EXE /AUTOMATION").Detect().Installed);
        Assert.False(new RegistryPowerPointDetector(() => throw new System.Security.SecurityException("sin acceso")).Detect().Installed);
        Assert.Equal(PowerPointInfo.NotInstalled, new RegistryPowerPointDetector(() => throw new InvalidOperationException()).Detect());
    }

    [Fact]
    public void The_detector_finds_an_existing_server_exe_with_its_arguments_and_reports_its_file_version_without_launching_it()
    {
        var exe = Path.Combine(Environment.SystemDirectory, "cmd.exe");                                        // cualquier ejecutable que exista: aquí no se lanza nada
        var info = new RegistryPowerPointDetector(() => $"\"{exe}\" /AUTOMATION").Detect();
        Assert.True(info.Installed);
        Assert.False(string.IsNullOrWhiteSpace(info.Version));
        Assert.True(new RegistryPowerPointDetector().Detect() is { } real && (real.Installed ? real.Version is not null : real.Version is null));   // el detector real, en este equipo, responde coherente (sea cual sea)
    }

    [Fact]
    public void The_real_process_control_never_kills_with_a_zero_or_wrong_start_time_even_for_a_live_process()
    {
        var control = new SystemPowerPointProcessControl();
        var me = Environment.ProcessId;                                                                        // un proceso vivo que NO es POWERPNT
        Assert.False(control.KillIfSame(me, 0));
        Assert.False(control.KillIfSame(me, 12345));
        Assert.False(control.KillIfSame(-1, 5));
        Assert.False(control.KillIfSame(me, System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks));   // coincide la hora, pero no es POWERPNT
        Assert.False(control.IsAlive(int.MaxValue, 5));
        Assert.True(control.IsAlive(me, System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks));
        Assert.NotNull(control.Running());                                                                     // solo cuenta, no toca
    }
}
