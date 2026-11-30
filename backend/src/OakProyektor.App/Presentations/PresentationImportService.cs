using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using OakProyektor.App.Media;
using OakProyektor.Core.Media;
using OakProyektor.Core.Output;
using OakProyektor.Core.Presentations;
using OakProyektor.Data;
using OakProyektor.Data.Media;
using OakProyektor.Data.Presentations;

namespace OakProyektor.App.Presentations;

/// <param name="Path">La ruta COMPLETA del archivo (se pega en el panel; viaja una vez y no se registra).</param>
/// <param name="ReplaceId">Actualizar esta presentación (conserva su Id y los elementos de las listas); con <paramref name="ExpectedRevision"/>.</param>
/// <param name="AsNew">Importar como presentación nueva aunque haya una parecida.</param>
public sealed record PresentationImportRequest(string Path, string? Title = null, int? LongSidePx = null, long? ReplaceId = null, int? ExpectedRevision = null, bool AsNew = false);

/// <summary>«Volver a convertir»: desde el ORIGINAL conservado, con otra resolución si se pide; no hace falta el archivo.</summary>
public sealed record PresentationRerenderRequest(long Id, int ExpectedRevision, int? LongSidePx = null);

/// <param name="ExistingId">Con <c>needsDecision</c> o «ya importada»: la presentación existente.</param>
/// <param name="DecisionKind"><c>similar</c> = otra versión del mismo archivo (mismo nombre o título, otro contenido).</param>
public sealed record PresentationImportOutcome(
    bool Ok, string? ErrorCode, string? Message, long? PresentationId = null, int SlideCount = 0, int HiddenSkipped = 0, int FailedPages = 0,
    long? ExistingId = null, string? DecisionKind = null, bool AlreadyImported = false);

/// <summary>A dónde van el avance y el resultado (la etapa 3 los convierte en eventos del protocolo v20). Nunca llevan nombres ni rutas.</summary>
public interface IPresentationImportSink
{
    void Progress(string importId, string phase, long done, long total);
    void Finished(string importId, PresentationImportOutcome outcome);
}

