using OakProyektor.App.Audio;
using OakProyektor.Core.Media;
using OakProyektor.Tests.Media;

namespace OakProyektor.Tests.Playback;

/// <summary>
/// Hallazgo I4 con el decodificador REAL (Media Foundation de Windows) y archivos SINTÉTICOS generados aquí: solo lee y decodifica, no abre ningún dispositivo de audio ni suena nada.
/// </summary>
public sealed class NAudioProbeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oak-probe", Guid.NewGuid().ToString("N"));
    private readonly NAudioBackend _backend = new();

    public NAudioProbeTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* temporal */ } }

    private string Write(string name, byte[] bytes) { var path = Path.Combine(_dir, name); File.WriteAllBytes(path, bytes); return path; }

    [Fact]
    public void A_real_stereo_wav_opens_decodes_and_reports_its_duration()
    {
        var r = _backend.Probe(Write("estereo.wav", SyntheticMedia.Wav(44100, 2, 2)));
        Assert.True(r.Ok, r.FailureCode);
        Assert.InRange(r.DurationMs, 1900, 2100);
        Assert.Null(r.FailureCode);
    }

    [Fact]
    public void A_mono_wav_is_accepted_too()
    {
        Assert.True(_backend.Probe(Write("mono.wav", SyntheticMedia.Wav(22050, 1, 1))).Ok);
    }

    [Fact]
    public void A_file_with_an_audio_extension_that_is_not_audio_is_rejected_with_a_code_and_never_throws()
    {
        var r = _backend.Probe(Write("falso.mp3", new byte[4096]));
        Assert.False(r.Ok);
        Assert.Contains(r.FailureCode, new[] { MediaErrorCodes.DecodeFailed, MediaErrorCodes.AudioCodecUnsupported });
    }

    [Fact]
    public void A_missing_or_empty_file_is_a_failure_not_an_exception()
    {
        Assert.False(_backend.Probe(Path.Combine(_dir, "no-existe.wav")).Ok);
        Assert.False(_backend.Probe(Write("vacio.wav", [])).Ok);
    }

    [Fact]
    public void A_wav_with_more_than_two_channels_is_unsupported_because_tracks_only_play_in_mono_or_stereo()
    {
        var r = _backend.Probe(Write("cinco-uno.wav", SyntheticMedia.Wav(44100, 6, 1)));
        Assert.False(r.Ok);
        Assert.Equal(MediaErrorCodes.AudioCodecUnsupported, r.FailureCode);
    }
}
