using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using OakProyektor.Core.Audio;

namespace OakProyektor.App.Audio;

/// <summary>
/// Enumerador REAL de dispositivos de salida (NAudio / Core Audio de Windows). Escucha las notificaciones de Windows (<c>IMMNotificationClient</c>: dispositivo agregado, quitado, estado y
/// predeterminado cambiado) y, como RED DE SEGURIDAD, compara la lista cada 2 s por si una notificación no llega (USB y Bluetooth son justo donde fallan): cualquier diferencia dispara
/// <see cref="Changed"/>. Nunca lanza. El predeterminado es el del rol de consola, el que usa el navegador.
/// <para><b>Un fallo al LEER no es «no hay dispositivos»</b> (hallazgo I3): Windows puede fallar una enumeración un instante (al conectar otro USB o un auricular Bluetooth). Si se devolviera una lista
/// vacía, el motor creería que el dispositivo de la pista desapareció y la pausaría en pleno servicio. Ante un fallo de lectura se conserva la ÚLTIMA lista buena, no se considera un cambio y
/// no se dispara <see cref="Changed"/>; lo que sí es una desconexión de verdad llega por la notificación (lectura correcta sin ese dispositivo) y por el propio flujo de audio.</para>
/// </summary>
internal sealed class NAudioDeviceEnumerator : IAudioDeviceEnumerator
{
    private readonly ILogger<NAudioDeviceEnumerator> _logger;
    private readonly Func<IReadOnlyList<AudioDeviceInfo>> _readActive;
    private readonly Func<AudioDeviceInfo?> _readDefault;
    private readonly MMDeviceEnumerator? _notifier;
    private readonly MMDeviceNotificationClient? _client;
    private readonly Timer? _poll;
    private readonly object _gate = new();
    private IReadOnlyList<AudioDeviceInfo> _lastGood = [];
    private AudioDeviceInfo? _lastDefault;
    private bool _readFailing;
    private string _signature = "";
    private int _disposed;

    public NAudioDeviceEnumerator(ILogger<NAudioDeviceEnumerator> logger) : this(logger, ReadActiveFromWindows, ReadDefaultFromWindows, listenToWindows: true) { }

    /// <summary>Con lectores inyectados (las pruebas simulan un fallo de lectura sin tocar Windows). Con <paramref name="listenToWindows"/> falso no hay notificaciones ni sondeo: se llama a <see cref="Notify"/> a mano.</summary>
    internal NAudioDeviceEnumerator(ILogger<NAudioDeviceEnumerator> logger, Func<IReadOnlyList<AudioDeviceInfo>> readActive, Func<AudioDeviceInfo?> readDefault, bool listenToWindows)
    {
        _logger = logger; _readActive = readActive; _readDefault = readDefault;
        if (listenToWindows)
        {
            try
            {
                _notifier = new MMDeviceEnumerator();
                _client = _notifier.CreateNotificationClient(false);   // sin contexto de sincronización: los eventos llegan en un hilo de Windows
                _client.DeviceAdded += (_, _) => Notify();
                _client.DeviceRemoved += (_, _) => Notify();
                _client.DeviceStateChanged += (_, _) => Notify();
                _client.DefaultDeviceChanged += (_, e) => { if (e.Flow == DataFlow.Render) Notify(); };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudieron registrar las notificaciones de dispositivos de audio; solo se comparará la lista cada 2 s");
            }
        }
        _signature = ComputeSignature();
        if (listenToWindows) _poll = new Timer(_ => Notify(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    public event Action? Changed;

    /// <summary>Lee la lista; si Windows falla devuelve la última buena (y lo registra una sola vez por racha). Nunca lanza.</summary>
    private IReadOnlyList<AudioDeviceInfo> ReadActive(out bool failed)
    {
        try
        {
            var list = _readActive();
            lock (_gate) { _lastGood = list; _readFailing = false; }
            failed = false;
            return list;
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (!_readFailing) _logger.LogWarning(ex, "No se pudo leer la lista de dispositivos de audio; se conserva la última conocida");
                _readFailing = true;
                failed = true;
                return _lastGood;
            }
        }
    }

    private string ComputeSignature()
    {
        var active = ReadActive(out var failed);
        if (failed) { lock (_gate) return _signature; }   // sin lectura no hay noticia: la firma no cambia
        AudioDeviceInfo? def;
        try { def = _readDefault(); lock (_gate) _lastDefault = def; }
        catch (Exception) { lock (_gate) def = _lastDefault; }
        return string.Join('|', active.Select(d => d.Id + "=" + d.Name).Append("default=" + def?.Id));
    }

    /// <summary>Compara la lista actual con la anterior y avisa si cambió (llamado por las notificaciones de Windows y por el sondeo de 2 s).</summary>
    internal void Notify()
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            var signature = ComputeSignature();
            lock (_gate)
            {
                if (signature == _signature) return;
                _signature = signature;
            }
            Changed?.Invoke();
        }
        catch (Exception ex) { _logger.LogError(ex, "Falló el aviso de un cambio de dispositivos de audio"); }
    }

    public IReadOnlyList<AudioDeviceInfo> GetActiveDevices() => ReadActive(out _);

    public AudioDeviceInfo? GetDefaultDevice()
    {
        try { var def = _readDefault(); lock (_gate) _lastDefault = def; return def; }
        catch (Exception) { lock (_gate) return _lastDefault; }
    }

    private static IReadOnlyList<AudioDeviceInfo> ReadActiveFromWindows()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var collection = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        var list = new List<AudioDeviceInfo>();
        foreach (var device in collection)
        {
            try { list.Add(new AudioDeviceInfo(device.ID, device.FriendlyName)); }
            catch (Exception) { /* un dispositivo que desaparece mientras se lee */ }
            finally { device.Dispose(); }
        }
        return list;
    }

    private static AudioDeviceInfo? ReadDefaultFromWindows()
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, NAudioBackend.DefaultRole, out var device) || device is null) return null;
        using (device) return new AudioDeviceInfo(device.ID, device.FriendlyName);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _poll?.Dispose();
        try { _client?.Dispose(); } catch (Exception) { }
        try { _notifier?.Dispose(); } catch (Exception) { }
    }
}
