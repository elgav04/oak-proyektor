namespace OakProyektor.Core.Output;

/// <summary>Tipo de fondo (capa 1). Camel case en el protocolo: none, color, image, video.</summary>
public enum BackgroundKind
{
    None,
    Color,
    Image,
    Video,
}

public enum TextAlign
{
    Left,
    Center,
    Right,
}

public enum VerticalAlign
{
    Top,
    Middle,
    Bottom,
}

/// <summary>
/// Capa 1, Fondo. <see cref="Color"/> es SIEMPRE un color válido: es el fondo de <c>color</c> y, para imagen y video, el color sólido al que cae la salida
/// si el medio no se puede reproducir (nunca negro por sorpresa) y que se ve mientras el medio carga. <see cref="MediaUrl"/> es una URL <c>file:///</c>
/// ya VALIDADA por el backend (<see cref="MediaPathValidator"/>); la salida no valida ni decide nada. El video va en bucle (siempre) y silenciado por defecto.
/// </summary>
/// <param name="FileName">Nombre del archivo, solo para mostrarlo en el panel.</param>
/// <param name="TransitionMs">Duración del fundido al cambiar a ESTE fondo.</param>
/// <param name="Warning">Aviso para el panel sobre el medio (<c>removableDrive</c>: está en una unidad extraíble y puede desaparecer); la salida lo ignora.</param>
/// <param name="Loop">v20: el video de fondo se repite (por defecto, siempre fue así). Con <c>false</c> se reproduce una vez y se queda en su ÚLTIMO fotograma (no vuelve al color de reserva).
/// Solo afecta al video; para imagen y color no significa nada. Cambiarlo en el mismo medio NO lo reinicia ni lo remonta.</param>
/// <param name="Retry">Contador de reintentos (v9). Cada vez que el operador reaplica o pulsa «Reintentar» sobre el MISMO medio sube en uno: así el estado cambia (no se descarta
/// como idéntico) y la salida, si ese medio había fallado, lo intenta de nuevo. Un medio que se reproduce bien lo ignora (no se reinicia). Vuelve a 0 al cambiar de medio.</param>
public sealed record BackgroundLayer(BackgroundKind Kind, string Color, string? MediaUrl, string? FileName, bool Muted, int TransitionMs, string? Warning, int Retry = 0, bool Loop = true)
{
    public const string DefaultColor = "#000000";
    public const string RemovableDriveWarning = "removableDrive";
    public const int DefaultTransitionMs = 600;

    public static BackgroundLayer Empty { get; } = new(BackgroundKind.None, DefaultColor, null, null, true, 0, null);

    public static BackgroundLayer OfColor(string color, int transitionMs = DefaultTransitionMs) => new(BackgroundKind.Color, color, null, null, true, transitionMs, null);
}

/// <summary>Un bloque de texto del slide (un párrafo o estrofa). Puede contener saltos de línea.</summary>
public sealed record TextBlock(string Text);

/// <summary>
/// Tema del texto. Todas las medidas están en píxeles del LIENZO VIRTUAL de 1920×1080 (<see cref="OutputCanvas"/>), no de la pantalla real.
/// Con <see cref="AutoFit"/> el texto se reduce (nunca por debajo de <see cref="MinFontSize"/>) hasta caber en el área definida por los márgenes.
/// </summary>
public sealed record TextTheme(
    string FontFamily, int FontSize, string Color,
    int OutlineWidth, string OutlineColor, int ShadowBlur, int ShadowOffset, string ShadowColor,
    TextAlign Align, VerticalAlign VerticalAlign, double LineHeight,
    int MarginTop, int MarginRight, int MarginBottom, int MarginLeft,
    bool AutoFit, int MinFontSize)
{
    public static TextTheme Default { get; } = new(
        "Arial, sans-serif", 72, "#FFFFFF",
        0, "#000000", 8, 3, "#000000CC",
        TextAlign.Center, VerticalAlign.Middle, 1.25,
        80, 120, 80, 120,
        true, 28);
}

