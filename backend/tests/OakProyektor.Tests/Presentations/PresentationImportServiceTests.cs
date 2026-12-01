using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.App.Media;
using OakProyektor.App.Presentations;
using OakProyektor.Core.Media;
using OakProyektor.Core.Output;
using OakProyektor.Core.Presentations;
using OakProyektor.Data;
using OakProyektor.Data.Media;
using OakProyektor.Data.Presentations;
using OakProyektor.Tests.Data;
using OakProyektor.Tests.Ipc;
using OakProyektor.Tests.Media;

namespace OakProyektor.Tests.Presentations;

internal sealed class FakeDetector(bool installed = true, string? version = "16.0.19127.20936") : IPowerPointDetector
{
    public bool Installed { get; set; } = installed;
    public PowerPointInfo Detect() => Installed ? new PowerPointInfo(true, version) : PowerPointInfo.NotInstalled;
}

internal sealed class RecordingSink : IPresentationImportSink
{
    private readonly TaskCompletionSource<PresentationImportOutcome> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<(string Phase, long Done, long Total)> Progress { get; } = [];
    void IPresentationImportSink.Progress(string importId, string phase, long done, long total) { lock (Progress) Progress.Add((phase, done, total)); }
    void IPresentationImportSink.Finished(string importId, PresentationImportOutcome outcome) => _done.TrySetResult(outcome);
    public Task<PresentationImportOutcome> Finished => _done.Task;
    public string[] Phases { get { lock (Progress) return [.. Progress.Select(p => p.Phase).Distinct()]; } }
}

/// <summary>El conversor SIMULADO: escribe «imágenes» (bytes inventados) en la carpeta de salida y devuelve lo que el supervisor devolvería; las pruebas cambian su comportamiento.</summary>
internal sealed class FakeRenderWorker : IRenderWorker
{
    private int _runs;
    public bool IsAvailable { get; set; } = true;
    public string? PreflightCode { get; set; }
    public int Runs => Volatile.Read(ref _runs);
    public List<RenderJob> Jobs { get; } = [];
    public Func<RenderJob, CancellationToken, Task<RenderResult>> Behavior { get; set; } = (job, _) => Task.FromResult(Slides(job, ["a", "b", "a"]));
    public string? Preflight(RenderRoute route) => PreflightCode ?? (IsAvailable ? null : ConversionErrorCodes.WorkerUnavailable);

    public async Task<RenderResult> RunAsync(RenderJob job, Action<WorkerEvent>? onEvent, CancellationToken ct)
    {
        Interlocked.Increment(ref _runs);
        lock (Jobs) Jobs.Add(job);
        var result = await Behavior(job, ct);
        if (result.Ok) for (var i = 0; i < result.Slides.Count; i++) onEvent?.Invoke(new WorkerEvent("progress", Phase: "converting", Done: i + 1, Total: result.Slides.Count));
        return result;
    }

    /// <summary>Una diapositiva por semilla (las semillas repetidas dan imágenes IDÉNTICAS), cada una con su miniatura.</summary>
    public static RenderResult Slides(RenderJob job, string[] seeds, int hidden = 0, int failed = 0, string? version = "16.0", string? build = "19127")
    {
        Directory.CreateDirectory(job.OutDir);
        var slides = seeds.Select((s, i) =>
        {
            var image = Path.Combine(job.OutDir, $"{i + 1:D3}.png"); var thumb = Path.Combine(job.OutDir, $"{i + 1:D3}.thumb.jpg");
            File.WriteAllBytes(image, Encoding.UTF8.GetBytes("imagen sintética:" + s)); File.WriteAllBytes(thumb, Encoding.UTF8.GetBytes("miniatura:" + s));
            return new RenderedSlide(i, image, thumb, 1920, 1080, new FileInfo(image).Length);
        }).ToList();
        return new RenderResult(true, null, null, slides, hidden, failed, version, build);
    }
}

