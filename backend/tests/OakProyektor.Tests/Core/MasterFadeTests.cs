using System.Text.RegularExpressions;
using OakProyektor.Core.Output;

namespace OakProyektor.Tests.Core;

/// <summary>Fundido entre modos maestros (v20): duración por par, pausa diferida del video en primer plano y la regla de que los atajos globales siguen cortando.</summary>
public class MasterFadeTests
{
    private static ForegroundMedia Playing() =>
        new("f1", 7, "file:///C:/m/v.mp4", "v.mp4", ForegroundPhase.Playing, 100, 100, false, false, 0, 0, 0, 0, ForegroundBackdrop.Black, ForegroundEndAction.Back);

    private static OutputState Live() => OutputState.Initial.WithMaster(MasterMode.Live).WithForeground(Playing());

    // ───────────── duración por par ─────────────

    [Theory]
    [InlineData(MasterMode.Live, MasterMode.Black, 300)]
    [InlineData(MasterMode.Black, MasterMode.Live, 300)]
    [InlineData(MasterMode.Live, MasterMode.Logo, 300)]
    [InlineData(MasterMode.Logo, MasterMode.Live, 300)]
    [InlineData(MasterMode.Live, MasterMode.ClearText, 200)]
    [InlineData(MasterMode.ClearText, MasterMode.Live, 200)]
    [InlineData(MasterMode.Logo, MasterMode.Black, 200)]
    [InlineData(MasterMode.Black, MasterMode.Logo, 200)]
    [InlineData(MasterMode.ClearText, MasterMode.Black, 300)]
    [InlineData(MasterMode.Logo, MasterMode.ClearText, 300)]
    [InlineData(MasterMode.Freeze, MasterMode.Black, 300)]      // Freeze se ve como Live
    [InlineData(MasterMode.Live, MasterMode.Freeze, 0)]          // nada visible que fundir
    [InlineData(MasterMode.Freeze, MasterMode.Live, 0)]
    [InlineData(MasterMode.Live, MasterMode.Live, 0)]
    public void Each_pair_has_its_own_duration_derived_from_the_base(MasterMode from, MasterMode to, int expected) =>
        Assert.Equal(expected, MasterFade.Duration(from, to, 300));

    [Fact]
    public void A_base_of_zero_is_a_cut_for_every_pair_and_the_pair_durations_scale_with_the_base()
    {
        foreach (var a in Enum.GetValues<MasterMode>())
            foreach (var b in Enum.GetValues<MasterMode>())
                Assert.Equal(0, MasterFade.Duration(a, b, 0));
        Assert.Equal(1000, MasterFade.Duration(MasterMode.Live, MasterMode.Black, 1000));
        Assert.Equal(667, MasterFade.Duration(MasterMode.Live, MasterMode.ClearText, 1000));
        Assert.Equal(1000, MasterFade.Duration(MasterMode.Live, MasterMode.Black, 99999));   // fuera de rango: se acota
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(300, true)]
    [InlineData(1000, true)]
    [InlineData(-1, false)]
    [InlineData(1001, false)]
    public void Only_zero_to_one_thousand_is_a_valid_setting(int ms, bool valid) => Assert.Equal(valid, MasterFade.Validate(ms) is null);

    [Fact]
    public void The_defaults_are_300_ms_and_the_setting_is_part_of_AppSettings_and_the_window_status()
    {
        Assert.Equal(300, MasterFade.DefaultMs);
        Assert.Equal(300, new OakProyektor.Core.AppSettings().ModeFadeMs);
        Assert.Equal(300, new OakProyektor.Ipc.Messages.OutputWindowStatus(false, null, false, false, null, true, null, null, OakProyektor.Core.Output.DisplayLostPolicy.WarnAndWait, false, false, []).ModeFadeMs);
    }

    // ───────────── el estado ─────────────

    [Fact]
    public void A_cut_pauses_the_foreground_video_at_once_exactly_as_before()
    {
        var s = Live().WithMaster(MasterMode.Black);                 // atajo global / emergencia: sin fundido
        Assert.Equal(0, s.MasterFadeMs);
        Assert.Equal(ForegroundPhase.Paused, s.Foreground!.Phase);
    }

    [Fact]
    public void A_fade_keeps_the_video_playing_so_its_audio_can_ramp_down_with_the_image_and_records_the_duration()
    {
        var s = Live().WithMaster(MasterMode.Black, 300);
        Assert.Equal(300, s.MasterFadeMs);
        Assert.Equal(MasterMode.Black, s.Master);
        Assert.Equal(ForegroundPhase.Playing, s.Foreground!.Phase);   // la pausa llega al TERMINAR el fundido, no antes
    }

