using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.App;
using OakProyektor.App.Handlers;
using OakProyektor.App.Media;
using OakProyektor.App.Presentations;
using OakProyektor.Core.Output;
using OakProyektor.Core.Presentations;
using OakProyektor.Ipc;
using OakProyektor.Ipc.Messages;
using OakProyektor.Tests.App;

namespace OakProyektor.Tests.Presentations;

internal sealed class RecordingOutbox : IOutbox
{
    public List<(IpcEnvelope Envelope, Targets Targets)> Sent { get; } = [];
    public void Publish(IpcEnvelope envelope, Targets targets) { lock (Sent) Sent.Add((envelope, targets)); }
    public IAsyncEnumerable<(Targets Target, string Json)> ReadAllAsync(CancellationToken ct) => throw new NotSupportedException();
    public void Complete() { }
    public IpcEnvelope[] Of(string type) { lock (Sent) return [.. Sent.Where(s => s.Envelope.Type == type).Select(s => s.Envelope)]; }
}

/// <summary>El disco de verdad, pero cuenta las comprobaciones y puede quedarse «colgado» hasta que el test lo suelte.</summary>
internal sealed class GatedDisk : IMediaFileSystem
{
    private readonly PhysicalMediaFileSystem _inner = new();
    private int _probes;
    public ManualResetEventSlim? Gate { get; set; }
    public int Probes => Volatile.Read(ref _probes);
    public DriveType DriveTypeOf(string root) => _inner.DriveTypeOf(root);
    public FileProbe Probe(string path) { Interlocked.Increment(ref _probes); Gate?.Wait(); return _inner.Probe(path); }
}

