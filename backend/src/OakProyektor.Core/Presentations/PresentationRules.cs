using OakProyektor.Core.Media;
using OakProyektor.Core.Output;

namespace OakProyektor.Core.Presentations;

// Reglas puras de la importación de presentaciones (docs/DISENO_PRESENTACIONES.md §1 y §2). Sin E/S salvo lo que se inyecta (IMediaFileSystem); nunca lanzan.

/// <summary>Por qué ruta se convierte: PowerPoint por COM (.ppt/.pptx, la principal) o <c>Windows.Data.Pdf</c> (.pdf, el respaldo).</summary>
public enum RenderRoute { PowerPoint, Pdf }

public static class ConversionErrorCodes
{
    public const string SourceInvalid = "presentation.sourceInvalid";
    public const string NotPdf = "presentation.notPdf";
    public const string TooLarge = "presentation.tooLarge";
    public const string TooManyPages = "presentation.tooManyPages";
    public const string PasswordProtected = "presentation.passwordProtected";
    public const string Corrupt = "presentation.corrupt";
    public const string PageFailed = "presentation.pageFailed";
    public const string PowerPointMissing = "presentation.powerPointMissing";
    public const string PowerPointBusy = "presentation.powerPointBusy";
    public const string PowerPointNeedsAttention = "presentation.powerPointNeedsAttention";
    public const string PowerPointFailed = "presentation.powerPointFailed";
    public const string ConvertStalled = "presentation.convertStalled";
    public const string ConvertTimeout = "presentation.convertTimeout";
    public const string WorkerCrashed = "presentation.workerCrashed";
    /// <summary>Falta el ejecutable del conversor o está dañado: la aplicación sigue funcionando, solo no se pueden importar presentaciones.</summary>
    public const string WorkerUnavailable = "presentation.workerUnavailable";
    public const string NeedsDecision = "presentation.needsDecision";
    public const string OriginalMissing = "presentation.originalMissing";
    public const string EmptyPresentation = "presentation.emptyPresentation";
    public const string AlreadyImported = "presentation.alreadyImported";
    public const string ImportFailed = "presentation.importFailed";
}

/// <summary>Los textos en español (nunca citan nombres ni rutas del operador). Los de PowerPoint terminan SIEMPRE con la salida del PDF, salvo el de «PowerPoint abierto», que dice exactamente qué hacer.</summary>
public static class PresentationMessages
{
    public const string PdfHint = "Exporta la presentación a PDF desde PowerPoint (Archivo → Exportar → PDF) e impórtala.";
    /// <summary>El texto acordado con el usuario: nunca se cierra PowerPoint por él.</summary>
    public const string PowerPointOpen = "PowerPoint está abierto. Cierra PowerPoint (guarda tus cambios) y vuelve a importar.";

    public static string For(string code, RenderRoute? route = null) => code switch
    {
        ConversionErrorCodes.PowerPointMissing => "Este equipo no tiene PowerPoint. " + PdfHint,
        ConversionErrorCodes.PowerPointBusy => PowerPointOpen,
        ConversionErrorCodes.PowerPointNeedsAttention => "PowerPoint necesita atención (contraseña, reparación del archivo o activación) y no se pudo importar. " + PdfHint,
        ConversionErrorCodes.PowerPointFailed => "PowerPoint no pudo abrir o convertir la presentación. " + PdfHint,
        ConversionErrorCodes.ConvertStalled => "La conversión se quedó sin avanzar y se canceló. No se cambió nada." + (route == RenderRoute.PowerPoint ? " " + PdfHint : ""),
        ConversionErrorCodes.ConvertTimeout => "La conversión tardó demasiado y se canceló. No se cambió nada." + (route == RenderRoute.PowerPoint ? " " + PdfHint : ""),
        ConversionErrorCodes.WorkerCrashed => "La conversión falló. No se cambió nada." + (route == RenderRoute.PowerPoint ? " " + PdfHint : ""),
        ConversionErrorCodes.WorkerUnavailable => "El conversor de presentaciones no está disponible (puede que la instalación esté dañada). El resto de la aplicación funciona con normalidad.",
        ConversionErrorCodes.PasswordProtected => route == RenderRoute.Pdf
            ? "Este PDF está protegido con contraseña. Quita la protección (o imprímelo a un PDF nuevo) e impórtalo otra vez."
            : "Esta presentación está protegida con contraseña. Quita la protección o exporta la presentación a PDF sin contraseña e impórtala.",
        ConversionErrorCodes.Corrupt => route == RenderRoute.Pdf ? "El PDF está dañado o incompleto." : "La presentación está dañada o incompleta. " + PdfHint,
        ConversionErrorCodes.NotPdf => "Este archivo no es un PDF válido.",
        ConversionErrorCodes.TooLarge => $"El archivo es demasiado grande (máximo {PresentationImportLimits.Default.MaxSourceBytes / (1024 * 1024)} MiB).",
        ConversionErrorCodes.TooManyPages => $"La presentación tiene demasiadas diapositivas (máximo {PresentationImportLimits.Default.MaxSlides}).",
        ConversionErrorCodes.EmptyPresentation => "La presentación no tiene diapositivas que importar (todas están ocultas o vacía).",
        ConversionErrorCodes.OriginalMissing => "Falta el archivo original de esta presentación. Impórtala de nuevo.",
        ConversionErrorCodes.SourceInvalid => "No se puede leer ese archivo.",
        ConversionErrorCodes.AlreadyImported => "Esa presentación ya está importada.",
        _ => "No se pudo importar la presentación.",
    };
}

