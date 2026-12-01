namespace OakProyektor.Core.Presentations;

// Modelo del módulo de presentaciones (docs/DISENO_PRESENTACIONES.md §4; migración 15). Una presentación son imágenes (una por diapositiva, filas ocultas de MediaItems) más el ORIGINAL conservado
// (.ppt, .pptx o .pdf, otra fila oculta) para poder volver a convertirla. Nada aquí lleva texto de diapositivas: solo datos de archivos y conteos.

/// <summary>Cómo se creó la presentación (columna <c>Presentations.SourceType</c>). <c>Custom</c> es el valor heredado de la migración 1 (nadie lo crea).</summary>
public enum PresentationSourceType { Custom, Pdf, Ppt, Pptx }

public static class PresentationErrorCodes
{
    public const string NotFound = "presentation.notFound";
    /// <summary>La revisión que el panel tenía ya no es la actual (otra importación o cambio): no se cambia nada.</summary>
    public const string Conflict = "presentation.conflict";
    public const string Busy = "presentation.busy";
    public const string InvalidRequest = "presentation.invalidRequest";
    /// <summary>Ya hay una presentación con el MISMO original (mismo SHA-256).</summary>
    public const string DuplicateSource = "presentation.duplicateSource";
    /// <summary><c>presentation.goto</c> sin una sesión abierta con <c>presentation.show</c> (o invalidada): el panel manda show una sola vez.</summary>
    public const string NotLoaded = "presentation.notLoaded";
    /// <summary>La diapositiva pedida no tiene imagen (falta el archivo): se salta al navegar.</summary>
    public const string SlideMissing = "presentation.slideMissing";
}

/// <summary>Fallo esperado del módulo de presentaciones. El mensaje NUNCA cita títulos, nombres de archivo ni rutas del operador.</summary>
public sealed class PresentationException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}

public static class PresentationLimits
{
    public const int MaxTitleChars = 120;
    /// <summary>Tope de cordura del repositorio; el tope real de una importación (por omisión 100) lo decide el servicio con los ajustes.</summary>
    public const int HardMaxSlides = 1000;
    public const int MaxListed = 500;
    public const int DefaultLongSidePx = 1920;
    public const int MinLongSidePx = 960;
    public const int MaxLongSidePx = 3840;
}

/// <summary>
/// Una presentación tal como la ve la lista. <c>MissingSlides</c>: diapositivas cuya imagen falta (sin fila o con el archivo desaparecido tras «Verificar biblioteca»). <c>OriginalMissing</c>: falta el original
/// conservado (no se puede volver a convertir). <c>ImagesBytes</c>: lo que ocupan las imágenes (las repetidas cuentan una vez); el original está en <c>SourceBytes</c>.
/// </summary>
public sealed record PresentationSummary(
    long Id, string Title, PresentationSourceType SourceType, long? SourceMediaId, string? SourceSha256, string? OriginalFileName, long? SourceBytes,
    int SlideCount, int SkippedHidden, int LongSidePx, int Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    int MissingSlides, bool OriginalMissing, long ImagesBytes, long? FirstSlideMediaId, bool FirstSlideHasThumbnail);

/// <summary>Una diapositiva. <c>MediaId</c> nulo = la imagen ya no existe. <c>Sha256</c> y <c>Ext</c> dan el archivo en <c>media\files</c>.</summary>
public sealed record PresentationSlideRow(int Index, long? MediaId, int? Width, int? Height, bool HasThumbnail, bool Missing, string? Sha256, string? Ext);

public sealed record PresentationDetail(PresentationSummary Summary, IReadOnlyList<PresentationSlideRow> Slides);

public sealed record PresentationListResult(IReadOnlyList<PresentationSummary> Items, bool Truncated, int TotalPresentations);

/// <summary>Una imagen de diapositiva ya convertida y guardada en <c>files\</c> (el servicio de importación la movió allí antes del alta).</summary>
public sealed record NewSlideImage(string Sha256, string Ext, long Bytes, int Width, int Height, bool HasThumbnail);

/// <summary>El original conservado (copia en <c>files\</c> con su SHA-256 como nombre).</summary>
public sealed record NewOriginal(string Sha256, string Ext, long Bytes, string OriginalFileName);

/// <summary>Todo lo que el alta de una presentación necesita: el servicio de importación ya convirtió y movió los archivos; el repositorio solo da de alta las filas (UNA transacción).</summary>
public sealed record PresentationImport(
    string Title, PresentationSourceType SourceType, NewOriginal Original, IReadOnlyList<NewSlideImage> Slides, int SkippedHidden, int LongSidePx);

/// <summary>Una fila de <c>MediaItems</c> que el alta CREÓ (no una reutilizada): si luego algo falla hay que borrar su archivo; si todo sale bien, es la que hay que dejar en <c>files\</c>.</summary>
public sealed record CreatedMediaRow(long MediaId, string Sha256, string Ext, bool IsOriginal);

public sealed record PresentationSaveResult(PresentationSummary Presentation, IReadOnlyList<CreatedMediaRow> CreatedRows);

/// <summary>Una fila oculta que ninguna presentación usa y que se borró; el llamador borra su archivo (y su miniatura).</summary>
public sealed record CollectedMediaRow(long MediaId, string Sha256, string Ext, bool HadThumbnail);

public sealed record PresentationDeleteResult(bool Existed, int ListItemsLeftMissing);