    [Fact]
    public void The_pause_is_applied_when_the_fade_ends_if_nobody_changed_the_mode_meanwhile()
    {
        var faded = Live().WithMaster(MasterMode.ClearText, 200);
        var after = faded.WithForegroundPausedAfterFade(faded.Revision);
        Assert.Equal(ForegroundPhase.Paused, after.Foreground!.Phase);
        Assert.Equal(faded.Master, after.Master);
        Assert.Equal(faded.Revision, after.Revision);
    }

    [Fact]
    public void Going_back_to_live_in_the_middle_of_the_fade_cancels_the_pause()
    {
        var faded = Live().WithMaster(MasterMode.Black, 300);
        var back = faded.WithMaster(MasterMode.Live, 300);                       // el operador vuelve a Live a mitad del fundido
        var late = back.WithForegroundPausedAfterFade(faded.Revision);           // el temporizador del fundido anterior se dispara tarde
        Assert.Same(back, late);
        Assert.Equal(ForegroundPhase.Playing, late.Foreground!.Phase);
    }

    [Fact]
    public void A_later_cut_supersedes_the_pending_fade_pause_and_pauses_immediately()
    {
        var faded = Live().WithMaster(MasterMode.ClearText, 200);
        var cut = faded.WithMaster(MasterMode.Black);                            // atajo global de Negro a mitad del fundido
        Assert.Equal(ForegroundPhase.Paused, cut.Foreground!.Phase);
        Assert.Same(cut, cut.WithForegroundPausedAfterFade(faded.Revision));      // el temporizador viejo ya no hace nada
    }

    [Fact]
    public void The_deferred_pause_never_pauses_a_video_the_new_mode_does_not_hide_and_never_touches_other_state()
    {
        var live = Live();
        Assert.Same(live, live.WithForegroundPausedAfterFade(live.Revision));    // Live no oculta el video
        var frozen = live.WithMaster(MasterMode.Freeze, 0);
        Assert.Same(frozen, frozen.WithForegroundPausedAfterFade(frozen.Revision));
    }

    [Fact]
    public void An_out_of_range_duration_is_rejected_and_repeating_the_mode_changes_nothing()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => OutputState.Initial.WithMaster(MasterMode.Live, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => OutputState.Initial.WithMaster(MasterMode.Live, 1001));
        var black = OutputState.Initial;
        Assert.Same(black, black.WithMaster(MasterMode.Black, 300));
    }

    // ───────────── los atajos globales y la emergencia siguen cortando ─────────────

    /// <summary>
    /// La regla de CLAUDE.md: los atajos globales (<c>ToggleMaster</c>) no pasan fundido. Se vigila el código fuente: toda llamada a <c>WithMaster(</c> en el controlador de la salida debe ser la de
    /// <c>SetMaster</c> (que recibe el fundido de un BOTÓN del panel) o llevar UN solo argumento. Si alguien le pasa una duración al atajo global, esta prueba falla.
    /// </summary>
    [Fact]
    public void Only_SetMaster_passes_a_fade_to_WithMaster_so_global_shortcuts_and_the_emergency_always_cut()
    {
        var src = ReadControllerSource();
        var calls = Regex.Matches(src, @"\.WithMaster\((?<args>[^;]*?)\);").Select(m => m.Groups["args"].Value).ToList();
        Assert.Equal(2, calls.Count);                                             // SetMaster y ToggleMaster; una tercera llamada obliga a revisar esta regla
        Assert.Single(calls, c => c.Contains("fadeMs", StringComparison.Ordinal)); // solo SetMaster
        var toggle = calls.Single(c => !c.Contains("fadeMs", StringComparison.Ordinal));
        Assert.Contains("MasterShortcut.Next", toggle);
        Assert.DoesNotContain(",", toggle.Replace("MasterShortcut.Next(_state.Master, requested)", ""));   // un solo argumento: nada de duración
        // Y el fundido solo se calcula cuando el botón del panel lo pide.
        Assert.Matches(@"fadeMs = fade \? MasterFade\.Duration\(", src);
    }

    [Fact]
    public void The_emergency_pause_and_the_monitor_policy_never_go_through_the_fade_path()
    {
        var src = ReadControllerSource();
        // Estas rutas no cambian el modo maestro: no pueden ni llamar a SetMaster ni calcular una duración.
        foreach (var name in new[] { "EmergencyPause", "RecoverLocked", "PauseLocked" })
        {
            var m = Regex.Match(src, @"\b" + name + @"\b[^{;]*\{", RegexOptions.Singleline);
            if (!m.Success) continue;
            var body = src.Substring(m.Index, Math.Min(2500, src.Length - m.Index));
            Assert.DoesNotContain("MasterFade.Duration", body);
            Assert.DoesNotContain("SetMaster(", body);
        }
    }

    private static string ReadControllerSource()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, "backend", "src", "OakProyektor.App", "OutputController.cs");
            if (File.Exists(file)) return File.ReadAllText(file);
        }
        throw new FileNotFoundException("No se encontró OutputController.cs subiendo desde " + AppContext.BaseDirectory);
    }
}
