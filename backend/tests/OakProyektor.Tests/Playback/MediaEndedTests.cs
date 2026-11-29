using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.App;
using OakProyektor.App.Audio;
using OakProyektor.Core.Audio;
using OakProyektor.Core.Output;
using OakProyektor.Ipc;
using OakProyektor.Ipc.Messages;
using OakProyektor.Tests.App;

namespace OakProyektor.Tests.Playback;

/// <summary>
/// «Seguir con el siguiente» (protocolo v19): el backend solo AVISA al panel (<c>media.ended</c>, con ids) cuando un medio activado desde una lista termina con <c>NEXT</c>; quien sigue es el panel.
/// Sin panel (congelado) el aviso no lo recoge nadie y el medio se queda: el comportamiento seguro. Todo con un dispositivo y un motor de audio SIMULADOS.
/// </summary>
public sealed class MediaEndedTests : IDisposable
{
    private static readonly SlideOrigin Origin = new(3, 21, SlideOrigin.Media, 0);
    private static readonly AudioDeviceInfo Usb = new("id-usb", "Interfaz USB (mezcladora)");

    private sealed class RecordingOutbox : IOutbox
    {
        public List<IpcEnvelope> Sent { get; } = [];
        public void Publish(IpcEnvelope envelope, Targets targets) { lock (Sent) Sent.Add(envelope); }
        public IAsyncEnumerable<(Targets Target, string Json)> ReadAllAsync(CancellationToken ct) => throw new NotSupportedException();
        public void Complete() { }
        public List<IpcEnvelope> Of(string type) { lock (Sent) return [.. Sent.Where(e => e.Type == type)]; }
    }

    private readonly FakeAudioBackend _backend = new();
    private readonly FakeDeviceEnumerator _devices = new(Usb);
    private readonly InMemorySettings _settings = new();
    private readonly RecordingOutbox _outbox = new();
    private readonly AudioService _service;

    public MediaEndedTests() => _service = new AudioService(_backend, _devices, _settings, _outbox, NullLogger<AudioService>.Instance);

    public void Dispose() => _service.Dispose();

    private void PlayTrack(SlideOrigin? origin, bool nextOnEnd, long order = 1) =>
        _service.PlayTrack(7, @"C:\datos\media\files\ab\abc.mp3", 60_000, false, true, 100, 0, order, origin, nextOnEnd);

    private static async Task<bool> UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        return condition();
    }

    [Fact]
    public async Task A_track_from_a_list_that_ends_with_NEXT_tells_the_panel_exactly_once_with_only_ids()
    {
        PlayTrack(Origin, nextOnEnd: true);
        _backend.Playbacks.Single().Raise(PlaybackEndReason.Finished);

        Assert.True(await UntilAsync(() => _outbox.Of(IpcTypes.MediaEnded).Count == 1));
        var ended = _outbox.Of(IpcTypes.MediaEnded).Single().GetPayload<MediaEndedPayload>();
        Assert.Equal((PlaybackTarget.Track, 7L, Origin), (ended.Target, ended.MediaId, ended.Origin));
        Assert.DoesNotContain("abc", System.Text.Json.JsonSerializer.Serialize(ended), StringComparison.Ordinal);   // ni rutas ni nombres

        _backend.Playbacks.Single().Raise(PlaybackEndReason.Finished);   // un segundo informe del mismo fin no repite el aviso
        _service.GetState();
        await Task.Delay(100);
        Assert.Single(_outbox.Of(IpcTypes.MediaEnded));
    }

    [Fact]
    public async Task A_track_that_ends_with_BACK_or_STAY_or_without_origin_tells_nobody_and_a_stop_or_a_pause_is_not_an_end()
    {
        PlayTrack(Origin, nextOnEnd: false);
        _backend.Playbacks[0].Raise(PlaybackEndReason.Finished);
        PlayTrack(null, nextOnEnd: true, order: 2);   // «seguir» sin origen no tiene a quién avisar
        _backend.Playbacks[1].Raise(PlaybackEndReason.Finished);
        PlayTrack(Origin, nextOnEnd: true, order: 3);
        _service.PauseTrack(4);
        _service.StopTrack(5);
        await Task.Delay(300);
        Assert.Empty(_outbox.Of(IpcTypes.MediaEnded));
    }

    [Fact]
    public async Task The_state_the_panel_reads_carries_the_origin_of_the_track_so_the_active_item_survives_a_panel_reload()
    {
        PlayTrack(Origin, nextOnEnd: true);
        Assert.Equal(Origin, _service.GetState().Track!.Origin);
        _service.StopTrack(2);
        Assert.True(await UntilAsync(() => _service.GetState().Track?.Origin is null || _service.GetState().Track is null));
        PlayTrack(null, nextOnEnd: false, order: 3);
        Assert.Null(_service.GetState().Track!.Origin);
    }

    [Fact]
    public void A_video_that_ends_with_NEXT_stays_on_its_last_frame_like_STAY_so_a_frozen_panel_leaves_it_there_and_BACK_removes_it()
    {
        var state = OutputState.Initial.WithMaster(MasterMode.Live);
        var engine = new ForegroundEngine();
        ForegroundRequest Request(ForegroundEndAction onEnd) => new(7, "file:///C:/datos/media/files/ab/abc.mp4", "Video", true, 100, 50, false, false, 400, 400, ForegroundBackdrop.Black, onEnd, false, Origin);

        var next = engine.Play(state, Request(ForegroundEndAction.Next), 1, hidden: false);
        Assert.Equal(Origin, next.State.Foreground!.Origin);
        var ended = ForegroundEngine.Ended(next.State, next.State.Foreground!.Id);
        Assert.Equal(ForegroundPhase.Ended, ended.Foreground!.Phase);   // «seguir» = quedarse en la salida; el panel (si vive) decide el resto

        var back = engine.Play(state, Request(ForegroundEndAction.Back), 2, hidden: false);
        Assert.Null(ForegroundEngine.Ended(back.State, back.State.Foreground!.Id).Foreground);
    }

    [Fact]
    public void An_origin_of_the_media_type_is_valid_and_the_validator_still_refuses_unknown_types_and_bad_ids()
    {
        Assert.Null(ContentValidator.ValidateOrigin(Origin));
        Assert.Null(ContentValidator.ValidateOrigin(null));
        Assert.NotNull(ContentValidator.ValidateOrigin(Origin with { ItemType = "video" }));
        Assert.NotNull(ContentValidator.ValidateOrigin(Origin with { ItemId = 0 }));
    }
}