/// <summary>Un repositorio que delega en el real pero falla al dar de alta: para probar que no se deja ningún archivo huérfano.</summary>
internal sealed class FailingCreateRepository(IPresentationRepository inner) : IPresentationRepository
{
    public Task<PresentationListResult> ListAsync(string? text, int limit, CancellationToken ct) => inner.ListAsync(text, limit, ct);
    public Task<PresentationDetail?> GetAsync(long id, CancellationToken ct) => inner.GetAsync(id, ct);
    public Task<PresentationSummary?> FindBySourceShaAsync(string sha256, CancellationToken ct) => inner.FindBySourceShaAsync(sha256, ct);
    public Task<IReadOnlyList<PresentationSummary>> FindSimilarAsync(string originalFileName, string title, CancellationToken ct) => inner.FindSimilarAsync(originalFileName, title, ct);
    public Task<PresentationSaveResult> CreateAsync(PresentationImport import, CancellationToken ct) => throw new PresentationException(PresentationErrorCodes.Busy, "La base de datos está ocupada.");
    public Task<PresentationSaveResult> ReplaceAsync(long id, int expectedRevision, PresentationImport import, CancellationToken ct) => throw new PresentationException(PresentationErrorCodes.Busy, "La base de datos está ocupada.");
    public Task<PresentationSummary> RenameAsync(long id, int expectedRevision, string title, CancellationToken ct) => inner.RenameAsync(id, expectedRevision, title, ct);
    public Task<PresentationDeleteResult> DeleteAsync(long id, int expectedRevision, CancellationToken ct) => inner.DeleteAsync(id, expectedRevision, ct);
    public Task<int> CountListItemsAsync(long id, CancellationToken ct) => inner.CountListItemsAsync(id, ct);
    public Task<IReadOnlyList<OakProyektor.Core.Playlists.PlaylistRef>> ListsUsingAsync(long id, CancellationToken ct) => inner.ListsUsingAsync(id, ct);
    public Task SetThumbnailsAsync(IReadOnlyCollection<long> mediaIds, CancellationToken ct) => inner.SetThumbnailsAsync(mediaIds, ct);
    public Task<IReadOnlyList<CollectedMediaRow>> CollectUnreferencedAsync(IReadOnlySet<string> protectedSha256, CancellationToken ct) => inner.CollectUnreferencedAsync(protectedSha256, ct);
}