/// <summary>Topes de una importación (decididos con el usuario; configurables en <c>settings.json</c> en la etapa 3).</summary>
public sealed record PresentationImportLimits(long MaxSourceBytes, int MaxSlides, int LongSidePx, long PngToJpegBytes)
{
    public static PresentationImportLimits Default { get; } = new(100L * 1024 * 1024, 100, PresentationLimits.DefaultLongSidePx, 3L * 1024 * 1024);
}

/// <summary>
/// Tiempos límite de la conversión, MEDIDOS en S2/S3 y con margen de 10 a 20 veces (provisionales hasta probarlos en el equipo de la iglesia). Sin avance durante <see cref="StartupNoProgress"/> (arranque y apertura:
/// PowerPoint tarda 0,7–1,5 s en arrancar y 0,2–0,6 s en abrir) o <see cref="PerSlideNoProgress"/> (una diapositiva: ≤ 0,3 s medido) se cancela; el total es <c>TotalBase + PerSlideTotal × diapositivas</c> con un tope.
/// </summary>
public sealed record RenderTimeouts(TimeSpan StartupNoProgress, TimeSpan PerSlideNoProgress, TimeSpan TotalBase, TimeSpan PerSlideTotal, TimeSpan TotalCap)
{
    public static RenderTimeouts For(RenderRoute route) => route == RenderRoute.PowerPoint
        ? new RenderTimeouts(TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(10))
        : new RenderTimeouts(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(5));

    public TimeSpan TotalFor(int slides) { var t = TotalBase + PerSlideTotal * Math.Max(0, slides); return t > TotalCap ? TotalCap : t; }
}

/// <summary>El tamaño de cada imagen: el LADO LARGO a <c>longSide</c> y la proporción de la propia diapositiva (decisión 3 y 4: manda la presentación, no el proyector; nunca recorta, nunca estira).</summary>
public static class SlideImagePlanner
{
    public static (int Width, int Height) Plan(double widthPt, double heightPt, int longSide)
    {
        longSide = Math.Clamp(longSide, 1, 16384);
        if (!(widthPt > 0) || !(heightPt > 0) || double.IsInfinity(widthPt) || double.IsInfinity(heightPt)) return (longSide, (int)Math.Round(longSide * 9.0 / 16.0));   // dato ausente o absurdo: 16:9
        var scale = longSide / Math.Max(widthPt, heightPt);
        return (Math.Max(1, (int)Math.Round(widthPt * scale)), Math.Max(1, (int)Math.Round(heightPt * scale)));
    }
}

/// <summary>Lo que se sabe de un archivo de presentación ya validado.</summary>
public sealed record PresentationSource(string Path, PresentationSourceType SourceType, RenderRoute Route, string Ext, long Length, string FileName);

public sealed record PresentationSourceValidation(PresentationSource? Source, string? Code)
{
    public bool IsValid => Source is not null;
}

