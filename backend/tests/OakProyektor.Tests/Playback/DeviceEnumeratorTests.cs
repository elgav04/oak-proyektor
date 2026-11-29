using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.App.Audio;
using OakProyektor.Core.Audio;
using OakProyektor.Ipc.Messages;

namespace OakProyektor.Tests.Playback;

/// <summary>
/// Hallazgo I3: un fallo PASAJERO al enumerar los dispositivos de Windows no es «el dispositivo desapareció». El enumerador real (con lectores inyectados, sin tocar Windows) conserva la última
/// lista buena y no dispara «cambió»; el motor, con ese enumerador, no pausa la pista; una desconexión de verdad (lectura correcta sin el dispositivo) sí.
/// </summary>
public class DeviceEnumeratorTests : IDisposable
{
    private static readonly AudioDeviceInfo Laptop = new("{0.0.0.00000000}.laptop-speakers", "Altavoces del portátil");
    private static readonly AudioDeviceInfo Usb = new("{0.0.0.00000000}.usb-mixer", "Interfaz USB (mezcladora)");

    private readonly List<AudioDeviceInfo> _present = [Laptop, Usb];
    private AudioDeviceInfo? _default = Laptop;
    private bool _failing;
    private readonly NAudioDeviceEnumerator _enumerator;
    private readonly FakeAudioBackend _backend = new();
    private readonly AudioEngine _engine;
    private int _changed;

    public DeviceEnumeratorTests()
    {
        _enumerator = new NAudioDeviceEnumerator(NullLogger<NAudioDeviceEnumerator>.Instance,
            () => _failing ? throw new System.Runtime.InteropServices.COMException("enumeración fallida") : [.. _present],
            () => _failing ? throw new System.Runtime.InteropServices.COMException("enumeración fallida") : _default,
            listenToWindows: false);
        _enumerator.Changed += () => Interlocked.Increment(ref _changed);
        _engine = new AudioEngine(_backend, _enumerator, () => new AudioSettings { ChurchDeviceId = Usb.Id }, NullLogger.Instance);
    }

    public void Dispose() { _engine.Dispose(); _enumerator.Dispose(); }

    private void PlayOnUsb() => _engine.Play(7, @"C:\datos\media\files\ab\abc.mp3", 60_000, false, true, 100, 100, 1);

    [Fact]
    public void A_failed_read_keeps_the_last_good_list_instead_of_reporting_no_devices_and_is_not_a_change()
    {
        Assert.Equal(2, _enumerator.GetActiveDevices().Count);
        _failing = true;
        Assert.Equal([Laptop.Id, Usb.Id], _enumerator.GetActiveDevices().Select(d => d.Id));   // NO una lista vacía
        Assert.Equal(Laptop.Id, _enumerator.GetDefaultDevice()?.Id);
        _enumerator.Notify();                                                                    // el sondeo de 2 s o una notificación durante el fallo
        Assert.Equal(0, _changed);                                                               // sin lectura no hay noticia
    }

    [Fact]
    public void A_transient_enumeration_failure_does_NOT_pause_a_track_that_is_playing_on_the_church_device()
    {
        PlayOnUsb();
        _failing = true;
        _enumerator.Notify();   // Windows falla al enumerar mientras se conecta otro dispositivo
        _enumerator.Notify();
        Assert.Equal(AudioTrackPhase.Playing, _engine.Snapshot()!.Phase);
        Assert.Null(_engine.Snapshot()!.ErrorCode);
        Assert.DoesNotContain(_backend.Playbacks[0].Calls, c => c.StartsWith("pause", StringComparison.Ordinal));
    }

    [Fact]
    public void A_REAL_disconnection_after_the_failure_still_pauses_the_track_and_the_recovery_reports_no_false_change()
    {
        PlayOnUsb();
        _failing = true; _enumerator.Notify();
        _failing = false;
        _present.Remove(Usb); _default = Laptop;   // ahora la lectura es correcta y el USB ya no está
        _enumerator.Notify();
        Assert.Equal(AudioTrackPhase.DeviceLost, _engine.Snapshot()!.Phase);
        Assert.Equal(AudioErrorCodes.DeviceLost, _engine.Snapshot()!.ErrorCode);
    }

    [Fact]
    public void After_a_failure_a_successful_identical_read_is_not_a_change_either()
    {
        PlayOnUsb();
        _failing = true; _enumerator.Notify();
        _failing = false; _enumerator.Notify();   // la misma lista de antes
        Assert.Equal(0, _changed);
        Assert.Equal(AudioTrackPhase.Playing, _engine.Snapshot()!.Phase);
    }

    [Fact]
    public void A_connection_is_a_change_and_the_failure_never_hides_it_after_it_recovers()
    {
        _failing = true;
        _enumerator.Notify();
        _failing = false;
        _present.Add(new AudioDeviceInfo("{0.0.0.00000000}.aux", "Salida auxiliar"));
        _enumerator.Notify();
        Assert.Equal(1, _changed);
    }
}
