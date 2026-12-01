using OakProyektor.Core.Output;
using OakProyektor.Core.Presentations;

namespace OakProyektor.Ipc.Messages;

// Mensajes del módulo de presentaciones (protocolo v20; docs/DISENO_PRESENTACIONES.md §6). Los TÍTULOS y nombres de archivo viajan solo en las consultas y respuestas que los necesitan: los eventos, los errores y los
// registros llevan ids y conteos. Una diapositiva ya está convertida a imágenes al importar; en vivo solo se muestran imágenes.

/// <summary>Una presentación en la lista. <c>ThumbnailUrl</c> = miniatura de la primera diapositiva (nula si falta). <c>OriginalMissing</c>: sin el original conservado no se puede volver a convertir.</summary>
public sealed record PresentationItemDto(
    long Id, string Title, PresentationSourceType SourceType, string? OriginalFileName, long? SourceBytes, int SlideCount, int SkippedHidden, int MissingSlides, bool OriginalMissing,
    int LongSidePx, long ImagesBytes, int Revision, string? ThumbnailUrl, string CreatedAt, string UpdatedAt);

/// <summary><c>presentation.list</c>: <c>Query</c> filtra por título; como mucho 500 por consulta.</summary>
public sealed record PresentationListRequest(string? Query, int? Limit);

public sealed record PresentationListPayload(IReadOnlyList<PresentationItemDto> Items, bool Truncated, int TotalItems);

public sealed record PresentationGetRequest(long Id);

/// <summary>Una diapositiva. <c>Missing</c>: la imagen no está (sin fila o archivo desaparecido): se salta al navegar. <c>ThumbnailUrl</c> nula = sin miniatura.</summary>
public sealed record PresentationSlideDto(int Index, long? MediaId, string? ThumbnailUrl, int? Width, int? Height, bool Missing);

/// <summary><c>MixedAspect</c>: las diapositivas no tienen todas la misma proporción (el panel avisa: se muestran enteras, con franjas negras).</summary>
public sealed record PresentationDetailPayload(PresentationItemDto Item, IReadOnlyList<PresentationSlideDto> Slides, bool MixedAspect, IReadOnlyList<PlaylistRefDto> UsedInLists);

/// <summary>Reply de <c>presentation.getCapabilities</c>: lo ya calculado al arrancar (NO lanza PowerPoint). <c>PowerPoint.State</c>: <c>available</c> | <c>notInstalled</c>.</summary>
public sealed record PresentationPowerPointDto(string State, string? Version);

public sealed record PresentationCapabilitiesPayload(bool Pdf, PresentationPowerPointDto PowerPoint, int LongSidePx, int MaxSourceMiB, int MaxSlides);

/// <summary>
/// <c>presentation.import</c>: vuelve AL INSTANTE (la conversión corre en un hilo de fondo, UNA a la vez) y el resultado llega como <c>presentation.importFinished</c> con el id de este comando.
/// <c>Path</c> = ruta COMPLETA del archivo (viaja una vez y no se registra). <c>ReplaceId</c>/<c>ExpectedRevision</c>: actualizar esa presentación conservando su id. <c>AsNew</c>: importar como nueva aunque haya una parecida.
/// </summary>
public sealed record PresentationImportPayload(string Path, string? Title, int? LongSidePx, long? ReplaceId, int? ExpectedRevision, bool AsNew);

/// <summary><c>presentation.rerender</c>: «Volver a convertir» desde el original conservado (otra resolución si se pide). Igual que la importación: vuelve al instante y avisa por los mismos eventos.</summary>
public sealed record PresentationRerenderPayload(long Id, int ExpectedRevision, int? LongSidePx);

public sealed record PresentationRenamePayload(long Id, int ExpectedRevision, string Title);

/// <summary><c>presentation.delete</c>: una revisión caducada → <c>presentation.conflict</c> y no se borra nada. Los elementos de listas que la usan quedan «faltantes» (su cuenta llega en <c>presentation.changed</c>).</summary>
public sealed record PresentationDeletePayload(long Id, int ExpectedRevision);

