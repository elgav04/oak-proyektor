using Microsoft.Extensions.Logging;
using OakProyektor.App.Media;
using OakProyektor.App.Presentations;
using OakProyektor.Core.Media;
using OakProyektor.Core.Output;
using OakProyektor.Core.Presentations;
using OakProyektor.Data;
using OakProyektor.Data.Media;
using OakProyektor.Data.Presentations;
using OakProyektor.Ipc;
using OakProyektor.Ipc.Messages;

namespace OakProyektor.App.Handlers;

/// <summary>
/// Presentaciones (protocolo v20). Los títulos y nombres de archivo viajan solo en las consultas y respuestas que los necesitan; los errores, los eventos y los registros llevan códigos, ids y conteos. Todo lo que
/// toca disco, la BD o lanza el conversor va por el carril LENTO; las lecturas y <c>presentation.goto</c> (solo memoria), por el EN VIVO; cancelar, por el de prioridad.
/// </summary>
internal static class PresentationIpc
{
    public const int DefaultTransitionMs = 200;
    /// <summary>Validar los archivos de TODAS las diapositivas (hasta 100, en el disco local de datos) con un tope: una unidad atascada no retiene el carril lento para siempre.</summary>
    public static readonly TimeSpan ValidateTimeout = TimeSpan.FromSeconds(10);

    public static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try { return await action().ConfigureAwait(false); }
        catch (PresentationException ex) { throw new IpcException(ex.Code, ex.Message, ex); }
        catch (MediaException ex) { throw new IpcException(ex.Code, ex.Message, ex); }
        catch (DatabaseUnavailableException ex) { throw new IpcException("database.unavailable", ex.Message, ex); }
    }

    public static PresentationItemDto Map(PresentationSummary s, MediaStorage storage) => new(
        s.Id, s.Title, s.SourceType, s.OriginalFileName, s.SourceBytes, s.SlideCount, s.SkippedHidden, s.MissingSlides, s.OriginalMissing, s.LongSidePx, s.ImagesBytes, s.Revision,
        s.FirstSlideMediaId is { } first && s.FirstSlideHasThumbnail ? ThumbUrl(storage, first, s.Revision) : null, MediaRepository.Stamp(s.CreatedAt), MediaRepository.Stamp(s.UpdatedAt));

    public static string ThumbUrl(MediaStorage storage, long mediaId, int revision) => MediaPathValidator.ToFileUrl(storage.ThumbPathFor(mediaId)) + "?r=" + revision;

    /// <summary>¿Las diapositivas no tienen todas la misma proporción? (tolerancia del 2 %: el redondeo de píxeles no cuenta).</summary>
    public static bool MixedAspect(IEnumerable<PresentationSlideRow> slides)
    {
        var ratios = slides.Where(s => s.Width is > 0 && s.Height is > 0).Select(s => (double)s.Width!.Value / s.Height!.Value).ToList();
        return ratios.Count > 1 && ratios.Max() / ratios.Min() > 1.02;
    }

    public static IpcException Invalid(string message) => new(PresentationErrorCodes.InvalidRequest, message);

    /// <summary>El lado largo de las imágenes (nulo = el configurado): un valor absurdo (0, negativo, gigantesco) llenaría el disco o la memoria del conversor; se rechaza ANTES de lanzar nada.</summary>
    public static void ValidateLongSide(int? longSidePx)
    {
        if (longSidePx is { } v && (v < PresentationLimits.MinLongSidePx || v > PresentationLimits.MaxLongSidePx))
            throw Invalid($"El tamaño de las imágenes debe estar entre {PresentationLimits.MinLongSidePx} y {PresentationLimits.MaxLongSidePx} píxeles de lado largo.");
    }

    /// <summary>Lo común de <c>show</c> y <c>goto</c>: el origen (si viene) es de una presentación y coincide con la diapositiva pedida, y el fundido es válido.</summary>
    public static (SlideOrigin? Origin, int TransitionMs) ValidateTarget(long presentationId, int index, SlideOrigin? origin, int? transitionMs)
    {
        if (presentationId < 1 || index < 0) throw Invalid("La presentación o la diapositiva pedida no es válida.");
        var ms = transitionMs ?? DefaultTransitionMs;
        if (ContentValidator.ValidateTransition(ms, "Contenido") is { } t) throw new IpcException("output.invalidContent", t);
        if (origin is not null)
        {
            if (ContentValidator.ValidateOrigin(origin) is { } problem) throw new IpcException("output.invalidContent", problem);
            if (origin.ItemType != SlideOrigin.Presentation || origin.Position != index) throw Invalid("El origen de una diapositiva debe ser de tipo «presentation» y con su misma posición.");
        }
        // Sin origen (una diapositiva abierta desde la pestaña «Presentaciones», no desde una lista) el slide no lleva origen: el panel no deriva ningún elemento activo de una lista.
        return (origin, ms);
    }

    public static SlideImage ImageFor(PresentationSessionStore.Session session, int index)
    {
        if (index >= session.Urls.Count) throw Invalid("La presentación no tiene esa diapositiva.");
        var url = session.Urls[index] ?? throw new IpcException(PresentationErrorCodes.SlideMissing, $"La diapositiva {index + 1} no está disponible (falta el archivo).");
        return new SlideImage(url, session.PreloadFor(index), session.PresentationId, index);
    }
}

