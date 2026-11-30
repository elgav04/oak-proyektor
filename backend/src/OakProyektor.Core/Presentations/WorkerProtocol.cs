using System.Text.Json;
using System.Text.Json.Serialization;

namespace OakProyektor.Core.Presentations;

/// <summary>
/// Un mensaje del conversor (<c>OakProyektor.RenderWorker.exe</c>) a la aplicación: UNA línea de JSON por la salida estándar. <b>Nunca lleva nombres de archivo, títulos ni texto de diapositivas</b>: solo códigos, números
/// y los nombres de los archivos que el propio conversor generó en su carpeta de salida (<c>001.png</c>…). <c>Event</c>: <c>pages</c> (total de diapositivas, tras abrir), <c>progress</c> (fase y avance), <c>slide</c>
/// (una imagen lista), <c>warning</c> (aviso con conteo: <c>hiddenSkipped</c>, <c>pageFailed</c>), <c>powerpoint</c> (la instancia de PowerPoint que arrancó el conversor y su versión), <c>done</c>, <c>error</c>.
/// </summary>
public sealed record WorkerEvent(
    string Event,
    string? Phase = null, int? Done = null, int? Total = null,
    int? Index = null, string? File = null, string? Thumb = null, int? Width = null, int? Height = null, long? Bytes = null,
    string? Code = null, int? Count = null, string? Hresult = null,
    int? Pid = null, long? StartTicks = null, bool? StartedByUs = null, string? Version = null, string? Build = null,
    int? Slides = null, int? Hidden = null);

public static class WorkerProtocol
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = false };

    public static string Serialize(WorkerEvent e) => JsonSerializer.Serialize(e, Options);

    /// <summary>Interpreta una línea; devuelve nulo si no es un mensaje del conversor (ruido de la consola, una línea vacía…). Nunca lanza.</summary>
    public static WorkerEvent? TryParse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{') return null;
        try { var e = JsonSerializer.Deserialize<WorkerEvent>(line, Options); return e is { Event.Length: > 0 } ? e : null; }
        catch (JsonException) { return null; }
    }

    public const string ExePath = "worker";
    public const string ExeName = "OakProyektor.RenderWorker.exe";
}