/// <summary>
/// Valida de dónde se importa una presentación: extensión (<c>.pdf</c>, <c>.ppt</c>, <c>.pptx</c>), ruta, existencia y tamaño (<see cref="PresentationImportLimits.MaxSourceBytes"/>) sin abrir nada; y, sobre la COPIA LOCAL,
/// la FIRMA del archivo sin interpretar su contenido (decisión: nada de leer el XML del .pptx). Un «.pptx» que empieza con la firma de documento compuesto de Office (D0 CF 11 E0) está CIFRADO con contraseña
/// (PowerPoint abriría un diálogo visible y se quedaría esperando: spike S3); un «.ppt» siempre empieza así, y su contraseña solo la detecta el vigilante de ventanas del conversor.
/// </summary>
public static class PresentationSourceValidator
{
    public static readonly IReadOnlyList<string> Extensions = [".pdf", ".ppt", ".pptx"];

    public static PresentationSourceValidation Validate(string? rawPath, IMediaFileSystem fs, long maxBytes)
    {
        var (canonical, failure) = ImportSourceValidator.CanonicalizePath(rawPath);
        if (canonical is null) return new PresentationSourceValidation(null, ConversionErrorCodes.SourceInvalid);
        var ext = Path.GetExtension(canonical).ToLowerInvariant();
        var type = ext switch { ".pdf" => PresentationSourceType.Pdf, ".ppt" => PresentationSourceType.Ppt, ".pptx" => PresentationSourceType.Pptx, _ => (PresentationSourceType?)null };
        if (type is null) return new PresentationSourceValidation(null, ConversionErrorCodes.SourceInvalid);   // otros formatos (.pptm, .odp…): se pide el PDF (el mensaje lo pone quien llama)
        var probe = fs.Probe(canonical);
        if (!probe.Exists || probe.Length == 0) return new PresentationSourceValidation(null, ConversionErrorCodes.SourceInvalid);
        if (probe.Length > maxBytes) return new PresentationSourceValidation(null, ConversionErrorCodes.TooLarge);
        return new PresentationSourceValidation(new PresentationSource(canonical, type.Value, type == PresentationSourceType.Pdf ? RenderRoute.Pdf : RenderRoute.PowerPoint, ext, probe.Length, Path.GetFileName(canonical)), null);
    }

    /// <summary>¿La extensión se admite? (para decidir el mensaje: una extensión desconocida pide el PDF.)</summary>
    public static bool IsSupportedExtension(string? rawPath) =>
        ImportSourceValidator.CanonicalizePath(rawPath).Canonical is { } p && Extensions.Contains(Path.GetExtension(p).ToLowerInvariant());

    /// <summary>La firma de los primeros bytes de la copia local frente a lo que dice la extensión. Devuelve nulo si todo cuadra, o el código del rechazo.</summary>
    public static string? CheckSignature(PresentationSourceType type, ReadOnlySpan<byte> head)
    {
        var isOle = head.Length >= 4 && head[0] == 0xD0 && head[1] == 0xCF && head[2] == 0x11 && head[3] == 0xE0;
        var isZip = head.Length >= 4 && head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04;
        switch (type)
        {
            case PresentationSourceType.Pdf:
                return head[..Math.Min(head.Length, 1024)].IndexOf("%PDF-"u8) >= 0 ? null : ConversionErrorCodes.NotPdf;
            case PresentationSourceType.Ppt:
                return isOle ? null : ConversionErrorCodes.Corrupt;
            case PresentationSourceType.Pptx:
                if (isOle) return ConversionErrorCodes.PasswordProtected;     // un .pptx cifrado es un documento compuesto, no un ZIP
                return isZip ? null : ConversionErrorCodes.Corrupt;
            default:
                return ConversionErrorCodes.SourceInvalid;
        }
    }
}

/// <summary>Clasifica los fallos de carga de <c>Windows.Data.Pdf</c> por HRESULT (medidos en S2).</summary>
public static class PdfFailure
{
    public const int WrongPassword = unchecked((int)0x8007052B);

    public static string Classify(int hresult) => hresult == WrongPassword ? ConversionErrorCodes.PasswordProtected : ConversionErrorCodes.Corrupt;
}