internal sealed class PresentationListHandler(IPresentationRepository presentations, MediaStorage storage) : IIpcHandler
{
    public string Kind => IpcKind.Query;
    public string Type => IpcTypes.PresentationList;
    public async Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var r = request.GetPayload<PresentationListRequest>();
        var limit = Math.Clamp(r.Limit ?? PresentationLimits.MaxListed, 1, PresentationLimits.MaxListed);
        var result = await PresentationIpc.RunAsync(() => presentations.ListAsync(r.Query, limit, cancellationToken)).ConfigureAwait(false);
        return new PresentationListPayload([.. result.Items.Select(i => PresentationIpc.Map(i, storage))], result.Truncated, result.TotalPresentations);
    }
}

internal sealed class PresentationGetHandler(IPresentationRepository presentations, MediaStorage storage) : IIpcHandler
{
    public string Kind => IpcKind.Query;
    public string Type => IpcTypes.PresentationGet;
    public async Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var id = request.GetPayload<PresentationGetRequest>().Id;
        var detail = await PresentationIpc.RunAsync(() => presentations.GetAsync(id, cancellationToken)).ConfigureAwait(false)
            ?? throw new IpcException(PresentationErrorCodes.NotFound, "La presentación ya no existe.");
        var revision = detail.Summary.Revision;
        return new PresentationDetailPayload(PresentationIpc.Map(detail.Summary, storage),
            [.. detail.Slides.Select(s => new PresentationSlideDto(s.Index, s.MediaId, s.MediaId is { } m && s.HasThumbnail ? PresentationIpc.ThumbUrl(storage, m, revision) : null, s.Width, s.Height, s.Missing))],
            PresentationIpc.MixedAspect(detail.Slides),
            [.. (await PresentationIpc.RunAsync(() => presentations.ListsUsingAsync(id, cancellationToken)).ConfigureAwait(false)).Select(l => new PlaylistRefDto(l.Id, l.Name, l.ServiceDate))]);
    }
}

/// <summary>Lo ya calculado: si el conversor está (PDF), la versión de PowerPoint (registro; NO lo lanza) y los topes. Se calcula una vez, la primera vez que se pregunta.</summary>
internal sealed class PresentationGetCapabilitiesHandler(IRenderWorker worker, IPowerPointDetector detector) : IIpcHandler
{
    private readonly Lazy<PowerPointInfo> _powerPoint = new(detector.Detect);
    public string Kind => IpcKind.Query;
    public string Type => IpcTypes.PresentationGetCapabilities;
    public Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var limits = PresentationImportLimits.Default;
        var ppt = _powerPoint.Value;
        return Task.FromResult<object?>(new PresentationCapabilitiesPayload(worker.IsAvailable, new PresentationPowerPointDto(ppt.Installed && worker.IsAvailable ? "available" : "notInstalled", ppt.Installed ? ppt.Version : null),
            limits.LongSidePx, (int)(limits.MaxSourceBytes / (1024 * 1024)), limits.MaxSlides));
    }
}

/// <summary>Vuelve AL INSTANTE: la conversión corre en un hilo de fondo (una a la vez) y el resultado llega como <c>presentation.importFinished</c> con el id de este comando.</summary>
internal sealed class PresentationImportHandler(PresentationImportService importer) : IIpcHandler
{
    public string Kind => IpcKind.Command;
    public string Type => IpcTypes.PresentationImport;
    public async Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var p = request.GetPayload<PresentationImportPayload>();
        PresentationIpc.ValidateLongSide(p.LongSidePx);
        await PresentationIpc.RunAsync(() => { importer.Start(request.Id, new PresentationImportRequest(p.Path, p.Title, p.LongSidePx, p.ReplaceId, p.ExpectedRevision, p.AsNew)); return Task.FromResult(0); }).ConfigureAwait(false);
        return null;
    }
}