/// <summary>
/// El servicio de importación con el conversor SIMULADO, una BD real temporal y una biblioteca temporal (nunca la base ni la carpeta de datos reales ni un PowerPoint). Lo que importa: nada queda a medias, el
/// operador recibe el mensaje justo antes de copiar nada, y las protecciones (firma, PowerPoint abierto, cancelación, espacio, USB retirado, reimportación) funcionan.
/// </summary>
public sealed class PresentationImportServiceTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oak-pres-import-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeSpace _space = new();
    private readonly ScriptedOpener _opener = new();
    private readonly FakeRenderWorker _worker = new();
    private readonly FakeDetector _detector = new();
    private readonly RecordingSink _sink = new();
    private readonly ListLogger<PresentationImportService> _log = new();
    private PresentationRepository _repo = null!;
    private MediaRepository _media = null!;
    private MediaStorage _storage = null!;
    private PresentationFileCollector _collector = null!;
    private PresentationImportLimits _limits = PresentationImportLimits.Default;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        Directory.CreateDirectory(Path.Combine(_dir, "src"));
        _storage = new MediaStorage(Path.Combine(_dir, "media"));
        _repo = new PresentationRepository(_db.Connections, new AlwaysReady(), null, new PresentationRepositoryOptions { WriteTimeoutSeconds = 1 });
        _media = new MediaRepository(_db.Connections, new AlwaysReady(), null, new MediaRepositoryOptions { WriteTimeoutSeconds = 1 });
        _collector = new PresentationFileCollector(_repo, _storage, NullLogger<PresentationFileCollector>.Instance);
    }

    public Task DisposeAsync()
    {
        _db.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private PresentationImportService NewService(IPresentationRepository? repo = null, TimeSpan? stall = null, RecordingSink? sink = null) =>
        new(repo ?? _repo, _media, _storage, new PhysicalMediaFileSystem(), _space, _opener, _worker, _detector, sink ?? _sink, _collector, _log, () => _limits) { StallTimeout = stall ?? TimeSpan.FromSeconds(15) };

    private static readonly byte[] ZipHead = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] OleHead = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    private string Source(string name, byte[] head, string? tag = null, int padding = 4096)
    {
        var bytes = head.Concat(Encoding.UTF8.GetBytes(tag ?? name)).Concat(new byte[padding]).ToArray();
        var path = Path.Combine(_dir, "src", name); File.WriteAllBytes(path, bytes); return path;
    }
    private string Pdf(string name = "culto.pdf", string? tag = null) => Source(name, "%PDF-1.7\n"u8.ToArray(), tag);
    private string Pptx(string name = "culto.pptx", string? tag = null) => Source(name, ZipHead, tag);

    private async Task<PresentationImportOutcome> ImportAsync(PresentationImportService service, string path, string? title = null, int? longSide = null, long? replaceId = null, int? revision = null, bool asNew = false)
    {
        service.Start("imp-1", new PresentationImportRequest(path, title, longSide, replaceId, revision, asNew));
        return await _sink.Finished.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private string[] FilesOnDisk() => Directory.Exists(_storage.FilesDir) ? Directory.GetFiles(_storage.FilesDir, "*", SearchOption.AllDirectories) : [];
    private string[] TmpEntries() => Directory.Exists(_storage.TmpDir) ? Directory.GetFileSystemEntries(_storage.TmpDir) : [];
    private async Task<(long Presentations, long Media)> CountsAsync() { var all = await _media.AllAsync(default); return ((await _repo.ListAsync(null, 100, default)).TotalPresentations, all.Count); }

    // ───────────── el camino feliz ─────────────

    [Fact]
    public async Task A_pdf_is_copied_locally_converted_stored_by_content_and_registered_with_its_original_thumbnails_and_progress()
    {
        var source = Pdf("culto.pdf");
        using var service = NewService();

        var outcome = await ImportAsync(service, source, longSide: 1600);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal((3, 0, 0), (outcome.SlideCount, outcome.HiddenSkipped, outcome.FailedPages));
        var detail = (await _repo.GetAsync(outcome.PresentationId!.Value, default))!;
        Assert.Equal(("culto", PresentationSourceType.Pdf, 3, 1600, 0), (detail.Summary.Title, detail.Summary.SourceType, detail.Summary.SlideCount, detail.Summary.LongSidePx, detail.Summary.MissingSlides));
        Assert.Equal(detail.Slides[0].MediaId, detail.Slides[2].MediaId);                         // las dos diapositivas idénticas comparten fila y archivo
        // Archivos: 2 imágenes distintas + el original, con el SHA-256 como nombre.
        Assert.Equal(3, FilesOnDisk().Length);
        Assert.All(detail.Slides.Where(s => s.Index < 2), s => Assert.True(File.Exists(_storage.FilePathFor(s.Sha256!, s.Ext!))));
        Assert.True(File.Exists(_storage.FilePathFor(detail.Summary.SourceSha256!, ".pdf")));
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(_storage.FilePathFor(detail.Summary.SourceSha256!, ".pdf")));   // el original conservado es el archivo del operador, byte a byte
        // Miniaturas: movidas a thumbs\<id>.jpg y marcadas.
        Assert.All(detail.Slides.Where(s => s.Index < 2), s => { Assert.True(s.HasThumbnail); Assert.True(File.Exists(_storage.ThumbPathFor(s.MediaId!.Value))); });
        // El conversor trabajó sobre la COPIA LOCAL (nunca sobre el origen), con los límites pedidos.
        var job = Assert.Single(_worker.Jobs);
        Assert.Equal((RenderRoute.Pdf, 1600, 100, 3L << 20), (job.Route, job.LongSidePx, job.MaxSlides, job.JpegOverBytes));
        Assert.NotEqual(source, job.InputPath);
        Assert.StartsWith(_storage.TmpDir, job.InputPath);
        // Avance en orden y limpieza total.
        Assert.Equal(["copiando", "convirtiendo", "guardando"], _sink.Phases.Where(p => p is "copiando" or "convirtiendo" or "guardando"));
        Assert.DoesNotContain(TmpEntries(), e => Path.GetFileName(e).StartsWith("pres-", StringComparison.Ordinal));
        Assert.Equal((1L, 3L), await CountsAsync() is var c ? (c.Presentations, c.Media) : (0, 0));
    }

    [Fact]
    public async Task A_pptx_goes_through_the_powerpoint_route_and_the_detected_powerpoint_version_is_logged_for_each_import()
    {
        using var service = NewService();
        var outcome = await ImportAsync(service, Pptx("avisos.pptx"));
        Assert.True(outcome.Ok, outcome.Message);
        var detail = (await _repo.GetAsync(outcome.PresentationId!.Value, default))!;
        Assert.Equal(PresentationSourceType.Pptx, detail.Summary.SourceType);
        Assert.Equal(RenderRoute.PowerPoint, Assert.Single(_worker.Jobs).Route);
        Assert.True(File.Exists(_storage.FilePathFor(detail.Summary.SourceSha256!, ".pptx")));
        var text = string.Join("\n", _log.Entries.Select(e => e.Message));
        Assert.Contains("PowerPoint 16.0 (build 19127)", text);                                   // la versión de Office, en el registro de la importación
        Assert.DoesNotContain("avisos", text); Assert.DoesNotContain(_dir, text);                  // y ningún nombre ni ruta
    }

    [Fact]
    public async Task Hidden_slides_and_substituted_pages_are_reported_and_kept_in_the_presentation()
    {
        _worker.Behavior = (job, _) => Task.FromResult(FakeRenderWorker.Slides(job, ["x", "y"], hidden: 2, failed: 1));
        using var service = NewService();
        var outcome = await ImportAsync(service, Pptx());
        Assert.Equal((2, 2, 1), (outcome.SlideCount, outcome.HiddenSkipped, outcome.FailedPages));
        Assert.Equal(2, (await _repo.GetAsync(outcome.PresentationId!.Value, default))!.Summary.SkippedHidden);
    }

    // ───────────── se dice ANTES de copiar nada ─────────────

    [Fact]
    public async Task Without_powerpoint_a_pptx_is_refused_at_once_with_the_pdf_way_out_and_a_pdf_still_imports()
    {
        _detector.Installed = false;
        using var service = NewService();
        var outcome = await ImportAsync(service, Pptx());
        Assert.False(outcome.Ok);
        Assert.Equal(ConversionErrorCodes.PowerPointMissing, outcome.ErrorCode);
        Assert.Equal("Este equipo no tiene PowerPoint. Exporta la presentación a PDF desde PowerPoint (Archivo → Exportar → PDF) e impórtala.", outcome.Message);
        Assert.Equal(0, _worker.Runs);
        Assert.Empty(TmpEntries()); Assert.Empty(FilesOnDisk());                                    // no se copió nada

        var again = new RecordingSink();
        using var second = NewService(sink: again);
        second.Start("imp-2", new PresentationImportRequest(Pdf("respaldo.pdf")));
        Assert.True((await again.Finished.WaitAsync(TimeSpan.FromSeconds(20))).Ok);                 // el PDF no necesita PowerPoint
    }

    [Fact]
    public async Task With_powerpoint_open_the_message_says_exactly_what_to_do_nothing_is_copied_and_it_is_never_closed_by_the_app()
    {
        _worker.PreflightCode = ConversionErrorCodes.PowerPointBusy;
        using var service = NewService();
        var outcome = await ImportAsync(service, Pptx());
        Assert.Equal((false, ConversionErrorCodes.PowerPointBusy), (outcome.Ok, outcome.ErrorCode));
        Assert.Equal("PowerPoint está abierto. Cierra PowerPoint (guarda tus cambios) y vuelve a importar.", outcome.Message);
        Assert.Equal(0, _worker.Runs);
        Assert.Empty(TmpEntries()); Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task A_missing_or_damaged_worker_gives_a_clear_message_for_both_routes_and_nothing_else_is_affected()
    {
        _worker.IsAvailable = false;
        using var service = NewService();
        var pdf = await ImportAsync(service, Pdf());
        Assert.Equal(ConversionErrorCodes.WorkerUnavailable, pdf.ErrorCode);
        Assert.Contains("El resto de la aplicación funciona con normalidad", pdf.Message);
        Assert.Empty(TmpEntries());
        Assert.Equal((0L, 0L), await CountsAsync() is var c ? (c.Presentations, c.Media) : (-1, -1));
    }

    [Theory]
    [InlineData("pptm", ConversionErrorCodes.SourceInvalid)]
    [InlineData("odp", ConversionErrorCodes.SourceInvalid)]
    [InlineData("key", ConversionErrorCodes.SourceInvalid)]
    public async Task Other_formats_are_refused_and_the_message_asks_for_the_pdf(string ext, string code)
    {
        var path = Source("culto." + ext, ZipHead);
        using var service = NewService();
        var outcome = await ImportAsync(service, path);
        Assert.Equal(code, outcome.ErrorCode);
        Assert.EndsWith(PresentationMessages.PdfHint, outcome.Message);
        Assert.Equal(0, _worker.Runs);
    }

    [Fact]
    public async Task Missing_empty_and_oversized_sources_are_refused_with_their_reason()
    {
        using var service = NewService();
        Assert.Equal(ConversionErrorCodes.SourceInvalid, (await ImportAsync(service, Path.Combine(_dir, "src", "no-existe.pdf"))).ErrorCode);
        var sink2 = new RecordingSink(); using var s2 = NewService(sink: sink2);
        _limits = PresentationImportLimits.Default with { MaxSourceBytes = 2048 };
        s2.Start("imp-2", new PresentationImportRequest(Pdf("grande.pdf")));
        var big = await sink2.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ConversionErrorCodes.TooLarge, big.ErrorCode);
        Assert.Contains("MiB", big.Message);
        Assert.Equal(0, _worker.Runs);
    }

    // ───────────── la firma del archivo, sin abrir nada ─────────────

    [Theory]
    [InlineData("clave.pptx", "ole", ConversionErrorCodes.PasswordProtected)]       // un .pptx cifrado es un documento compuesto
    [InlineData("falso.pdf", "html", ConversionErrorCodes.NotPdf)]
    [InlineData("roto.pptx", "texto", ConversionErrorCodes.Corrupt)]
    [InlineData("renombrado.ppt", "zip", ConversionErrorCodes.Corrupt)]
    public async Task The_signature_of_the_local_copy_rejects_encrypted_fake_or_broken_files_without_calling_the_converter(string name, string kind, string code)
    {
        var head = kind switch { "ole" => OleHead, "zip" => ZipHead, "html" => "<html>"u8.ToArray(), _ => "no es un zip"u8.ToArray() };
        using var service = NewService();
        var outcome = await ImportAsync(service, Source(name, head));
        Assert.Equal(code, outcome.ErrorCode);
        Assert.Equal(0, _worker.Runs);                                                          // jamás se llamó a PowerPoint (S3: abriría un diálogo visible)
        Assert.DoesNotContain(TmpEntries(), e => Path.GetFileName(e).StartsWith("pres-", StringComparison.Ordinal));   // y la copia local se borró
        Assert.Empty(FilesOnDisk());
        if (code == ConversionErrorCodes.PasswordProtected) Assert.Contains("contraseña", outcome.Message);
    }

    // ───────────── errores de la conversión ─────────────

    [Theory]
    [InlineData(ConversionErrorCodes.PowerPointNeedsAttention, true)]
    [InlineData(ConversionErrorCodes.PowerPointFailed, true)]
    [InlineData(ConversionErrorCodes.ConvertStalled, true)]
    [InlineData(ConversionErrorCodes.ConvertTimeout, true)]
    [InlineData(ConversionErrorCodes.WorkerCrashed, true)]
    [InlineData(ConversionErrorCodes.TooManyPages, false)]
    [InlineData(ConversionErrorCodes.EmptyPresentation, false)]
    public async Task A_failed_conversion_reports_its_code_with_the_right_message_and_leaves_nothing_behind(string code, bool pdfHint)
    {
        _worker.Behavior = (job, _) => { Directory.CreateDirectory(job.OutDir); File.WriteAllText(Path.Combine(job.OutDir, "001.png"), "parcial"); return Task.FromResult(RenderResult.Fail(code, "0x80004005")); };
        using var service = NewService();
        var outcome = await ImportAsync(service, Pptx());
        Assert.Equal((false, code), (outcome.Ok, outcome.ErrorCode));
        Assert.Equal(pdfHint, outcome.Message!.EndsWith(PresentationMessages.PdfHint, StringComparison.Ordinal));
        Assert.Empty(FilesOnDisk());
        Assert.DoesNotContain(TmpEntries(), e => Path.GetFileName(e).StartsWith("pres-", StringComparison.Ordinal));      // incluidas las imágenes parciales del conversor
        Assert.Equal((0L, 0L), await CountsAsync() is var c ? (c.Presentations, c.Media) : (-1, -1));
    }

    [Fact]
    public async Task A_pdf_with_a_password_says_how_to_remove_it_not_the_powerpoint_way_out()
    {
        _worker.Behavior = (_, _) => Task.FromResult(RenderResult.Fail(ConversionErrorCodes.PasswordProtected, "0x8007052B"));
        using var service = NewService();
        var outcome = await ImportAsync(service, Pdf());
        Assert.Equal(ConversionErrorCodes.PasswordProtected, outcome.ErrorCode);
        Assert.Contains("Quita la protección", outcome.Message);
    }

    // ───────────── cancelar, USB retirado, disco lleno ─────────────

    [Fact]
    public async Task Cancelling_during_the_conversion_stops_it_and_leaves_no_trace()
    {
        var started = new TaskCompletionSource();
        _worker.Behavior = async (_, ct) => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return null!; };
        using var service = NewService();
        service.Start("imp-1", new PresentationImportRequest(Pptx()));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        service.Cancel();

        var outcome = await _sink.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((false, MediaErrorCodes.Cancelled), (outcome.Ok, outcome.ErrorCode));
        Assert.Equal("Importación cancelada. No se cambió nada.", outcome.Message);
        await WaitUntilAsync(() => !service.IsRunning);
        Assert.Empty(FilesOnDisk());
        Assert.DoesNotContain(TmpEntries(), e => Path.GetFileName(e).StartsWith("pres-", StringComparison.Ordinal));
        Assert.Equal((0L, 0L), await CountsAsync() is var c ? (c.Presentations, c.Media) : (-1, -1));
    }

    [Fact]
    public async Task A_usb_pulled_out_during_the_copy_is_abandoned_after_the_stall_limit_and_nothing_is_kept()
    {
        var source = Pdf("usb.pdf");
        var hanging = new HangingStream(1000);
        _opener.Overrides[source] = () => hanging;
        using var service = NewService(stall: TimeSpan.FromMilliseconds(300));

        var outcome = await ImportAsync(service, source);

        hanging.Release();
        Assert.Equal((false, MediaErrorCodes.SourceStalled), (outcome.Ok, outcome.ErrorCode));
        Assert.Equal(0, _worker.Runs);
        Assert.Empty(FilesOnDisk());
        await WaitUntilAsync(() => !service.IsRunning);
    }

    [Fact]
    public async Task Not_enough_disk_space_is_reported_with_how_much_is_missing_before_copying_anything()
    {
        _space.Free = 10 << 20; _space.Total = 1000L << 30;
        using var service = NewService();
        var outcome = await ImportAsync(service, Pdf());
        Assert.Equal(MediaErrorCodes.DiskFull, outcome.ErrorCode);
        Assert.Contains("Faltan", outcome.Message);
        Assert.Equal(0, _worker.Runs);
        Assert.Empty(TmpEntries()); Assert.Empty(FilesOnDisk());
    }

    [Fact]
    public async Task A_disk_that_fills_up_while_storing_the_images_aborts_cleanly_and_deletes_what_was_moved()
    {
        var calls = 0;
        _space.Next = () => Interlocked.Increment(ref calls) <= 2 ? 500L << 30 : 1000;           // espacio de sobra al empezar; después, otro programa llena el disco
        using var service = NewService();
        var outcome = await ImportAsync(service, Pptx());
        Assert.Equal((false, MediaErrorCodes.DiskFull), (outcome.Ok, outcome.ErrorCode));
        Assert.Empty(FilesOnDisk());
        Assert.DoesNotContain(TmpEntries(), e => Path.GetFileName(e).StartsWith("pres-", StringComparison.Ordinal));
        Assert.Equal((0L, 0L), await CountsAsync() is var c ? (c.Presentations, c.Media) : (-1, -1));
    }

    [Fact]
    public async Task If_the_registration_fails_every_file_that_was_moved_is_deleted_so_no_orphan_is_left()
    {
        using var service = NewService(repo: new FailingCreateRepository(_repo));
        var outcome = await ImportAsync(service, Pptx());
        Assert.False(outcome.Ok);
        Assert.Equal(PresentationErrorCodes.Busy, outcome.ErrorCode);
        Assert.Empty(FilesOnDisk());
        Assert.Empty(Directory.Exists(_storage.ThumbsDir) ? Directory.GetFiles(_storage.ThumbsDir) : []);
        Assert.Equal((0L, 0L), await CountsAsync() is var c ? (c.Presentations, c.Media) : (-1, -1));
    }

    // ───────────── reimportar ─────────────

    [Fact]
    public async Task The_same_original_is_not_converted_again_but_when_slides_are_missing_it_is_repaired_keeping_the_id()
    {
        var source = Pptx("culto.pptx", "v1");
        var first = new RecordingSink(); using (var s1 = NewService(sink: first)) { s1.Start("a", new PresentationImportRequest(source)); await first.Finished.WaitAsync(TimeSpan.FromSeconds(20)); }
        var id = (await _repo.ListAsync(null, 10, default)).Items.Single().Id;

        var sink2 = new RecordingSink(); using (var s2 = NewService(sink: sink2)) { s2.Start("b", new PresentationImportRequest(source)); var again = await sink2.Finished.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal((false, ConversionErrorCodes.AlreadyImported, id, true), (again.Ok, again.ErrorCode, again.ExistingId, again.AlreadyImported)); }
        Assert.Equal(1, _worker.Runs);                                                           // no se volvió a convertir

        // A una diapositiva se le perdió el archivo (verificar biblioteca la marcó faltante): importar el mismo archivo la REPARA y conserva el Id.
        var slide = (await _repo.GetAsync(id, default))!.Slides[0].MediaId!.Value;
        await _media.SetStatusAsync([slide], MediaStatus.Missing, MediaErrorCodes.MissingFile, default);
        var sink3 = new RecordingSink(); using var s3 = NewService(sink: sink3);
        s3.Start("c", new PresentationImportRequest(source));
        var repaired = await sink3.Finished.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(repaired.Ok, repaired.Message);
        Assert.Equal(id, repaired.PresentationId);
        Assert.Equal(2, _worker.Runs);
        Assert.Equal(2, (await _repo.GetAsync(id, default))!.Summary.Revision);
    }

    [Fact]
    public async Task Another_version_with_a_similar_name_asks_first_then_updates_keeping_the_id_or_imports_as_new()
    {
        var v1 = new RecordingSink(); using (var s1 = NewService(sink: v1)) { s1.Start("a", new PresentationImportRequest(Pptx("domingo.pptx", "version 1"))); await v1.Finished.WaitAsync(TimeSpan.FromSeconds(20)); }
        var id = (await _repo.ListAsync(null, 10, default)).Items.Single().Id;
        var v2 = Pptx("domingo.pptx", "version 2 con otro contenido");                           // mismo nombre, otro contenido

        var ask = new RecordingSink(); using (var s2 = NewService(sink: ask)) { s2.Start("b", new PresentationImportRequest(v2)); var decision = await ask.Finished.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal((false, ConversionErrorCodes.NeedsDecision, id, "similar"), (decision.Ok, decision.ErrorCode, decision.ExistingId, decision.DecisionKind)); }
        Assert.Equal(1, _worker.Runs);                                                           // nada se convirtió hasta decidir
        Assert.Equal(1, (await _repo.ListAsync(null, 10, default)).TotalPresentations);

        // «Importar como una nueva».
        var asNew = new RecordingSink(); using (var s3 = NewService(sink: asNew)) { s3.Start("c", new PresentationImportRequest(v2, AsNew: true)); Assert.True((await asNew.Finished.WaitAsync(TimeSpan.FromSeconds(20))).Ok); }
        Assert.Equal(2, (await _repo.ListAsync(null, 10, default)).TotalPresentations);

        // «Actualizar»: otro archivo con el mismo nombre actualiza la primera y conserva su Id; lo que la versión anterior ya no usa se recolecta.
        _worker.Behavior = (job, _) => Task.FromResult(FakeRenderWorker.Slides(job, ["nueva-1", "nueva-2"]));
        var detailBefore = (await _repo.GetAsync(id, default))!;
        var oldOriginal = _storage.FilePathFor(detailBefore.Summary.SourceSha256!, ".pptx");
        var upd = new RecordingSink(); using (var s4 = NewService(sink: upd)) { s4.Start("d", new PresentationImportRequest(Pptx("domingo.pptx", "version 3"), ReplaceId: id, ExpectedRevision: detailBefore.Summary.Revision)); var done = await upd.Finished.WaitAsync(TimeSpan.FromSeconds(20)); Assert.True(done.Ok, done.Message); Assert.Equal(id, done.PresentationId); }
        var after = (await _repo.GetAsync(id, default))!;
        Assert.Equal((2, detailBefore.Summary.Revision + 1, 2), (after.Slides.Count, after.Summary.Revision, after.Summary.SlideCount));
        Assert.False(File.Exists(oldOriginal), "el original de la versión anterior ya nadie lo usa: se recolectó");
        Assert.Equal(2, (await _repo.ListAsync(null, 10, default)).TotalPresentations);
    }

    [Fact]
    public async Task Updating_with_a_stale_revision_is_refused_without_changing_anything()
    {
        var a = new RecordingSink(); using (var s1 = NewService(sink: a)) { s1.Start("a", new PresentationImportRequest(Pptx("uno.pptx", "1"))); await a.Finished.WaitAsync(TimeSpan.FromSeconds(20)); }
        var id = (await _repo.ListAsync(null, 10, default)).Items.Single().Id;
        var before = await CountsAsync();
        var b = new RecordingSink(); using var s2 = NewService(sink: b);
        s2.Start("b", new PresentationImportRequest(Pptx("uno.pptx", "2"), ReplaceId: id, ExpectedRevision: 99));
        var outcome = await b.Finished.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(PresentationErrorCodes.Conflict, outcome.ErrorCode);
        Assert.Equal(before, await CountsAsync());
        Assert.Equal(3, FilesOnDisk().Length);                                                  // lo de antes intacto (los archivos nuevos de la versión rechazada se borraron)
    }

    // ───────────── volver a convertir desde el original ─────────────

    [Fact]
    public async Task Rerendering_uses_the_stored_original_with_another_resolution_without_asking_for_the_file_and_keeps_one_original()
    {
        var source = Pptx("culto.pptx", "original");
        var first = new RecordingSink(); using (var s1 = NewService(sink: first)) { s1.Start("a", new PresentationImportRequest(source)); await first.Finished.WaitAsync(TimeSpan.FromSeconds(20)); }
        var summary = (await _repo.ListAsync(null, 10, default)).Items.Single();
        File.Delete(source);                                                                     // el archivo del operador ya no está: da igual

        var sink = new RecordingSink(); using var service = NewService(sink: sink);
        byte[]? inputSeenByTheWorker = null;
        _worker.Behavior = (job, _) => { inputSeenByTheWorker = File.ReadAllBytes(job.InputPath); return Task.FromResult(FakeRenderWorker.Slides(job, ["g1", "g2", "g3", "g4"])); };
        service.StartRerender("r", new PresentationRerenderRequest(summary.Id, summary.Revision, 1280));
        var outcome = await sink.Finished.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(outcome.Ok, outcome.Message);
        var job = _worker.Jobs.Last();
        Assert.Equal((RenderRoute.PowerPoint, 1280), (job.Route, job.LongSidePx));
        Assert.Equal(File.ReadAllBytes(_storage.FilePathFor(summary.SourceSha256!, ".pptx")), inputSeenByTheWorker);                // trabajó sobre una copia del original conservado, byte a byte
        var after = (await _repo.GetAsync(summary.Id, default))!.Summary;
        Assert.Equal((summary.Revision + 1, 4, 1280, summary.SourceSha256), (after.Revision, after.SlideCount, after.LongSidePx, after.SourceSha256));
        Assert.Equal(1, (await _media.AllAsync(default)).Count(m => m.Kind == MediaItemKind.Document));              // sigue habiendo UN original
        Assert.True(File.Exists(_storage.FilePathFor(summary.SourceSha256!, ".pptx")));
    }

    [Fact]
    public async Task Rerendering_a_presentation_whose_original_is_gone_or_that_does_not_exist_or_changed_is_refused_clearly()
    {
        var first = new RecordingSink(); using (var s1 = NewService(sink: first)) { s1.Start("a", new PresentationImportRequest(Pdf("a.pdf"))); await first.Finished.WaitAsync(TimeSpan.FromSeconds(20)); }
        var summary = (await _repo.ListAsync(null, 10, default)).Items.Single();
        var runsBefore = _worker.Runs;
        async Task<PresentationImportOutcome> Rerender(long id, int revision) { var s = new RecordingSink(); using var svc = NewService(sink: s); svc.StartRerender("r", new PresentationRerenderRequest(id, revision)); return await s.Finished.WaitAsync(TimeSpan.FromSeconds(20)); }

        Assert.Equal(PresentationErrorCodes.NotFound, (await Rerender(424242, 1)).ErrorCode);
        Assert.Equal(PresentationErrorCodes.Conflict, (await Rerender(summary.Id, 99)).ErrorCode);
        File.Delete(_storage.FilePathFor(summary.SourceSha256!, ".pdf"));                        // el original se perdió del disco
        var missing = await Rerender(summary.Id, summary.Revision);
        Assert.Equal(ConversionErrorCodes.OriginalMissing, missing.ErrorCode);
        Assert.Contains("Impórtala de nuevo", missing.Message);
        Assert.Equal(runsBefore, _worker.Runs);                                                  // nunca llegó a convertir
    }

    // ───────────── una a la vez, privacidad ─────────────

    [Fact]
    public async Task Only_one_import_runs_at_a_time_and_it_also_waits_for_the_library_maintenance()
    {
        var release = new TaskCompletionSource();
        _worker.Behavior = async (job, _) => { await release.Task; return FakeRenderWorker.Slides(job, ["a"]); };
        using var service = NewService();
        service.Start("a", new PresentationImportRequest(Pptx("uno.pptx", "1")));
        await WaitUntilAsync(() => _worker.Runs == 1);

        var ex = Assert.Throws<MediaException>(() => service.Start("b", new PresentationImportRequest(Pptx("dos.pptx", "2"))));
        Assert.Equal(MediaErrorCodes.ImportBusy, ex.Code);
        release.SetResult();
        await _sink.Finished.WaitAsync(TimeSpan.FromSeconds(20));
        await WaitUntilAsync(() => !service.IsRunning);

        await _storage.Gate.WaitAsync();                                                         // el mantenimiento de la biblioteca tiene la puerta
        try { Assert.Equal(MediaErrorCodes.ImportBusy, Assert.Throws<MediaException>(() => service.Start("c", new PresentationImportRequest(Pdf()))).Code); }
        finally { _storage.Gate.Release(); }
        Assert.False(service.IsRunning);                                                         // y quedó libre
    }

    [Fact]
    public async Task Two_imports_started_at_once_one_from_powerpoint_and_one_from_pdf_never_run_at_the_same_time_because_of_the_library_gate()
    {
        // Dos servicios distintos (cada uno con su propio «ya hay una en curso»): lo ÚNICO que los separa es la puerta de la biblioteca compartida.
        var release = new TaskCompletionSource();
        var concurrent = 0; var maxConcurrent = 0;
        _worker.Behavior = async (job, _) =>
        {
            var now = Interlocked.Increment(ref concurrent); lock (this) maxConcurrent = Math.Max(maxConcurrent, now);
            try { await release.Task; return FakeRenderWorker.Slides(job, ["a"]); } finally { Interlocked.Decrement(ref concurrent); }
        };
        var sinkPdf = new RecordingSink();
        using var powerPoint = NewService();
        using var pdf = NewService(sink: sinkPdf);

        powerPoint.Start("ppt", new PresentationImportRequest(Pptx("uno.pptx", "1")));
        await WaitUntilAsync(() => _worker.Runs == 1);
        var ex = Assert.Throws<MediaException>(() => pdf.Start("pdf", new PresentationImportRequest(Pdf("dos.pdf", "2"))));
        Assert.Equal(MediaErrorCodes.ImportBusy, ex.Code);
        Assert.False(pdf.IsRunning);                                                             // quien fue rechazado no se queda «en curso»
        await Task.Delay(200);
        Assert.Equal(1, _worker.Runs);                                                           // el segundo conversor nunca arrancó

        release.SetResult();
        await _sink.Finished.WaitAsync(TimeSpan.FromSeconds(20));
        await WaitUntilAsync(() => !powerPoint.IsRunning);
        pdf.Start("pdf2", new PresentationImportRequest(Pdf("dos.pdf", "2")));                   // al terminar la primera, la segunda sí puede
        await sinkPdf.Finished.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(1, maxConcurrent);
    }

    [Fact]
    public async Task The_log_carries_only_ids_counts_codes_and_the_powerpoint_version_never_a_title_a_file_name_or_a_path()
    {
        using var service = NewService();
        await ImportAsync(service, Pptx("Título Sensible del Operador.pptx", "x"), title: "Título Sensible del Operador");
        var sink2 = new RecordingSink(); using var s2 = NewService(sink: sink2);
        _worker.Behavior = (_, _) => Task.FromResult(RenderResult.Fail(ConversionErrorCodes.PowerPointFailed, "0x80CB4001"));
        s2.Start("x", new PresentationImportRequest(Pptx("Otro Nombre Privado.pptx", "y")));
        await sink2.Finished.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.NotEmpty(_log.Entries);
        var text = string.Join("\n", _log.Entries.Select(e => e.Message + e.Exception));
        foreach (var secret in new[] { "Sensible", "Operador", "Privado", ".pptx", _dir, "src" }) Assert.DoesNotContain(secret, text);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int ms = 8000) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (!condition() && DateTime.UtcNow < end) await Task.Delay(20); }
}