/// <summary>
/// Importa presentaciones (docs/DISENO_PRESENTACIONES.md §1.3): UNA a la vez (la misma puerta que la biblioteca de medios y su mantenimiento), en un hilo de fondo, NUNCA en el carril en vivo. Orden: validar la fuente y la ruta
/// de conversión (PowerPoint no instalado / abierto, conversor ausente: se dice ANTES de copiar nada) → espacio → copia LOCAL con SHA-256 (el USB se lee una vez; se vigila que avance) → firma del archivo (un .pptx cifrado
/// se rechaza sin llamar a PowerPoint) → decidir (¿ya importada? ¿otra versión?) → convertir con el conversor supervisado → mover imágenes y original a <c>files\</c> y alta en UNA transacción → miniaturas → limpieza.
/// Nada queda a medias: si algo falla se borran los archivos movidos que ninguna fila use. Los registros llevan solo ids, conteos, códigos y la versión de PowerPoint (números).
/// </summary>
public sealed class PresentationImportService(
    IPresentationRepository presentations, IMediaRepository media, MediaStorage storage, IMediaFileSystem fileSystem, IFreeSpaceProvider space, IMediaSourceOpener opener,
    IRenderWorker worker, IPowerPointDetector detector, IPresentationImportSink sink, PresentationFileCollector? collector, ILogger<PresentationImportService> logger,
    Func<PresentationImportLimits>? limits = null) : IDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Func<PresentationImportLimits> _limits = limits ?? (() => PresentationImportLimits.Default);
    private readonly object _gate = new();
    private CancellationTokenSource? _current;
    private int _running;
    private PresentationImportOutcome? _outcome;   // el resultado de la importación en curso: se PUBLICA al final, cuando ya se limpió todo (quien lo recibe ve la carpeta temporal borrada)

    /// <summary>Sin leer ni un byte durante este tiempo la copia se aborta (USB retirado, red caída): el mismo de la biblioteca de medios.</summary>
    public TimeSpan StallTimeout { get; init; } = MediaLimits.StallTimeout;
    public int SpaceCheckEveryBlocks { get; init; } = 64;
    public bool IsRunning => Volatile.Read(ref _running) != 0;

    // ───────────── entrada ─────────────

    public void Start(string importId, PresentationImportRequest request) => Launch(importId, ct => ImportAsync(importId, request, ct));
    public void StartRerender(string importId, PresentationRerenderRequest request) => Launch(importId, ct => RerenderAsync(importId, request, ct));

    /// <summary>Cancela la importación en curso (si la hay). Se mata el conversor y su PowerPoint propio y no se cambia nada.</summary>
    public void Cancel() { lock (_gate) _current?.Cancel(); }

    private void Launch(string importId, Func<CancellationToken, Task> work)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            throw new MediaException(MediaErrorCodes.ImportBusy, "Ya hay una importación en curso; espera a que termine o cancélala.");
        if (!storage.Gate.Wait(0))
        {
            Interlocked.Exchange(ref _running, 0);
            throw new MediaException(MediaErrorCodes.ImportBusy, "La biblioteca está ocupada (mantenimiento en curso); inténtalo de nuevo en unos segundos.");
        }
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        lock (_gate) _current = cts;
        _ = Task.Run(async () =>
        {
            try { await work(cts.Token).ConfigureAwait(false); }
            catch (Exception ex) { logger.LogError(ex, "Falló el hilo de la importación de presentación {ImportId}", importId); }
            finally
            {
                lock (_gate) _current = null;
                cts.Dispose();
                storage.Gate.Release();
                Interlocked.Exchange(ref _running, 0);
            }
        });
    }

    // ───────────── importar un archivo ─────────────

    private async Task ImportAsync(string importId, PresentationImportRequest request, CancellationToken ct)
    {
        var workDir = Path.Combine(storage.TmpDir, PowerPointOrphanSweeper.WorkDirPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            var limit = _limits();
            var v = PresentationSourceValidator.Validate(request.Path, fileSystem, limit.MaxSourceBytes);
            if (!v.IsValid)
            {
                if (v.Code == ConversionErrorCodes.SourceInvalid && !PresentationSourceValidator.IsSupportedExtension(request.Path) && ImportSourceValidator.CanonicalizePath(request.Path).Canonical is not null)
                    Fail(importId, ConversionErrorCodes.SourceInvalid, "Formato no admitido (solo .pdf, .ppt y .pptx). " + PresentationMessages.PdfHint);
                else Fail(importId, v.Code!, PresentationMessages.For(v.Code!));
                return;
            }
            var source = v.Source!;
            if (Preflight(source.Route) is { } refused) { Fail(importId, refused, PresentationMessages.For(refused, source.Route)); return; }

            storage.EnsureDirectories();
            var volume = space.Of(storage.Root);
            var reserve = MediaStorage.ReserveFor(volume);
            var needed = source.Length + Math.Min(600L << 20, 10 * source.Length) + reserve;
            if (volume.Free >= 0 && volume.Free < needed) { FailDiskFull(importId, needed - volume.Free); return; }

            Directory.CreateDirectory(workDir);
            var local = Path.Combine(workDir, "origen" + source.Ext);
            var copy = await CopyToLocalAsync(importId, source, local, volume, reserve, ct).ConfigureAwait(false);
            if (copy.ErrorCode is { } copyError) { Fail(importId, copyError, copyError == MediaErrorCodes.SourceStalled ? MediaRules.MessageFor(copyError) : MessageFor(copyError, source.Route)); return; }

            if (CheckSignature(source, local) is { } bad) { Fail(importId, bad, PresentationMessages.For(bad, source.Route)); return; }

            // ¿Ya está? ¿Otra versión del mismo archivo?
            var title = string.IsNullOrWhiteSpace(request.Title) ? MediaRules.NameFromFile(source.FileName) : MediaRules.NormalizeName(request.Title, PresentationLimits.MaxTitleChars);
            long? replaceId = request.ReplaceId; int? expected = request.ExpectedRevision;
            if (await presentations.FindBySourceShaAsync(copy.Sha256!, ct).ConfigureAwait(false) is { } same)
            {
                if (same.MissingSlides == 0 && replaceId is null)
                {
                    Finish(importId, new PresentationImportOutcome(false, ConversionErrorCodes.AlreadyImported, PresentationMessages.For(ConversionErrorCodes.AlreadyImported), ExistingId: same.Id, AlreadyImported: true));
                    return;
                }
                replaceId ??= same.Id; expected ??= same.Revision;       // le faltan diapositivas: se vuelven a convertir (reparar) conservando el Id
            }
            else if (replaceId is null && !request.AsNew)
            {
                var similar = await presentations.FindSimilarAsync(source.FileName, title, ct).ConfigureAwait(false);
                if (similar.Count > 0)
                {
                    Finish(importId, new PresentationImportOutcome(false, ConversionErrorCodes.NeedsDecision, null, ExistingId: similar[0].Id, DecisionKind: "similar"));
                    return;
                }
            }
            await ConvertAndStoreAsync(importId, source.Route, source.SourceType, source.Ext, source.FileName, source.Length, copy.Sha256!, local, workDir, title, request.LongSidePx ?? limit.LongSidePx, replaceId, expected, limit, ct).ConfigureAwait(false);
        }
        catch (Exception ex) { FinishWithException(importId, ex); }
        finally { TryDeleteDirectory(workDir); Deliver(importId); }
    }

    // ───────────── volver a convertir ─────────────

    private async Task RerenderAsync(string importId, PresentationRerenderRequest request, CancellationToken ct)
    {
        var workDir = Path.Combine(storage.TmpDir, PowerPointOrphanSweeper.WorkDirPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            var limit = _limits();
            var detail = await presentations.GetAsync(request.Id, ct).ConfigureAwait(false);
            if (detail is null) { Fail(importId, PresentationErrorCodes.NotFound, "La presentación no existe (puede que se haya borrado)."); return; }
            if (detail.Summary.Revision != request.ExpectedRevision) { Fail(importId, PresentationErrorCodes.Conflict, "La presentación cambió desde que la abriste. Vuelve a cargarla y repite la acción; no se cambió nada."); return; }
            var s = detail.Summary;
            var original = s.SourceMediaId is { } id ? await media.GetAsync(id, ct).ConfigureAwait(false) : null;
            var originalPath = original is null ? null : storage.FilePathFor(original);
            if (s.SourceType == PresentationSourceType.Custom || original is null || originalPath is null || !File.Exists(originalPath))
            {
                Fail(importId, ConversionErrorCodes.OriginalMissing, PresentationMessages.For(ConversionErrorCodes.OriginalMissing));
                return;
            }
            var route = s.SourceType == PresentationSourceType.Pdf ? RenderRoute.Pdf : RenderRoute.PowerPoint;
            if (Preflight(route) is { } refused) { Fail(importId, refused, PresentationMessages.For(refused, route)); return; }

            storage.EnsureDirectories();
            var volume = space.Of(storage.Root);
            var needed = original.Bytes + Math.Min(600L << 20, 10 * original.Bytes) + MediaStorage.ReserveFor(volume);
            if (volume.Free >= 0 && volume.Free < needed) { FailDiskFull(importId, needed - volume.Free); return; }

            Directory.CreateDirectory(workDir);
            var ext = "." + original.Ext.TrimStart('.');
            var local = Path.Combine(workDir, "origen" + ext);
            File.Copy(originalPath, local);                                                                  // una copia temporal: files\ no se mantiene abierto durante minutos
            await ConvertAndStoreAsync(importId, route, s.SourceType, ext, s.OriginalFileName ?? original.OriginalFileName, original.Bytes, original.Sha256, local, workDir, s.Title,
                request.LongSidePx ?? s.LongSidePx, s.Id, request.ExpectedRevision, limit, ct).ConfigureAwait(false);
        }
        catch (Exception ex) { FinishWithException(importId, ex); }
        finally { TryDeleteDirectory(workDir); Deliver(importId); }
    }

    // ───────────── convertir, guardar y dar de alta ─────────────

    private async Task ConvertAndStoreAsync(
        string importId, RenderRoute route, PresentationSourceType type, string ext, string originalFileName, long originalBytes, string originalSha, string localCopy, string workDir,
        string title, int longSide, long? replaceId, int? expectedRevision, PresentationImportLimits limit, CancellationToken ct)
    {
        Progress(importId, "convirtiendo", 0, 0);
        var outDir = Path.Combine(workDir, "out");
        Directory.CreateDirectory(outDir);
        var result = await worker.RunAsync(new RenderJob(route, localCopy, outDir, workDir, longSide, limit.MaxSlides, limit.PngToJpegBytes),
            e => { if (e is { Event: "progress", Done: { } done, Total: { } total }) Progress(importId, "convirtiendo", done, total); }, ct).ConfigureAwait(false);

        if (result.PowerPointVersion is not null)
            logger.LogInformation("Importación {ImportId}: PowerPoint {Version} (build {Build})", importId, result.PowerPointVersion, result.PowerPointBuild);   // la versión de Office, solo números
        if (!result.Ok)
        {
            var code = result.ErrorCode ?? ConversionErrorCodes.WorkerCrashed;
            logger.LogWarning("Importación {ImportId}: la conversión falló ({Code}, {Hresult})", importId, code, result.Hresult ?? "-");
            Fail(importId, code, code == MediaErrorCodes.Cancelled ? "Importación cancelada. No se cambió nada." : PresentationMessages.For(code, route));
            return;
        }
        if (result.Slides.Count == 0) { Fail(importId, ConversionErrorCodes.EmptyPresentation, PresentationMessages.For(ConversionErrorCodes.EmptyPresentation)); return; }

        // Resumen de lo convertido: hash y tamaño de cada imagen.
        Progress(importId, "guardando", 0, result.Slides.Count);
        var images = new List<(RenderedSlide Slide, string Sha, string Ext, long Bytes)>();
        foreach (var s in result.Slides)
        {
            ct.ThrowIfCancellationRequested();
            var info = new FileInfo(s.ImagePath);
            if (!info.Exists || info.Length == 0) { Fail(importId, ConversionErrorCodes.WorkerCrashed, PresentationMessages.For(ConversionErrorCodes.WorkerCrashed, route)); return; }
            images.Add((s, await Sha256OfAsync(s.ImagePath, ct).ConfigureAwait(false), info.Extension.ToLowerInvariant(), info.Length));
        }

        // Mover a files\ (antes del alta, como la biblioteca de medios): solo lo que no existe ya por contenido.
        var moved = new List<(string Path, string Sha)>();
        PresentationSaveResult saved;
        try
        {
            var volume = space.Of(storage.Root); var reserve = MediaStorage.ReserveFor(volume);
            foreach (var group in images.GroupBy(i => i.Sha))
            {
                var first = group.First();
                var dest = storage.FilePathFor(first.Sha, first.Ext);
                if (File.Exists(dest)) continue;
                if (space.Of(storage.Root) is { Free: >= 0 } now && now.Free < first.Bytes + reserve) throw new IOException("disk full", unchecked((int)0x80070070));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(first.Slide.ImagePath, dest);
                moved.Add((dest, first.Sha));
            }
            var originalDest = storage.FilePathFor(originalSha, ext);
            if (!File.Exists(originalDest))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(originalDest)!);
                File.Move(localCopy, originalDest);                                                          // la copia local convertida pasa a ser el original conservado
                moved.Add((originalDest, originalSha));
            }
            var import = new PresentationImport(title, type, new NewOriginal(originalSha, ext, originalBytes, originalFileName),
                [.. images.Select(i => new NewSlideImage(i.Sha, i.Ext, i.Bytes, i.Slide.Width, i.Slide.Height, HasThumbnail: false))], result.HiddenSkipped, longSide);
            saved = replaceId is { } id
                ? await presentations.ReplaceAsync(id, expectedRevision ?? 0, import, ct).ConfigureAwait(false)
                : await presentations.CreateAsync(import, ct).ConfigureAwait(false);
        }
        catch
        {
            await RollbackAsync(moved).ConfigureAwait(false);                                                // no queda ningún archivo huérfano
            throw;
        }

        // Miniaturas (las genera el conversor; su nombre depende del id de la fila, que solo existe tras el alta).
        var withThumb = new List<long>();
        foreach (var row in saved.CreatedRows.Where(r => !r.IsOriginal))
        {
            try
            {
                var thumb = images.FirstOrDefault(i => i.Sha == row.Sha256).Slide.ThumbPath;
                if (thumb is null || !File.Exists(thumb)) continue;
                File.Move(thumb, storage.ThumbPathFor(row.MediaId), overwrite: true);
                withThumb.Add(row.MediaId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("No se pudo guardar una miniatura ({Type})", ex.GetType().Name); }   // una celda sin miniatura no es un error
        }
        if (withThumb.Count > 0)
        {
            try { await presentations.SetThumbnailsAsync(withThumb, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is PresentationException or DatabaseUnavailableException) { logger.LogWarning("No se pudieron marcar las miniaturas ({Type})", ex.GetType().Name); }
        }
        if (replaceId is not null && collector is not null) await collector.CollectLockedAsync(CancellationToken.None).ConfigureAwait(false);   // lo que la versión anterior ya no usa

        logger.LogInformation("Importación {ImportId} terminada: presentación {PresentationId}, {Slides} diapositivas, {Hidden} ocultas omitidas, {Failed} páginas sustituidas", importId, saved.Presentation.Id, images.Count, result.HiddenSkipped, result.FailedPages);
        Finish(importId, new PresentationImportOutcome(true, null, null, saved.Presentation.Id, images.Count, result.HiddenSkipped, result.FailedPages));
    }

    private async Task RollbackAsync(List<(string Path, string Sha)> moved)
    {
        foreach (var (path, sha) in moved)
        {
            try { if (await media.FindByShaAsync(sha, CancellationToken.None).ConfigureAwait(false) is null) File.Delete(path); }   // si alguna fila lo usa, se queda
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MediaException or DatabaseUnavailableException) { /* el siguiente arranque lo manda a la cuarentena */ }
        }
    }

    // ───────────── copia local con SHA-256 ─────────────

    private sealed record CopyOutcome(string? Sha256, string? ErrorCode);

    private async Task<CopyOutcome> CopyToLocalAsync(string importId, PresentationSource source, string dest, VolumeSpace volume, long reserve, CancellationToken ct)
    {
        var clock = new ProgressClock();
        var copy = Task.Factory.StartNew(() => CopyBlocking(importId, source, dest, volume, reserve, clock, ct), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var poll = TimeSpan.FromMilliseconds(Math.Clamp(StallTimeout.TotalMilliseconds / 4, 20, 500));
        while (!copy.IsCompleted)
        {
            try { await Task.WhenAny(copy, Task.Delay(poll, ct)).ConfigureAwait(false); } catch (OperationCanceledException) { /* se atiende abajo */ }
            if (copy.IsCompleted) break;
            if (clock.Silence >= StallTimeout)
            {
                logger.LogWarning("Importación {ImportId}: sin avance durante {Seconds} s; se abandona la copia", importId, (int)StallTimeout.TotalSeconds);
                _ = copy.ContinueWith(_ => TryDelete(dest), TaskScheduler.Default);                          // cuando el hilo colgado vuelva (si vuelve), se borra la copia parcial
                return new CopyOutcome(null, MediaErrorCodes.SourceStalled);
            }
            if (ct.IsCancellationRequested && clock.Silence >= TimeSpan.FromMilliseconds(poll.TotalMilliseconds * 2)) { _ = copy.ContinueWith(_ => TryDelete(dest), TaskScheduler.Default); throw new OperationCanceledException(ct); }
        }
        ct.ThrowIfCancellationRequested();
        return await copy.ConfigureAwait(false);
    }

    private CopyOutcome CopyBlocking(string importId, PresentationSource source, string dest, VolumeSpace volume, long reserve, ProgressClock clock, CancellationToken ct)
    {
        try
        {
            using var input = opener.OpenRead(source.Path);
            using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, MediaLimits.CopyBlockBytes, FileOptions.None);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[MediaLimits.CopyBlockBytes];
            long done = 0; var blocks = 0; var last = Stopwatch.GetTimestamp();
            clock.Touch();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var read = input.Read(buffer, 0, buffer.Length);
                clock.Touch();
                if (read <= 0) break;
                done += read;
                if (done > _limits().MaxSourceBytes) return new CopyOutcome(null, ConversionErrorCodes.TooLarge);   // el archivo creció mientras se copiaba
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
                if (++blocks % Math.Max(1, SpaceCheckEveryBlocks) == 0 && volume.Free >= 0 && space.Of(storage.Root) is { Free: >= 0 } now && now.Free < Math.Max(0, source.Length - done) + reserve)
                    return new CopyOutcome(null, MediaErrorCodes.DiskFull);
                if (Stopwatch.GetElapsedTime(last) >= TimeSpan.FromMilliseconds(250)) { Progress(importId, "copiando", done, source.Length); last = Stopwatch.GetTimestamp(); }
            }
            output.Flush(flushToDisk: true);
            if (done == 0) return new CopyOutcome(null, ConversionErrorCodes.SourceInvalid);
            Progress(importId, "copiando", done, source.Length);
            return new CopyOutcome(Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), null);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 0x27 or 0x70) { return new CopyOutcome(null, MediaErrorCodes.DiskFull); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Importación {ImportId}: no se pudo leer o escribir ({Type})", importId, ex.GetType().Name);
            return new CopyOutcome(null, ConversionErrorCodes.SourceInvalid);
        }
    }

    private sealed class ProgressClock
    {
        private long _ticks = Stopwatch.GetTimestamp();
        public void Touch() => Interlocked.Exchange(ref _ticks, Stopwatch.GetTimestamp());
        public TimeSpan Silence => Stopwatch.GetElapsedTime(Interlocked.Read(ref _ticks));
    }

    // ───────────── piezas ─────────────

    /// <summary>Lo que se sabe ANTES de copiar nada: PowerPoint no instalado o abierto, o el conversor ausente. Devuelve el código del rechazo o nulo.</summary>
    private string? Preflight(RenderRoute route)
    {
        if (route == RenderRoute.PowerPoint && !detector.Detect().Installed) return ConversionErrorCodes.PowerPointMissing;
        return worker.Preflight(route);
    }

    private string? CheckSignature(PresentationSource source, string local)
    {
        try
        {
            using var fs = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[1024];
            var n = fs.Read(head, 0, head.Length);
            return PresentationSourceValidator.CheckSignature(source.SourceType, head.AsSpan(0, n));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ConversionErrorCodes.SourceInvalid; }
    }

    private static async Task<string> Sha256OfAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
    }

    private static string MessageFor(string code, RenderRoute route) => code switch
    {
        ConversionErrorCodes.TooLarge or ConversionErrorCodes.SourceInvalid => PresentationMessages.For(code, route),
        _ => MediaRules.MessageFor(code),
    };

    private void FailDiskFull(string importId, long missing)
    {
        logger.LogWarning("Importación {ImportId}: no hay espacio (faltan {Missing} bytes)", importId, missing);
        Fail(importId, MediaErrorCodes.DiskFull, $"{MediaRules.MessageFor(MediaErrorCodes.DiskFull)} Faltan {FormatBytes(missing)}.");
    }

    private void FinishWithException(string importId, Exception ex)
    {
        switch (ex)
        {
            case OperationCanceledException: Fail(importId, MediaErrorCodes.Cancelled, "Importación cancelada. No se cambió nada."); break;
            case PresentationException p: Fail(importId, p.Code, p.Message); break;
            case MediaException m: Fail(importId, m.Code, m.Message); break;
            case DatabaseUnavailableException d: Fail(importId, "database.unavailable", d.Message); break;
            case IOException io when (io.HResult & 0xFFFF) is 0x27 or 0x70: Fail(importId, MediaErrorCodes.DiskFull, MediaRules.MessageFor(MediaErrorCodes.DiskFull)); break;
            default:
                logger.LogError(ex, "La importación de presentación {ImportId} falló", importId);
                Fail(importId, ConversionErrorCodes.ImportFailed, "La importación falló; revisa el registro de la aplicación. No se cambió nada.");
                break;
        }
    }

    private void Fail(string importId, string code, string message) => Finish(importId, new PresentationImportOutcome(false, code, message));

    private void Finish(string importId, PresentationImportOutcome outcome) => _outcome = outcome;

    private void Deliver(string importId)
    {
        var outcome = _outcome ?? new PresentationImportOutcome(false, ConversionErrorCodes.ImportFailed, "La importación falló; revisa el registro de la aplicación. No se cambió nada.");
        _outcome = null;
        try { sink.Finished(importId, outcome); } catch (Exception ex) { logger.LogWarning(ex, "No se pudo publicar el resultado de la importación"); }
    }

    private void Progress(string importId, string phase, long done, long total)
    {
        try { sink.Progress(importId, phase, done, total); } catch (Exception ex) { logger.LogWarning(ex, "No se pudo publicar el avance de la importación"); }
    }

    private static void TryDelete(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* el barrido del arranque lo recoge */ }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* el barrido del arranque lo recoge */ }
    }

    private static string FormatBytes(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GiB" : $"{Math.Max(1, bytes / (1L << 20))} MiB";

    public void Dispose() => _shutdown.Cancel();
}