internal sealed class PresentationRerenderHandler(PresentationImportService importer) : IIpcHandler
{
    public string Kind => IpcKind.Command;
    public string Type => IpcTypes.PresentationRerender;
    public async Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var p = request.GetPayload<PresentationRerenderPayload>();
        PresentationIpc.ValidateLongSide(p.LongSidePx);
        await PresentationIpc.RunAsync(() => { importer.StartRerender(request.Id, new PresentationRerenderRequest(p.Id, p.ExpectedRevision, p.LongSidePx)); return Task.FromResult(0); }).ConfigureAwait(false);
        return null;
    }
}

/// <summary>Carril de prioridad: solo activa una bandera (el conversor y su PowerPoint propio se cierran dentro del hilo de la importación).</summary>
internal sealed class PresentationCancelImportHandler(PresentationImportService importer) : IIpcHandler
{
    public string Kind => IpcKind.Command;
    public string Type => IpcTypes.PresentationCancelImport;
    public Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        importer.Cancel();
        return Task.FromResult<object?>(null);
    }
}

internal sealed class PresentationRenameHandler(IPresentationRepository presentations, IOutbox outbox) : IIpcHandler
{
    public string Kind => IpcKind.Command;
    public string Type => IpcTypes.PresentationRename;
    public async Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var p = request.GetPayload<PresentationRenamePayload>();
        var updated = await PresentationIpc.RunAsync(() => presentations.RenameAsync(p.Id, p.ExpectedRevision, p.Title, cancellationToken)).ConfigureAwait(false);
        outbox.Publish(IpcEnvelope.Create(IpcKind.Event, IpcTypes.PresentationChanged, new PresentationChangedPayload(request.Id, "renamed", updated.Id, 0)), Targets.Control);
        return null;
    }
}

/// <summary>
/// Borra la presentación (los elementos de listas que la usan quedan «faltantes», con su cuenta en el evento) y recolecta lo que nada usa. La recolección respeta lo que la salida está mostrando o precargando.
/// </summary>
internal sealed class PresentationDeleteHandler(IPresentationRepository presentations, PresentationSessionStore sessions, PresentationFileCollector collector, IOutbox outbox) : IIpcHandler
{
    public string Kind => IpcKind.Command;
    public string Type => IpcTypes.PresentationDelete;
    public async Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var p = request.GetPayload<PresentationDeletePayload>();
        var result = await PresentationIpc.RunAsync(() => presentations.DeleteAsync(p.Id, p.ExpectedRevision, cancellationToken)).ConfigureAwait(false);
        sessions.Invalidate(p.Id);
        if (result.Existed) await collector.CollectAsync(cancellationToken).ConfigureAwait(false);   // nunca lanza: todo fallo queda en el registro
        outbox.Publish(IpcEnvelope.Create(IpcKind.Event, IpcTypes.PresentationChanged, new PresentationChangedPayload(request.Id, "deleted", p.Id, result.ListItemsLeftMissing)), Targets.Control);
        return null;
    }
}

/// <summary>
/// Carril LENTO: resuelve la presentación en la BD, valida los archivos de TODAS sus diapositivas UNA vez (toca disco), guarda la sesión en memoria y proyecta la diapositiva pedida. Pasa por la guarda de orden de
/// contenido: un <c>show</c> numerado antes de una Esc que ya se aplicó se IGNORA (Enter y enseguida Esc deja la pantalla limpia).
/// </summary>
internal sealed class PresentationShowHandler(IPresentationRepository presentations, MediaStorage storage, IMediaFileSystem fileSystem, PresentationSessionStore sessions, IOutputController output) : IIpcHandler
{
    public string Kind => IpcKind.Command;
    public string Type => IpcTypes.PresentationShow;
    public async Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var p = request.GetPayload<PresentationShowPayload>();
        var (origin, transitionMs) = PresentationIpc.ValidateTarget(p.PresentationId, p.Index, p.Origin, p.TransitionMs);

        var detail = await PresentationIpc.RunAsync(() => presentations.GetAsync(p.PresentationId, cancellationToken)).ConfigureAwait(false)
            ?? throw new IpcException(PresentationErrorCodes.NotFound, "La presentación ya no existe.");
        if (p.Index >= detail.Slides.Count) throw PresentationIpc.Invalid("La presentación no tiene esa diapositiva.");