/// <summary>
/// De dónde viene un slide proyectado desde una LISTA DE CULTO (protocolo v13). Solo identificadores y números: nunca texto. <c>ItemType</c>: <c>song</c> | <c>passage</c>;
/// <c>Position</c> = diapositiva (canción) o página (pasaje) dentro del elemento, desde 0. Con esto el panel deriva el elemento activo del estado que confirma el backend,
/// sin comparar texto (la misma canción dos veces en la lista, o un panel recargado, no lo confunden). La salida lo ignora. No se comprueba contra la BD: proyectar no depende de ella
/// (si el elemento ya no existe, simplemente no corresponde a ninguna fila de la lista).
/// </summary>
public sealed record SlideOrigin(long PlaylistId, long ItemId, string ItemType, int Position)
{
    public const string Song = "song";
    public const string Passage = "passage";
    /// <summary>Un video o un audio de la biblioteca activado desde la lista (v19). <c>Position</c> es siempre 0.</summary>
    public const string Media = "media";
    /// <summary>Una diapositiva de una presentación activada desde la lista (v20). <c>Position</c> = índice de la diapositiva (desde 0).</summary>
    public const string Presentation = "presentation";
    public const int MaxPosition = 9999;
}

/// <summary>
/// La imagen de una diapositiva de presentación (v20): <see cref="Url"/> = URL <c>file:///</c> de SU imagen, ya validada por el backend (la salida nunca recibe una ruta del cliente); <see cref="Preload"/> = hasta
/// <see cref="MaxPreload"/> URL de las diapositivas vecinas, para que la salida las tenga decodificadas antes de que lleguen. <see cref="PresentationId"/> e <see cref="Index"/> (desde 0) dicen QUÉ diapositiva es: el panel
/// deriva de ellos «qué presentación está en vivo y en qué diapositiva» del estado que confirma el backend (nunca de una marca propia), así que sobrevive a recargar el panel y sirve al control remoto.
/// </summary>
public sealed record SlideImage(string Url, IReadOnlyList<string> Preload, long PresentationId, int Index)
{
    public const int MaxPreload = 3;
}

/// <summary>
/// Capa 2, Contenido: un slide. <see cref="Id"/> identifica el slide (la salida hace el fundido solo cuando cambia). <see cref="Origin"/> es nulo si no viene de una lista (Biblia o Canciones sueltas).
/// <see cref="Image"/> (v20): si no es nulo es una diapositiva de presentación (<see cref="Blocks"/> vacío, el tema no se usa) y la salida pinta SU imagen en vez del texto.
/// </summary>
public sealed record Slide(string Id, IReadOnlyList<TextBlock> Blocks, TextTheme Theme, SlideOrigin? Origin = null, SlideImage? Image = null);

/// <param name="Slide">El slide actual; null = sin contenido (solo fondo).</param>
/// <param name="TransitionMs">Duración del crossfade al llegar el slide siguiente (o al quitarlo).</param>
public sealed record ContentLayer(Slide? Slide, int TransitionMs)
{
    public const int DefaultTransitionMs = 400;
    public static ContentLayer Empty { get; } = new(null, DefaultTransitionMs);
}

/// <summary>
/// Capa 3, Superposiciones (v15): la ALERTA (cinta estática o con desplazamiento), o nulo si no hay ninguna. Una sola alerta activa: mostrar otra la reemplaza.
/// Los controles maestros la ocultan igual que al contenido (Texto limpio, Negro y Logo), salvo Freeze: la alerta NO se congela (ver <see cref="OutputState"/>).
/// </summary>
public sealed record OverlayLayer(AlertOverlay? Alert)
{
    public static OverlayLayer Empty { get; } = new((AlertOverlay?)null);
}

/// <summary>El lienzo virtual de la salida: el diseño es idéntico en cualquier resolución porque se escala a la ventana.</summary>
public static class OutputCanvas
{
    public const int Width = 1920;
    public const int Height = 1080;
}
