using OakProyektor.App;
using OakProyektor.Core.Display;
using OakProyektor.Core.Output;
using OakProyektor.Ipc.Messages;

namespace OakProyektor.Tests.App;

internal sealed class FakeOutputController : IOutputController
{
    public List<string> Calls { get; } = [];
    /// <summary>El estado que devuelve <c>Snapshot</c> (los tests lo cambian, p. ej. para simular un fondo en la salida).</summary>
    public OutputState State { get; set; } = OutputState.Initial;
    public OutputStateChangedPayload Snapshot() => new(1, State, new OutputWindowStatus(false, null, false, false, null, true, null, null, DisplayLostPolicy.WarnAndWait, false, false, []));
    /// <summary>El número de llegada recibido en cada llamada a <c>Open</c> / <c>EmergencyPause</c>, en orden.</summary>
    public List<long> Orders { get; } = [];
    public void Open(string? displayId, long order = 0) { Calls.Add($"open:{displayId ?? "auto"}"); Orders.Add(order); }
    public void Close() => Calls.Add("close");
    public void SetMaster(MasterMode master, bool fade = false) => Calls.Add(fade ? $"master:{master}:fade" : $"master:{master}");
    public List<BackgroundLayer> Backgrounds { get; } = [];
    public void SetBackground(BackgroundLayer background) { Calls.Add("background:" + background.Kind); Backgrounds.Add(background); }
    public void RetryBackground() => Calls.Add("retryBackground");
    public SlideOrigin? LastOrigin { get; private set; }
    private readonly ContentOrderGuard _contentOrder = new();
    private long _fakeClock = long.MaxValue / 2;     // «ahora» para quien llama sin número: siempre posterior a los que sí lo traen (como el controlador real, que toma el siguiente del reloj)
    private readonly object _contentLock = new();
    /// <summary>Como el controlador real: el cambio pasa por <see cref="ContentChanges"/> (la MISMA guarda de orden) y solo se anota en <see cref="Calls"/> si se aplicó.</summary>
    public bool ShowContent(IReadOnlyList<string> blocks, TextTheme theme, int transitionMs, SlideOrigin? origin = null, long order = 0)
    {
        lock (_contentLock)
        {
            var slide = new Slide($"s{blocks.Count}", [.. blocks.Select(b => new TextBlock(b))], theme, origin);
            if (ContentChanges.Show(State, _contentOrder, order > 0 ? order : ++_fakeClock, slide, transitionMs) is not { } next) { Calls.Add("showContent:IGNORED"); return false; }
            State = next; LastOrigin = origin; Calls.Add($"showContent:{blocks.Count}:{transitionMs}"); return true;
        }
    }
    public List<(SlideImage Image, SlideOrigin? Origin, long Order)> Images { get; } = [];
    public bool ShowImage(SlideImage image, SlideOrigin? origin, int transitionMs, long order = 0)
    {
        lock (_contentLock)
        {
            var slide = new Slide($"img{Images.Count + 1}", [], TextTheme.Default, origin, image);
            if (ContentChanges.Show(State, _contentOrder, order > 0 ? order : ++_fakeClock, slide, transitionMs) is not { } next) { Calls.Add("showImage:IGNORED"); return false; }
            State = next; Images.Add((image, origin, order)); Calls.Add($"showImage:{origin?.Position.ToString() ?? "-"}:{transitionMs}"); return true;
        }
    }
    public List<(string SlideId, ContentFailureReason Reason)> ContentFailures { get; } = [];
    public void ReportContentFailure(string slideId, ContentFailureReason reason) { ContentFailures.Add((slideId, reason)); Calls.Add($"contentFailure:{reason}"); }
    public bool ClearContent(int transitionMs, long order = 0)
    {
        lock (_contentLock)
        {
            if (ContentChanges.Clear(State, _contentOrder, order > 0 ? order : ++_fakeClock, transitionMs) is not { } next) { Calls.Add("clearContent:IGNORED"); return false; }
            State = next; Calls.Add($"clearContent:{transitionMs}"); return true;
        }
    }
    /// <summary>Las alertas recibidas (texto ya normalizado, modo, duración y número de llegada), en orden.</summary>
    public List<(string Text, AlertMode Mode, int DurationSec, long Order)> Alerts { get; } = [];
    /// <summary>Si es false, <c>ShowAlert</c> responde «ignorada» (como cuando el operador la quitó después de pedirla).</summary>
    public bool AlertApplied { get; set; } = true;
    public bool ShowAlert(string text, AlertMode mode, int durationSec, long order = 0) { Calls.Add($"showAlert:{mode}:{durationSec}"); Alerts.Add((text, mode, durationSec, order)); Orders.Add(order); return AlertApplied; }
    public void HideAlert(long order = 0) { Calls.Add("hideAlert"); Orders.Add(order); }
    /// <summary>Lo recibido por el video en primer plano (v18): peticiones de <c>PlayForeground</c> y órdenes de transporte, con su número de llegada.</summary>
    public List<ForegroundRequest> ForegroundRequests { get; } = [];
    public void PlayForeground(ForegroundRequest request, long order = 0) { Calls.Add("fg.play"); ForegroundRequests.Add(request); Orders.Add(order); }
    public void PauseForeground(long order = 0) { Calls.Add("fg.pause"); Orders.Add(order); }
    public void ResumeForeground(long order = 0) { Calls.Add("fg.resume"); Orders.Add(order); }
    public void SeekForeground(long positionMs) => Calls.Add($"fg.seek:{positionMs}");
    public void SetForegroundVolume(int? clipVolumePct, bool? muted) => Calls.Add($"fg.volume:{clipVolumePct}:{muted}");
    public void SetForegroundLoop(bool loop) => Calls.Add($"fg.loop:{loop}");
    public void ApplyMasterVolume() => Calls.Add("fg.master");
    public void StopForeground(long order = 0) { Calls.Add("fg.stop"); Orders.Add(order); }
    public void SilenceForeground(long order = 0) { Calls.Add("fg.silence"); Orders.Add(order); }
    public void ReportForegroundProgress(MediaReportProgressPayload report) => Calls.Add($"fg.progress:{report.State}");
    public void ReportBackgroundFailure(string mediaUrl, BackgroundFailureReason reason, string? detail) => Calls.Add($"backgroundFailure:{reason}:{mediaUrl}");
    public void CloseForShutdown() => Calls.Add("shutdown");
    public void EmergencyPause(OutputPauseReason reason, long order = 0) { Calls.Add($"pause:{reason}"); Orders.Add(order); }
    public void SettingsChanged() => Calls.Add("settingsChanged");
    public void SetEmergencyHotkey(string? description) => Calls.Add($"hotkey:{description ?? "none"}");
    public void SetBackupHotkeys(IReadOnlyList<HotkeyStatus> hotkeys) => Calls.Add($"backupHotkeys:{hotkeys.Count}");
    public void ToggleMaster(MasterMode requested) => Calls.Add($"toggle:{requested}");
    public void SetPanelUnresponsive(bool unresponsive) => Calls.Add($"panelUnresponsive:{unresponsive}");
}

internal sealed class FakeDisplayManager(params DisplayInfo[] displays) : IDisplayManager
{
    public IReadOnlyList<DisplayInfo> Current => displays;
    public event Action<IReadOnlyList<DisplayInfo>>? Polled { add { } remove { } }
    public IReadOnlyList<DisplayInfo> Refresh() => displays;
    public DisplayListPayload Snapshot() => new(1, displays);
    public DisplayResolution Resolve(string? requestedId, string? preferredId = null) => DisplayResolver.Resolve(displays, requestedId, preferredId);
    public bool DuplicateMode => false;
}




internal sealed class InMemorySettings : ISettingsStore
{
    public OakProyektor.Core.AppSettings Current { get; private set; } = new();
    public IReadOnlyList<string> Warnings { get; set; } = [];
    public Task Loaded => Task.CompletedTask;
    public Task LoadAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task UpdateAsync(Func<OakProyektor.Core.AppSettings, OakProyektor.Core.AppSettings> change, CancellationToken cancellationToken)
    {
        Current = change(Current);
        return Task.CompletedTask;
    }
}