/// <summary>
/// <c>presentation.show</c> (carril LENTO: valida los archivos de TODAS las diapositivas) abre la sesión y proyecta la diapositiva <c>Index</c> (desde 0). <c>Origin</c>: el elemento de la lista de donde viene (solo ids),
/// o nulo. <c>TransitionMs</c> nulo = el fundido por defecto (200 ms).
/// </summary>
public sealed record PresentationShowPayload(long PresentationId, int Index, SlideOrigin? Origin, int? TransitionMs);

/// <summary>
/// <c>presentation.goto</c> (carril EN VIVO: solo memoria) cambia de diapositiva dentro de la sesión ya abierta con <c>presentation.show</c>. Sin sesión de esa presentación, o si cambió, falla con
/// <c>presentation.notLoaded</c> y el panel manda <c>presentation.show</c> (una sola vez).
/// </summary>
public sealed record PresentationGotoPayload(long PresentationId, int Index, SlideOrigin? Origin, int? TransitionMs);

/// <summary>
/// <c>presentation.pickFile</c>: abre el diálogo nativo de archivos (la página no puede obtener la ruta real de un selector HTML ni de un archivo arrastrado). Vuelve al instante; la elección llega como
/// <c>presentation.filePicked</c> con el id del comando (<c>Path</c> nulo = canceló o no se pudo abrir). La ruta viaja solo al panel y no se registra.
/// </summary>
public sealed record PresentationFilePickedPayload(string CommandId, string? Path);

/// <summary>Avance de la conversión. <c>ImportId</c> = id del comando. Solo la fase y conteos: ni nombres ni rutas.</summary>
public sealed record PresentationImportProgressPayload(string ImportId, string Phase, long Done, long Total);

/// <summary>Un aviso de una importación que salió bien: <c>Code</c> (<c>hiddenSkipped</c>, <c>pagesReplaced</c>) y su cantidad.</summary>
public sealed record PresentationWarningDto(string Code, int Count);

/// <summary>Hace falta que el operador decida: <c>Kind</c> = <c>similar</c> (otra versión de un archivo ya importado). <c>ExistingId</c>: la presentación existente (el panel la consulta para mostrar su título).</summary>
public sealed record PresentationDecisionDto(string Kind, long ExistingId);

/// <summary>
/// Resultado de la importación (o de «volver a convertir»). Sin nombres ni rutas. <c>AlreadyImported</c>: ese mismo archivo ya estaba (no es un fallo): <c>PresentationId</c> es la existente. <c>Decision</c> no nulo =
/// <c>ErrorCode = presentation.needsDecision</c>: nada se importó todavía.
/// </summary>
public sealed record PresentationImportFinishedPayload(
    string ImportId, bool Ok, string? ErrorCode, string? ErrorMessage, long? PresentationId, int SlideCount, IReadOnlyList<PresentationWarningDto> Warnings, PresentationDecisionDto? Decision, bool AlreadyImported);

/// <summary>Resultado de un comando de presentaciones, correlacionado por su id. <c>Kind</c>: <c>created</c> | <c>updated</c> | <c>renamed</c> | <c>deleted</c>. <c>Count</c>: elementos de listas que quedaron «faltantes» al borrar.</summary>
public sealed record PresentationChangedPayload(string CommandId, string Kind, long? PresentationId, int Count);

/// <summary>Lo manda la SALIDA: la imagen del slide <c>SlideId</c> no se pudo mostrar. El backend lo ignora si ya no es el slide actual.</summary>
public sealed record OutputReportContentFailurePayload(string SlideId, ContentFailureReason Reason);

/// <summary>Al panel: el aviso en español, con la posición de la diapositiva (nunca nombres).</summary>
public sealed record OutputContentFailedPayload(ContentFailureReason Reason, string Message, int? SlideNumber);