        var paths = detail.Slides.Select(s => s.MediaId is not null && !s.Missing && s.Sha256 is not null && s.Ext is not null ? storage.FilePathFor(s.Sha256, s.Ext) : null).ToList();
        IReadOnlyList<string?> urls;
        try { urls = await Task.Run(() => Validate(paths), CancellationToken.None).WaitAsync(PresentationIpc.ValidateTimeout, cancellationToken).ConfigureAwait(false); }
        catch (TimeoutException) { throw new IpcException("output.mediaRejected", "No se pudo comprobar los archivos de la presentación a tiempo."); }

        var session = new PresentationSessionStore.Session(p.PresentationId, urls);
        sessions.Set(session);                                           // la sesión se abre aunque la diapositiva pedida falte: las demás sí se pueden navegar
        var image = PresentationIpc.ImageFor(session, p.Index);          // la diapositiva pedida falta → presentation.slideMissing
        output.ShowImage(image, origin, transitionMs, request.Order);    // false = ignorada por la guarda de orden (una Esc posterior ya se aplicó): no es un error
        return null;
    }

    private IReadOnlyList<string?> Validate(List<string?> paths) =>
        [.. paths.Select(path => path is null ? null : MediaPathValidator.Validate(path, fileSystem, MediaKind.Image) is { IsValid: true, Media: { } m } ? m.Url : null)];
}

/// <summary>Carril EN VIVO, SOLO memoria: nunca toca el disco ni la BD. Sin sesión de esa presentación responde <c>presentation.notLoaded</c> y el panel manda <c>show</c> una sola vez.</summary>
internal sealed class PresentationGotoHandler(PresentationSessionStore sessions, IOutputController output) : IIpcHandler
{
    public string Kind => IpcKind.Command;
    public string Type => IpcTypes.PresentationGoto;
    public Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var p = request.GetPayload<PresentationGotoPayload>();
        var (origin, transitionMs) = PresentationIpc.ValidateTarget(p.PresentationId, p.Index, p.Origin, p.TransitionMs);
        var session = sessions.TryGet(p.PresentationId) ?? throw new IpcException(PresentationErrorCodes.NotLoaded, "La presentación no está abierta en la salida: ábrela de nuevo.");
        output.ShowImage(PresentationIpc.ImageFor(session, p.Index), origin, transitionMs, request.Order);
        return Task.FromResult<object?>(null);
    }
}

/// <summary>Lo manda la SALIDA. Ignorado si ya no es el slide actual; si lo es, el panel recibe <c>output.contentFailed</c> con el texto en español (la posición, nunca nombres).</summary>
internal sealed class OutputReportContentFailureHandler(IOutputController output) : IIpcHandler
{
    public string Kind => IpcKind.Command;
    public string Type => IpcTypes.OutputReportContentFailure;
    public Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        var p = request.GetPayload<OutputReportContentFailurePayload>();
        if (!Enum.IsDefined(p.Reason) || string.IsNullOrEmpty(p.SlideId) || p.SlideId.Length > 64) throw new IpcException("output.invalidContent", "Informe de fallo de contenido no válido.");
        output.ReportContentFailure(p.SlideId, p.Reason);
        return Task.FromResult<object?>(null);
    }
}

/// <summary>
/// Abre el diálogo de archivos y vuelve AL INSTANTE (no retiene el carril lento mientras el operador elige): el resultado llega como <c>presentation.filePicked</c>. Solo un diálogo a la vez (otra pulsación
/// mientras está abierto se ignora). Un fallo del diálogo también llega como «sin archivo»: nunca rompe nada.
/// </summary>
internal sealed class PresentationPickFileHandler(IFilePicker picker, IOutbox outbox, ILogger<PresentationPickFileHandler> logger) : IIpcHandler
{
    private int _open;
    public string Kind => IpcKind.Command;
    public string Type => IpcTypes.PresentationPickFile;
    public Task<object?> HandleAsync(IpcEnvelope request, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _open, 1, 0) != 0) return Task.FromResult<object?>(null);
        var commandId = request.Id;
        _ = Task.Run(async () =>
        {
            string? path = null;
            try { path = await picker.PickPresentationAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) { logger.LogWarning("No se pudo abrir el diálogo de archivos ({Type})", ex.GetType().Name); }
            finally { Interlocked.Exchange(ref _open, 0); }
            try { outbox.Publish(IpcEnvelope.Create(IpcKind.Event, IpcTypes.PresentationFilePicked, new PresentationFilePickedPayload(commandId, path)), Targets.Control); }
            catch (Exception) { /* nada que hacer */ }
        });
        return Task.FromResult<object?>(null);
    }
}