/// <summary>
/// Los mensajes de presentaciones del protocolo v20 con los handlers REALES (sin base de datos ni PowerPoint): lectura, sesión de diapositivas (show valida el disco UNA vez; goto solo memoria), la carrera con Esc
/// y la privacidad (ni títulos ni nombres ni rutas en errores y eventos).
/// </summary>
public sealed class PresentationIpcTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oak-pres-ipc-tests", Guid.NewGuid().ToString("N"));
    private readonly MediaStorage _storage;
    private readonly FakePresentationRepository _repo = new();
    private readonly FakeOutputController _output = new();
    private readonly PresentationSessionStore _sessions = new();
    private readonly RecordingOutbox _outbox = new();
    private readonly GatedDisk _disk = new();

    public PresentationIpcTests() { _storage = new MediaStorage(Path.Combine(_dir, "media")); _storage.EnsureDirectories(); }
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    /// <summary>Una presentación con sus archivos de verdad en <c>files\</c> (menos las diapositivas faltantes).</summary>
    private PresentationDetail Seed(long id, string title, int slides, int missing = 0, (int W, int H)? size = null)
    {
        var d = FakePresentationRepository.Make(id, title, slides, missing: missing, size: size);
        foreach (var s in d.Slides.Where(s => !s.Missing)) { var path = _storage.FilePathFor(s.Sha256!, s.Ext!); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "png sintético"); }
        _repo.Items[id] = d;
        return d;
    }

    private static IpcEnvelope Cmd(string type, object payload, long order = 0, string id = "c1") => IpcEnvelope.Create(IpcKind.Command, type, payload, id) with { Order = order };
    private static IpcEnvelope Query(string type, object payload) => IpcEnvelope.Create(IpcKind.Query, type, payload);
    private static T Reply<T>(object? result) where T : class => (T)result!;

    private PresentationShowHandler Show() => new(_repo, _storage, _disk, _sessions, _output);
    private PresentationGotoHandler Goto() => new(_sessions, _output);
    private static Task<object?> Run(IIpcHandler h, IpcEnvelope e) => h.HandleAsync(e, default);

    /// <summary>Algunos handlers lanzan SINCRÓNICAMENTE (no son async): se invoca dentro de la función para que el fallo lo recoja la aserción.</summary>
    private static async Task<IpcException> Fails(Func<Task<object?>> call) => await Assert.ThrowsAsync<IpcException>(async () => await call());

    // ───────────── lecturas ─────────────

    [Fact]
    public async Task The_list_carries_titles_and_thumbnails_as_local_urls_and_filters_by_title()
    {
        Seed(1, "Culto de domingo", 3); Seed(2, "Santa Cena", 2);
        var all = Reply<PresentationListPayload>(await Run(new PresentationListHandler(_repo, _storage), Query(IpcTypes.PresentationList, new PresentationListRequest(null, null))));
        Assert.Equal(["Culto de domingo", "Santa Cena"], all.Items.Select(i => i.Title));
        Assert.All(all.Items, i => { Assert.StartsWith("file:///", i.ThumbnailUrl); Assert.Contains("?r=", i.ThumbnailUrl); });
        var one = Reply<PresentationListPayload>(await Run(new PresentationListHandler(_repo, _storage), Query(IpcTypes.PresentationList, new PresentationListRequest("cena", 1))));
        Assert.Equal(["Santa Cena"], one.Items.Select(i => i.Title));
        Assert.False(one.Truncated);
    }

    [Fact]
    public async Task The_detail_lists_every_slide_marks_the_missing_ones_and_warns_when_the_aspect_is_mixed()
    {
        var d = Seed(1, "Mixta", 4, missing: 1);
        // una diapositiva 4:3 entre las 16:9
        _repo.Items[1] = d with { Slides = [.. d.Slides.Select(s => s.Index == 3 ? s with { Width = 1440, Height = 1080 } : s)] };
        var detail = Reply<PresentationDetailPayload>(await Run(new PresentationGetHandler(_repo, _storage), Query(IpcTypes.PresentationGet, new PresentationGetRequest(1))));

        Assert.Equal(4, detail.Slides.Count);
        Assert.Equal([true, false, false, false], detail.Slides.Select(s => s.Missing));
        Assert.Null(detail.Slides[0].ThumbnailUrl);                                                    // la que falta no tiene miniatura
        Assert.StartsWith("file:///", detail.Slides[1].ThumbnailUrl);
        Assert.True(detail.MixedAspect);
        Assert.False(Reply<PresentationDetailPayload>(await Run(new PresentationGetHandler(_repo, _storage), Query(IpcTypes.PresentationGet, new PresentationGetRequest(1)))) is null);
        Seed(2, "Uniforme", 3);
        Assert.False(Reply<PresentationDetailPayload>(await Run(new PresentationGetHandler(_repo, _storage), Query(IpcTypes.PresentationGet, new PresentationGetRequest(2)))).MixedAspect);
        Assert.Equal(PresentationErrorCodes.NotFound, (await Fails(() => Run(new PresentationGetHandler(_repo, _storage), Query(IpcTypes.PresentationGet, new PresentationGetRequest(99))))).Code);
    }

    [Fact]
    public async Task Capabilities_say_what_can_be_imported_without_launching_powerpoint()
    {
        var worker = new FakeRenderWorker(); var detector = new FakeDetector();
        var caps = Reply<PresentationCapabilitiesPayload>(await Run(new PresentationGetCapabilitiesHandler(worker, detector), Query(IpcTypes.PresentationGetCapabilities, new { })));
        Assert.True(caps.Pdf);
        Assert.Equal(("available", "16.0.19127.20936"), (caps.PowerPoint.State, caps.PowerPoint.Version));
        Assert.Equal((1920, 100, 100), (caps.LongSidePx, caps.MaxSourceMiB, caps.MaxSlides));

        var none = Reply<PresentationCapabilitiesPayload>(await Run(new PresentationGetCapabilitiesHandler(new FakeRenderWorker { IsAvailable = false }, new FakeDetector(installed: false)), Query(IpcTypes.PresentationGetCapabilities, new { })));
        Assert.False(none.Pdf);
        Assert.Equal(("notInstalled", null), (none.PowerPoint.State, none.PowerPoint.Version));
    }

    // ───────────── show / goto ─────────────

    [Fact]
    public async Task Show_validates_every_file_once_opens_the_session_and_projects_the_slide_with_its_neighbours_to_preload()
    {
        Seed(1, "Culto", 5);
        var origin = new SlideOrigin(3, 4, SlideOrigin.Presentation, 2);
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 2, origin, null), order: 7));

        Assert.Equal(5, _disk.Probes);                                                                  // los archivos de TODAS las diapositivas, una vez
        var shown = Assert.Single(_output.Images);
        Assert.Equal((origin, 7L), (shown.Origin, shown.Order));
        Assert.Equal((1L, 2), (shown.Image.PresentationId, shown.Image.Index));                          // el estado confirmado dice QUÉ diapositiva es
        Assert.EndsWith(".png", shown.Image.Url);
        Assert.StartsWith("file:///", shown.Image.Url);
        Assert.Equal(3, shown.Image.Preload.Count);                                                      // las dos siguientes y la anterior
        Assert.Equal(["showImage:2:200"], _output.Calls);                                                // fundido por defecto: 200 ms
        Assert.NotNull(_sessions.TryGet(1));
    }

    [Fact]
    public async Task Goto_only_touches_memory_never_the_disk_and_walks_the_slides_of_the_open_session()
    {
        Seed(1, "Culto", 4);
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 0, null, null)));
        var probesAfterShow = _disk.Probes;
        _disk.Gate = new ManualResetEventSlim();                                                         // el disco queda colgado: goto no debe esperarlo

        foreach (var i in new[] { 1, 2, 3, 2, 0 })
            await Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, i, null, 120)));

        Assert.Equal(probesAfterShow, _disk.Probes);
        Assert.Equal(6, _output.Images.Count);
        Assert.Equal(["showImage:-:200", "showImage:-:120", "showImage:-:120", "showImage:-:120", "showImage:-:120", "showImage:-:120"], _output.Calls);
        _disk.Gate.Set();
    }

    [Fact]
    public async Task Goto_without_an_open_session_says_notLoaded_so_the_panel_sends_show_once()
    {
        Seed(1, "Culto", 3); Seed(2, "Otra", 3);
        Assert.Equal(PresentationErrorCodes.NotLoaded, (await Fails(() => Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 1, null, null))))).Code);
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 0, null, null)));
        Assert.Equal(PresentationErrorCodes.NotLoaded, (await Fails(() => Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(2, 0, null, null))))).Code);   // la sesión es de OTRA presentación
        Assert.Single(_output.Images);                                                                    // los fallos no proyectaron nada
    }

    [Fact]
    public async Task A_missing_slide_is_reported_by_its_position_without_names_and_the_others_still_navigate()
    {
        Seed(1, "Título Privado del Operador", 4, missing: 2);                                            // faltan las dos primeras
        var ex = await Fails(() => Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 0, null, null))));
        Assert.Equal(PresentationErrorCodes.SlideMissing, ex.Code);
        Assert.Contains("diapositiva 1", ex.Message);
        Assert.DoesNotContain("Privado", ex.Message);
        Assert.Empty(_output.Images);

        await Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 2, null, null)));   // la sesión se abrió igual
        Assert.Single(_output.Images);
        Assert.Equal(PresentationErrorCodes.SlideMissing, (await Fails(() => Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 1, null, null))))).Code);
    }

    [Fact]
    public async Task A_file_that_disappeared_after_the_import_is_treated_as_a_missing_slide_when_the_session_opens()
    {
        var d = Seed(1, "Culto", 3);
        File.Delete(_storage.FilePathFor(d.Slides[1].Sha256!, d.Slides[1].Ext!));                         // el disco perdió el archivo y nadie lo ha verificado todavía
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 0, null, null)));
        Assert.Equal(PresentationErrorCodes.SlideMissing, (await Fails(() => Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 1, null, null))))).Code);
        Assert.Single(_output.Images[0].Image.Preload);                                                   // y no se precarga una imagen que no existe (solo la de índice 2)
    }

    [Theory]
    [InlineData(1, -1, null, "invalidRequest")]
    [InlineData(1, 9, null, "invalidRequest")]                                                            // fuera de rango
    [InlineData(0, 0, null, "invalidRequest")]
    [InlineData(1, 1, "song", "invalidRequest")]                                                          // origen de otro tipo
    [InlineData(1, 1, "presentation", "invalidRequest")]                                                  // origen con otra posición
    public async Task Bad_requests_are_rejected_before_anything_is_projected(long id, int index, string? originType, string codeFragment)
    {
        Seed(1, "Culto", 3);
        var origin = originType is null ? null : new SlideOrigin(1, 1, originType, originType == "presentation" ? 2 : index);
        var ex = await Fails(() => Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(id, index, origin, null))));
        Assert.Contains(codeFragment, ex.Code);
        Assert.Empty(_output.Images);
        Assert.Equal(PresentationErrorCodes.NotFound, (await Fails(() => Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(77, 0, null, null))))).Code);
    }

    // Bug de la prueba de escritorio (2026-12-02): el panel mandaba en cada goto el origen de la diapositiva ANTERIOR. La validación del backend es correcta (protege de orígenes cruzados) y se queda como está:
    // estas pruebas la fijan (un origen con la posición vieja se rechaza SIN proyectar nada) y comprueban que el origen correcto, desde una lista o sin lista, se acepta en cada diapositiva.

    [Fact]
    public async Task Goto_with_the_origin_of_a_list_item_accepts_the_origin_of_the_requested_slide_and_the_state_keeps_it()
    {
        Seed(1, "Culto", 5);
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 0, new SlideOrigin(3, 4, SlideOrigin.Presentation, 0), null)));
        foreach (var i in new[] { 1, 2, 4, 3, 0 })
        {
            var origin = new SlideOrigin(3, 4, SlideOrigin.Presentation, i);
            await Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, i, origin, null)));
            Assert.Equal((origin, i), (_output.Images[^1].Origin, _output.Images[^1].Image.Index));
        }
        Assert.Equal(6, _output.Images.Count);
    }

    [Theory]
    [InlineData(1, 0)]       // la posición de la diapositiva ANTERIOR (el bug: el clicker reutilizaba el origen del ancla)
    [InlineData(1, 3)]       // cualquier otra posición
    public async Task Goto_with_an_origin_whose_position_is_not_the_requested_slide_is_rejected_and_projects_nothing(int index, int originPosition)
    {
        Seed(1, "Culto", 5);
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 0, new SlideOrigin(3, 4, SlideOrigin.Presentation, 0), null)));
        var before = _output.Images.Count;
        var ex = await Fails(() => Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, index, new SlideOrigin(3, 4, SlideOrigin.Presentation, originPosition), null))));
        Assert.Equal(PresentationErrorCodes.InvalidRequest, ex.Code);
        Assert.Equal("El origen de una diapositiva debe ser de tipo «presentation» y con su misma posición.", ex.Message);
        var cross = await Fails(() => Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 2, new SlideOrigin(3, 4, "song", 2), null))));   // origen cruzado de otro tipo
        Assert.Equal(PresentationErrorCodes.InvalidRequest, cross.Code);
        Assert.Equal(before, _output.Images.Count);
    }

    [Fact]
    public async Task Show_from_a_list_and_from_the_presentations_tab_both_allow_a_valid_goto_under_the_same_conditions()
    {
        foreach (var fromList in new[] { true, false })
        {
            _output.Images.Clear(); _sessions.Invalidate();
            Seed(1, "Culto", 4);
            SlideOrigin? At(int i) => fromList ? new SlideOrigin(3, 4, SlideOrigin.Presentation, i) : null;
            await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 1, At(1), null)));
            await Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 2, At(2), null)));
            await Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 0, At(0), null)));
            Assert.Equal([1, 2, 0], _output.Images.Select(i => i.Image.Index));
            Assert.All(_output.Images.Select((img, n) => (img, n)), p => Assert.Equal(fromList ? new SlideOrigin(3, 4, SlideOrigin.Presentation, p.img.Image.Index) : null, p.img.Origin));
        }
    }

    // ───────────── tamaño de las imágenes ─────────────

    private (PresentationImportHandler Import, PresentationRerenderHandler Rerender, FakeRenderWorker Worker) Importers()
    {
        var worker = new FakeRenderWorker();
        var service = new PresentationImportService(_repo, new OakProyektor.Tests.Media.NoMedia(), _storage, _disk, new DriveFreeSpaceProvider(), new FileSourceOpener(), worker, new FakeDetector(), new RecordingSink(), null, NullLogger<PresentationImportService>.Instance);
        return (new PresentationImportHandler(service), new PresentationRerenderHandler(service), worker);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(959)]
    [InlineData(3841)]
    [InlineData(int.MaxValue)]
    public async Task An_out_of_range_image_size_is_rejected_over_ipc_before_anything_is_launched(int longSide)
    {
        var (import, rerender, worker) = Importers();
        var a = await Fails(() => Run(import, Cmd(IpcTypes.PresentationImport, new PresentationImportPayload("C:\\x\\culto.pptx", null, longSide, null, null, false))));
        var b = await Fails(() => Run(rerender, Cmd(IpcTypes.PresentationRerender, new PresentationRerenderPayload(1, 1, longSide))));
        Assert.Equal((PresentationErrorCodes.InvalidRequest, PresentationErrorCodes.InvalidRequest), (a.Code, b.Code));
        Assert.DoesNotContain("culto", a.Message);
        await Task.Delay(100);
        Assert.Equal(0, worker.Runs);
    }

    [Theory]
    [InlineData(960)]
    [InlineData(1920)]
    [InlineData(3840)]
    public async Task The_limits_of_the_image_size_and_the_default_are_accepted(int longSide)
    {
        var (import, _, _) = Importers();
        // La validación pasa: el servicio arranca (la ruta no existe, así que la importación termina con su propio error en segundo plano, que no es asunto de este mensaje).
        await Run(import, Cmd(IpcTypes.PresentationImport, new PresentationImportPayload(Path.Combine(_dir, "no-existe.pdf"), null, longSide, null, null, false)));
        await Task.Delay(300);
    }

    // ───────────── la carrera con Esc (carriles reales) ─────────────

    private static string Json(string type, string id, object payload) =>
        JsonSerializer.Serialize(new { v = IpcCatalog.ProtocolVersion, id, kind = "command", type, payload }, IpcSerializer.Options);

    [Fact]
    public async Task Enter_then_Esc_leaves_the_screen_clean_even_though_the_slow_show_finishes_after_the_fast_clear()
    {
        Seed(1, "Culto", 3);
        _disk.Gate = new ManualResetEventSlim();                                                          // el disco tarda: presentation.show se queda en el carril lento
        var intake = new InboundQueue(NullLogger<InboundQueue>.Instance);
        var outbox = new Outbox(NullLogger<Outbox>.Instance);
        var processor = new InboundProcessor(intake, new IpcDispatcher([Show(), Goto(), new OutputClearContentHandler(_output)], NullLogger<IpcDispatcher>.Instance), outbox, new OrderClock(), NullLogger<InboundProcessor>.Instance);
        using var cts = new CancellationTokenSource();
        var tasks = processor.Start(cts.Token);
        try
        {
            intake.Enqueue(WindowKind.Control, Json(IpcTypes.PresentationShow, "enter", new PresentationShowPayload(1, 0, null, null)));
            await WaitUntilAsync(() => _disk.Probes > 0);                                                 // el show ya está dentro, esperando al disco
            intake.Enqueue(WindowKind.Control, Json(IpcTypes.OutputClearContent, "esc", new OutputClearContentPayload(100)));   // Esc: numerada DESPUÉS, por el carril rápido
            await WaitUntilAsync(() => { lock (_output.Calls) return _output.Calls.Contains("clearContent:100"); });

            _disk.Gate.Set();                                                                             // el disco responde: el show tardío termina…
            await WaitUntilAsync(() => { lock (_output.Calls) return _output.Calls.Contains("showImage:IGNORED"); });
            // …y la guarda lo IGNORA: la pantalla queda limpia.
            Assert.Null(_output.State.Content.Slide);
            Assert.Empty(_output.Images);
        }
        finally { _disk.Gate.Set(); cts.Cancel(); intake.Complete(); }
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Esc_then_Enter_shows_the_slide_the_last_intention_wins_in_both_orders()
    {
        Seed(1, "Culto", 3);
        var intake = new InboundQueue(NullLogger<InboundQueue>.Instance);
        var processor = new InboundProcessor(intake, new IpcDispatcher([Show(), Goto(), new OutputClearContentHandler(_output)], NullLogger<IpcDispatcher>.Instance), new Outbox(NullLogger<Outbox>.Instance), new OrderClock(), NullLogger<InboundProcessor>.Instance);
        using var cts = new CancellationTokenSource();
        var tasks = processor.Start(cts.Token);
        intake.Enqueue(WindowKind.Control, Json(IpcTypes.OutputClearContent, "esc", new OutputClearContentPayload(0)));
        intake.Enqueue(WindowKind.Control, Json(IpcTypes.PresentationShow, "enter", new PresentationShowPayload(1, 1, null, null)));
        await WaitUntilAsync(() => _output.Images.Count == 1);
        Assert.NotNull(_output.State.Content.Slide);
        cts.Cancel(); intake.Complete();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Show_goes_through_the_slow_lane_goto_through_the_live_one_and_cancel_through_priority()
    {
        static IpcLane Lane(string type) => IpcPriority.LaneOf(new IpcEnvelope(IpcCatalog.ProtocolVersion, "x", IpcKind.Command, type, default));
        Assert.Equal(IpcLane.Slow, Lane(IpcTypes.PresentationShow));
        Assert.Equal(IpcLane.Live, Lane(IpcTypes.PresentationGoto));
        Assert.Equal(IpcLane.Priority, Lane(IpcTypes.PresentationCancelImport));
        Assert.Equal(IpcLane.Live, Lane(IpcTypes.OutputReportContentFailure));
        foreach (var t in new[] { IpcTypes.PresentationImport, IpcTypes.PresentationRerender, IpcTypes.PresentationRename, IpcTypes.PresentationDelete }) Assert.Equal(IpcLane.Slow, Lane(t));
        foreach (var t in new[] { IpcTypes.PresentationList, IpcTypes.PresentationGet, IpcTypes.PresentationGetCapabilities })
            Assert.Equal(IpcLane.Live, IpcPriority.LaneOf(new IpcEnvelope(IpcCatalog.ProtocolVersion, "x", IpcKind.Query, t, default)));
    }

    // ───────────── cambios de la presentación ─────────────

    [Fact]
    public async Task Rename_and_delete_invalidate_the_session_publish_ids_and_counts_only_and_respect_the_revision()
    {
        Seed(1, "Culto", 3);
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 0, null, null)));

        await Run(new PresentationRenameHandler(_repo, _outbox), Cmd(IpcTypes.PresentationRename, new PresentationRenamePayload(1, 1, "Otro título"), id: "r1"));
        var renamed = _outbox.Of(IpcTypes.PresentationChanged).Single().GetPayload<PresentationChangedPayload>();
        Assert.Equal(("r1", "renamed", 1L, 0), (renamed.CommandId, renamed.Kind, renamed.PresentationId, renamed.Count));
        Assert.Equal(PresentationErrorCodes.Conflict, (await Fails(() => Run(new PresentationRenameHandler(_repo, _outbox), Cmd(IpcTypes.PresentationRename, new PresentationRenamePayload(1, 1, "x"))))).Code);   // revisión caducada

        _repo.ListItemsLeftMissing = 2;
        var collector = new PresentationFileCollector(_repo, _storage, NullLogger<PresentationFileCollector>.Instance);
        var delete = new PresentationDeleteHandler(_repo, _sessions, collector, _outbox);
        Assert.Equal(PresentationErrorCodes.Conflict, (await Fails(() => Run(delete, Cmd(IpcTypes.PresentationDelete, new PresentationDeletePayload(1, 1))))).Code);
        Assert.NotNull(_sessions.TryGet(1));                                                              // un borrado rechazado no toca nada
        await Run(delete, Cmd(IpcTypes.PresentationDelete, new PresentationDeletePayload(1, 2), id: "d1"));

        var deleted = _outbox.Of(IpcTypes.PresentationChanged).Last().GetPayload<PresentationChangedPayload>();
        Assert.Equal(("d1", "deleted", 1L, 2), (deleted.CommandId, deleted.Kind, deleted.PresentationId, deleted.Count));
        Assert.Null(_sessions.TryGet(1));
        Assert.Empty(_repo.Items);
        Assert.Equal(1, _repo.Collected);                                                                 // y se recolectó lo que nada usa
        Assert.Equal(PresentationErrorCodes.NotLoaded, (await Fails(() => Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 1, null, null))))).Code);
        Assert.DoesNotContain("Culto", string.Join("", _outbox.Sent.Select(s => s.Envelope.Payload.GetRawText())));   // los eventos no llevan títulos
    }

    [Fact]
    public async Task Deleting_a_presentation_that_is_on_screen_never_collects_the_image_the_output_is_showing_or_preloading()
    {
        var d = Seed(1, "Culto", 3);
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 0, null, null)));
        var shown = _output.Images[0].Image;
        var collector = new PresentationFileCollector(_repo, _storage, NullLogger<PresentationFileCollector>.Instance, () => PresentationProtection.ShasOf(_output.State));
        await Run(new PresentationDeleteHandler(_repo, _sessions, collector, _outbox), Cmd(IpcTypes.PresentationDelete, new PresentationDeletePayload(1, 1)));

        Assert.Contains(d.Slides[0].Sha256!, _repo.LastProtected, StringComparer.OrdinalIgnoreCase);       // la de la pantalla
        Assert.Contains(d.Slides[1].Sha256!, _repo.LastProtected, StringComparer.OrdinalIgnoreCase);       // y las precargadas
        Assert.Equal(1 + shown.Preload.Count, _repo.LastProtected.Count);
    }

    // ───────────── la sesión ─────────────

    [Fact]
    public void The_preload_is_the_next_two_and_the_previous_slide_without_the_missing_ones_and_never_the_current_one()
    {
        string?[] urls = ["a", "b", null, "d", "e"];
        var s = new PresentationSessionStore.Session(1, urls);
        Assert.Equal(["b"], s.PreloadFor(0));                     // la de índice 2 falta y no hay anterior
        Assert.Equal(["d", "e", "b"], s.PreloadFor(2));           // desde una que falta: siguientes y anterior
        Assert.Equal(["e"], new PresentationSessionStore.Session(1, ["x", "e"]).PreloadFor(0));
        Assert.Equal(["a"], s.PreloadFor(1).Where(u => u == "a"));
        Assert.Equal([], new PresentationSessionStore.Session(1, ["solo"]).PreloadFor(0));
        Assert.True(s.PreloadFor(3).Count <= SlideImage.MaxPreload);
        Assert.DoesNotContain("d", s.PreloadFor(3));              // nunca la actual
    }

    [Fact]
    public void Only_one_session_exists_and_it_can_be_invalidated_by_presentation_or_entirely()
    {
        var store = new PresentationSessionStore();
        store.Set(new(1, ["a"]));
        Assert.NotNull(store.TryGet(1)); Assert.Null(store.TryGet(2));
        store.Set(new(2, ["b"]));
        Assert.Null(store.TryGet(1)); Assert.NotNull(store.TryGet(2));
        store.Invalidate(1); Assert.NotNull(store.TryGet(2));
        store.Invalidate(2); Assert.Null(store.TryGet(2));
        store.Set(new(3, ["c"])); store.Invalidate(); Assert.Null(store.TryGet(3));
    }

    [Fact]
    public async Task Verifying_the_library_invalidates_the_session_because_files_may_have_disappeared()
    {
        Seed(1, "Culto", 3);
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 0, null, null)));
        _sessions.Invalidate();                                                                           // lo que hace MediaVerifyLibraryHandler tras verificar
        Assert.Equal(PresentationErrorCodes.NotLoaded, (await Fails(() => Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 1, null, null))))).Code);
        await Run(Show(), Cmd(IpcTypes.PresentationShow, new PresentationShowPayload(1, 1, null, null)));  // el panel manda show una vez y sigue
        await Run(Goto(), Cmd(IpcTypes.PresentationGoto, new PresentationGotoPayload(1, 2, null, null)));
        Assert.Equal(3, _output.Images.Count);
    }

    // ───────────── eventos de la importación ─────────────

    [Fact]
    public void The_import_sink_publishes_progress_and_results_with_codes_and_counts_only_and_invalidates_the_session()
    {
        _sessions.Set(new(1, ["a"]));
        var sink = new OutboxPresentationImportSink(_outbox, _sessions);
        sink.Progress("imp", "converting", 3, 10);
        sink.Finished("imp", new PresentationImportOutcome(true, null, null, PresentationId: 5, SlideCount: 9, HiddenSkipped: 2, FailedPages: 1));
        sink.Finished("imp2", new PresentationImportOutcome(false, ConversionErrorCodes.NeedsDecision, "Hay otra versión.", ExistingId: 4, DecisionKind: "similar"));
        sink.Finished("imp3", new PresentationImportOutcome(true, ConversionErrorCodes.AlreadyImported, null, ExistingId: 8, AlreadyImported: true));

        var progress = _outbox.Of(IpcTypes.PresentationImportProgress).Single().GetPayload<PresentationImportProgressPayload>();
        Assert.Equal(("imp", "converting", 3L, 10L), (progress.ImportId, progress.Phase, progress.Done, progress.Total));
        var done = _outbox.Of(IpcTypes.PresentationImportFinished).Select(e => e.GetPayload<PresentationImportFinishedPayload>()).ToArray();
        Assert.Equal((true, 5L, 9), (done[0].Ok, done[0].PresentationId, done[0].SlideCount));
        Assert.Equal([("hiddenSkipped", 2), ("pagesReplaced", 1)], done[0].Warnings.Select(w => (w.Code, w.Count)));
        Assert.Equal((ConversionErrorCodes.NeedsDecision, "similar", 4L), (done[1].ErrorCode, done[1].Decision!.Kind, done[1].Decision!.ExistingId));
        Assert.Null(done[1].PresentationId);
        Assert.Equal((true, 8L), (done[2].AlreadyImported, done[2].PresentationId));                       // «ya importada» apunta a la existente
        Assert.Null(_sessions.TryGet(1));
        Assert.All(_outbox.Sent, s => Assert.Equal(Targets.Control, s.Targets));
    }

    // ───────────── fallo de imagen en la salida ─────────────

    [Fact]
    public async Task The_output_can_report_a_failed_image_and_a_bogus_report_is_rejected()
    {
        var handler = new OutputReportContentFailureHandler(_output);
        await Run(handler, Cmd(IpcTypes.OutputReportContentFailure, new OutputReportContentFailurePayload("s12", ContentFailureReason.DecodeFailed)));
        Assert.Equal([("s12", ContentFailureReason.DecodeFailed)], _output.ContentFailures);
        await Assert.ThrowsAsync<IpcException>(async () => await Run(handler, Cmd(IpcTypes.OutputReportContentFailure, new OutputReportContentFailurePayload("", ContentFailureReason.DecodeFailed))));
        Assert.Single(_output.ContentFailures);
    }

    [Fact]
    public void The_failure_text_names_the_position_of_the_slide_and_never_a_file_or_a_title()
    {
        Assert.Equal("No se pudo mostrar la diapositiva 7: el archivo no está o está dañado. La salida sigue mostrando lo anterior.", ContentFailures.Describe(ContentFailureReason.DecodeFailed, 7));
        Assert.StartsWith("No se pudo mostrar la diapositiva:", ContentFailures.Describe(ContentFailureReason.LoadTimeout, null));
        Assert.Contains("cargó a tiempo", ContentFailures.Describe(ContentFailureReason.LoadTimeout, 2));
    }

    // ───────────── el diálogo de archivos ─────────────

    private PresentationPickFileHandler Picker(FakeFilePicker picker) => new(picker, _outbox, NullLogger<PresentationPickFileHandler>.Instance);

    [Fact]
    public async Task Picking_a_file_returns_at_once_without_holding_the_lane_and_the_choice_arrives_as_an_event_with_the_command_id()
    {
        var picker = new FakeFilePicker { Result = "C:\\Presentaciones\\culto.pptx", Hold = new TaskCompletionSource() };
        var handler = Picker(picker);
        await Run(handler, Cmd(IpcTypes.PresentationPickFile, new { }, id: "pick1"));             // vuelve aunque el diálogo siga abierto
        Assert.Empty(_outbox.Of(IpcTypes.PresentationFilePicked));

        picker.Hold.SetResult();
        await WaitUntilAsync(() => _outbox.Of(IpcTypes.PresentationFilePicked).Length == 1);
        var picked = _outbox.Of(IpcTypes.PresentationFilePicked)[0].GetPayload<PresentationFilePickedPayload>();
        Assert.Equal(("pick1", "C:\\Presentaciones\\culto.pptx"), (picked.CommandId, picked.Path));
        Assert.All(_outbox.Sent, s => Assert.Equal(Targets.Control, s.Targets));
    }

    [Fact]
    public async Task A_second_click_while_the_dialog_is_open_is_ignored_and_cancelling_or_a_broken_dialog_gives_no_file_without_failing()
    {
        var picker = new FakeFilePicker { Hold = new TaskCompletionSource() };
        var handler = Picker(picker);
        await Run(handler, Cmd(IpcTypes.PresentationPickFile, new { }, id: "a"));
        await Run(handler, Cmd(IpcTypes.PresentationPickFile, new { }, id: "b"));
        await WaitUntilAsync(() => picker.Calls >= 1);
        await Task.Delay(100);
        Assert.Equal(1, picker.Calls);                                                            // la segunda pulsación no abrió otro diálogo
        picker.Hold.SetResult();                                                                  // cancelado: Result nulo
        await WaitUntilAsync(() => _outbox.Of(IpcTypes.PresentationFilePicked).Length == 1);
        Assert.Null(_outbox.Of(IpcTypes.PresentationFilePicked)[0].GetPayload<PresentationFilePickedPayload>().Path);

        var broken = new FakeFilePicker { Throws = true };
        await Run(Picker(broken), Cmd(IpcTypes.PresentationPickFile, new { }, id: "c"));
        await WaitUntilAsync(() => _outbox.Of(IpcTypes.PresentationFilePicked).Length == 2);
        Assert.Null(_outbox.Of(IpcTypes.PresentationFilePicked)[1].GetPayload<PresentationFilePickedPayload>().Path);
        // y después de cerrarse se puede abrir otra vez
        picker.Hold = null; picker.Result = "C:\\otra.pdf";
        await Run(handler, Cmd(IpcTypes.PresentationPickFile, new { }, id: "d"));
        await WaitUntilAsync(() => _outbox.Of(IpcTypes.PresentationFilePicked).Length == 3);
        Assert.Equal("C:\\otra.pdf", _outbox.Of(IpcTypes.PresentationFilePicked)[2].GetPayload<PresentationFilePickedPayload>().Path);
    }

    [Fact]
    public async Task The_detail_names_the_lists_that_use_the_presentation_before_it_is_deleted()
    {
        Seed(1, "Culto", 3);
        _repo.Lists.AddRange([new(5, "Domingo", "2026-12-06"), new(7, "Plantilla", null)]);
        var detail = Reply<PresentationDetailPayload>(await Run(new PresentationGetHandler(_repo, _storage), Query(IpcTypes.PresentationGet, new PresentationGetRequest(1))));
        Assert.Equal([("Domingo", 5L), ("Plantilla", 7L)], detail.UsedInLists.Select(l => (l.Name, l.Id)));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int ms = 8000) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (!condition() && DateTime.UtcNow < end) await Task.Delay(20); Assert.True(condition(), "No se cumplió la condición a tiempo."); }
}
