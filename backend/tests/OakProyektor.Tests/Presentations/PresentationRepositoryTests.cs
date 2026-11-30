using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using OakProyektor.Core.Media;
using OakProyektor.Core.Presentations;
using OakProyektor.Data;
using OakProyektor.Data.Media;
using OakProyektor.Data.Presentations;
using OakProyektor.Tests.Data;
using OakProyektor.Tests.Ipc;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// Repositorio de presentaciones sobre una BD real (SQLite temporal) con datos sintéticos: ni un título ni un nombre de archivo reales. Lo que más importa: el alta es atómica y reutiliza lo que ya existe por contenido,
/// actualizar conserva el Id (las listas siguen apuntando a la presentación), borrar deja los elementos «faltantes», la recolección nunca toca la biblioteca ni lo que la salida muestra, y los registros no llevan nombres.
/// </summary>
public sealed class PresentationRepositoryTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    private readonly ListLogger<PresentationRepository> _log = new();
    private PresentationRepository _repo = null!;
    private MediaRepository _media = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _repo = new PresentationRepository(_db.Connections, new AlwaysReady(), _log, new PresentationRepositoryOptions { WriteTimeoutSeconds = 1 });
        _media = new MediaRepository(_db.Connections, new AlwaysReady(), null, new MediaRepositoryOptions { WriteTimeoutSeconds = 1 });
    }

    public Task DisposeAsync() { _db.Dispose(); return Task.CompletedTask; }

    internal static string Sha(string seed) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed))).ToLowerInvariant();

    internal static NewSlideImage Slide(string seed, int w = 1920, int h = 1080, bool thumb = true) => new(Sha(seed), ".png", 1000 + seed.Length, w, h, thumb);

    internal static PresentationImport Import(string title, string fileName, params NewSlideImage[] slides) =>
        new(title, PresentationSourceType.Pptx, new NewOriginal(Sha("original:" + fileName + ":" + title), ".pptx", 50_000, fileName), slides, 0, 1920);

    private static async Task<PresentationException> FailsAsync(Func<Task> action) => await Assert.ThrowsAsync<PresentationException>(action);

    // ───────────── alta ─────────────

    [Fact]
    public async Task A_presentation_is_created_in_one_transaction_with_its_original_and_one_row_per_distinct_image()
    {
        var blank = Slide("en-blanco");
        var saved = await _repo.CreateAsync(Import("Culto sintético", "culto.pptx", Slide("a"), blank, Slide("b", 1920, 1440), blank, blank), default);

        var p = saved.Presentation;
        Assert.Equal(("Culto sintético", PresentationSourceType.Pptx, 5, 1, 1920, "culto.pptx", 50_000L), (p.Title, p.SourceType, p.SlideCount, p.Revision, p.LongSidePx, p.OriginalFileName, p.SourceBytes));
        Assert.Equal((0, false), (p.MissingSlides, p.OriginalMissing));
        // 3 imágenes distintas (la diapositiva en blanco se guarda UNA vez) + el original: 4 filas nuevas.
        Assert.Equal(4, saved.CreatedRows.Count);
        Assert.Equal(1, saved.CreatedRows.Count(r => r.IsOriginal));
        Assert.Equal(3, saved.CreatedRows.Count(r => !r.IsOriginal));

        var detail = (await _repo.GetAsync(p.Id, default))!;
        Assert.Equal([0, 1, 2, 3, 4], detail.Slides.Select(s => s.Index));
        Assert.Equal(detail.Slides[1].MediaId, detail.Slides[3].MediaId);                       // las repetidas apuntan a la MISMA fila
        Assert.Equal(detail.Slides[1].MediaId, detail.Slides[4].MediaId);
        Assert.NotEqual(detail.Slides[0].MediaId, detail.Slides[1].MediaId);
        Assert.Equal((1920, 1440), (detail.Slides[2].Width, detail.Slides[2].Height));
        Assert.All(detail.Slides, s => { Assert.False(s.Missing); Assert.True(s.HasThumbnail); Assert.Equal(".png", s.Ext); });
        Assert.Equal(p.SourceMediaId, saved.CreatedRows.Single(r => r.IsOriginal).MediaId);
        Assert.Equal(detail.Slides[0].MediaId, p.FirstSlideMediaId);
        Assert.Equal(1001L + 1009 + 1001, p.ImagesBytes);                                                   // «a», «en-blanco» y «b»: cada imagen distinta cuenta UNA vez
        Assert.Equal(await SumBytesAsync("Source = 'PRESENTATION' AND Kind = 'IMAGE'"), p.ImagesBytes);

        // Las filas son ocultas y están bien formadas.
        await using var c = await _db.OpenAsync();
        Assert.Equal(4L, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM MediaItems WHERE Source = 'PRESENTATION'"));
        Assert.Equal(1L, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM MediaItems WHERE Kind = 'DOCUMENT' AND Source = 'PRESENTATION' AND Status = 'OK'"));
        Assert.Equal(0L, (await _media.ListAsync(new MediaQuery(), default)).TotalItems);       // la biblioteca no ve nada
    }

    private async Task<long> SumBytesAsync(string where)
    {
        await using var c = await _db.OpenAsync();
        return await c.ExecuteScalarAsync<long>($"SELECT COALESCE(SUM(Bytes), 0) FROM MediaItems WHERE {where}");
    }

    [Fact]
    public async Task An_image_that_already_exists_is_reused_and_a_failed_creation_leaves_nothing_behind()
    {
        // La biblioteca ya tiene este contenido (importado por el operador): la diapositiva lo reutiliza sin crear otra fila ni cambiar su origen.
        var shared = Slide("compartida");
        await _media.InsertAsync(new NewMediaItem(MediaItemKind.Image, "Mi imagen", null, "mi.png", ".png", shared.Bytes, shared.Sha256, null, 1920, 1080, null, null, null, false, null), default);
        var first = await _repo.CreateAsync(Import("Una", "una.pptx", shared, Slide("propia-1")), default);
        Assert.Equal(2, first.CreatedRows.Count);                                                // la propia y el original; la compartida NO se creó
        await using (var c = await _db.OpenAsync())
            Assert.Equal("IMPORT", await c.ExecuteScalarAsync<string>("SELECT Source FROM MediaItems WHERE Sha256 = @s", new { s = shared.Sha256 }));
        // Otra presentación con la misma imagen: reutiliza la fila de la primera.
        var second = await _repo.CreateAsync(Import("Dos", "dos.pptx", Slide("propia-1"), Slide("propia-2")), default);
        Assert.Equal(2, second.CreatedRows.Count);                                               // propia-2 y el original

        // Un alta que falla a la mitad (diapositiva inválida) no deja NI filas NI presentación: es una sola transacción.
        var before = await CountRowsAsync();
        await FailsAsync(() => _repo.CreateAsync(Import("Rota", "rota.pptx", Slide("ok-1"), new NewSlideImage("no-es-un-hash", ".png", 10, 1, 1, false)), default));
        Assert.Equal(before, await CountRowsAsync());
    }

    private async Task<(long Media, long Presentations, long Slides)> CountRowsAsync()
    {
        await using var c = await _db.OpenAsync();
        return (await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM MediaItems"), await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Presentations"), await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM PresentationSlides"));
    }

    [Fact]
    public async Task Creating_validates_everything_and_never_leaves_a_partial_row()
    {
        var ok = Import("Válida", "valida.pptx", Slide("x"));
        async Task Invalid(PresentationImport import) { var ex = await FailsAsync(() => _repo.CreateAsync(import, default)); Assert.Equal(PresentationErrorCodes.InvalidRequest, ex.Code); }
        await Invalid(ok with { Slides = [] });
        await Invalid(ok with { SourceType = PresentationSourceType.Custom });
        await Invalid(ok with { LongSidePx = 100 });
        await Invalid(ok with { LongSidePx = 9000 });
        await Invalid(ok with { SkippedHidden = -1 });
        await Invalid(ok with { Original = ok.Original with { Sha256 = "corto" } });
        await Invalid(ok with { Original = ok.Original with { Bytes = 0 } });
        await Invalid(ok with { Slides = [Slide("x") with { Width = 0 }] });
        await Invalid(ok with { Slides = [Slide("x") with { Bytes = 0 }] });
        await Invalid(ok with { Slides = Enumerable.Range(0, PresentationLimits.HardMaxSlides + 1).Select(i => Slide("s" + i)).ToList() });
        Assert.Equal((0L, 0L, 0L), await CountRowsAsync());
        // El título se normaliza (espacios, longitud) y uno vacío no queda sin nombre.
        var saved = await _repo.CreateAsync(ok with { Title = "   Culto   del   domingo  " }, default);
        Assert.Equal("Culto del domingo", saved.Presentation.Title);
        var blank = await _repo.CreateAsync(Import("   ", "otra.pptx", Slide("y")), default);
        Assert.Equal("Sin nombre", blank.Presentation.Title);
    }

    [Fact]
    public async Task The_same_original_cannot_be_imported_twice()
    {
        var import = Import("Uno", "uno.pptx", Slide("a"));
        await _repo.CreateAsync(import, default);
        var before = await CountRowsAsync();
        var ex = await FailsAsync(() => _repo.CreateAsync(import with { Title = "Otro título" }, default));
        Assert.Equal(PresentationErrorCodes.DuplicateSource, ex.Code);
        Assert.Equal(before, await CountRowsAsync());
        var found = await _repo.FindBySourceShaAsync(import.Original.Sha256.ToUpperInvariant(), default);
        Assert.Equal("Uno", found!.Title);                                                        // se busca sin distinguir mayúsculas del hash
        Assert.Null(await _repo.FindBySourceShaAsync(Sha("nada"), default));
    }

    // ───────────── lectura ─────────────

    [Fact]
    public async Task Listing_searches_by_title_and_finds_similar_ones_by_file_name_or_title()
    {
        await _repo.CreateAsync(Import("Domingo de Pascua", "pascua-2026.pptx", Slide("a")), default);
        await _repo.CreateAsync(Import("Anuncios", "avisos.pptx", Slide("b"), Slide("c")), default);
        await _repo.CreateAsync(Import("Domingo de Ramos", "ramos.pptx", Slide("d")), default);

        var all = await _repo.ListAsync(null, 100, default);
        Assert.Equal(["Anuncios", "Domingo de Pascua", "Domingo de Ramos"], all.Items.Select(i => i.Title));   // por título, sin distinguir mayúsculas
        Assert.Equal((3, false), (all.TotalPresentations, all.Truncated));
        Assert.Equal(["Domingo de Pascua", "Domingo de Ramos"], (await _repo.ListAsync("domingo", 100, default)).Items.Select(i => i.Title));
        Assert.Empty((await _repo.ListAsync("100%", 100, default)).Items);                                // los comodines del usuario no son comodines
        var limited = await _repo.ListAsync(null, 2, default);
        Assert.Equal((2, true), (limited.Items.Count, limited.Truncated));

        Assert.Equal(["Domingo de Pascua"], (await _repo.FindSimilarAsync("PASCUA-2026.PPTX", "otro título", default)).Select(s => s.Title));
        Assert.Equal(["Anuncios"], (await _repo.FindSimilarAsync("nuevo.pptx", "anuncios", default)).Select(s => s.Title));
        Assert.Empty(await _repo.FindSimilarAsync("nada.pptx", "nada", default));
        Assert.Null(await _repo.GetAsync(424242, default));
    }

    // ───────────── actualizar, renombrar, borrar ─────────────

    private async Task<long> AddToListAsync(long presentationId, string listName = "Domingo sintético")
    {
        await using var c = await _db.OpenAsync();
        var list = await c.ExecuteScalarAsync<long>("INSERT INTO Playlists (Name, ServiceDate) VALUES (@n, '2026-11-29'); SELECT last_insert_rowid();", new { n = listName });
        await c.ExecuteAsync("INSERT INTO PlaylistItems (PlaylistId, SequenceIndex, ItemType, Title, PresentationId) VALUES (@l, 0, 'PRESENTATION', 'Presentación', @p)", new { l = list, p = presentationId });
        return list;
    }

    [Fact]
    public async Task Replacing_keeps_the_id_and_the_list_items_changes_the_slides_and_the_original_and_bumps_the_revision()
    {
        var created = await _repo.CreateAsync(Import("Culto", "culto.pptx", Slide("v1-a"), Slide("v1-b"), Slide("v1-c")), default);
        var id = created.Presentation.Id;
        await AddToListAsync(id);

        var newer = Import("Ignorado", "culto-v2.pptx", Slide("v1-a"), Slide("v2-x")) with { SkippedHidden = 2, LongSidePx = 2400 };
        var replaced = await _repo.ReplaceAsync(id, created.Presentation.Revision, newer, default);

        var p = replaced.Presentation;
        Assert.Equal((id, "Culto", 2, 2, 2, 2400, "culto-v2.pptx"), (p.Id, p.Title, p.SlideCount, p.Revision, p.SkippedHidden, p.LongSidePx, p.OriginalFileName));   // mismo Id y el título se conserva
        Assert.Equal(newer.Original.Sha256, p.SourceSha256);
        Assert.Equal(2, replaced.CreatedRows.Count);                                              // v2-x y el nuevo original; v1-a se reutilizó
        var detail = (await _repo.GetAsync(id, default))!;
        Assert.Equal(2, detail.Slides.Count);
        await using var c = await _db.OpenAsync();
        Assert.Equal(0L, await c.ExecuteScalarAsync<long>("SELECT IsMissing FROM PlaylistItems WHERE PresentationId = @id", new { id }));   // el elemento de la lista sigue vivo
        // Lo que ya nadie usa (v1-b, v1-c y el original viejo) sigue en la base hasta que se recolecte; no se borró nada por debajo.
        Assert.Equal(4L + 2, await RowCountAsync("Source = 'PRESENTATION'"));                      // 3 imágenes + original de antes, más 2 nuevas (v2-x y el original nuevo)
        // Una revisión caducada se rechaza sin cambiar nada.
        var ex = await FailsAsync(() => _repo.ReplaceAsync(id, 1, Import("X", "x.pptx", Slide("z")), default));
        Assert.Equal(PresentationErrorCodes.Conflict, ex.Code);
        Assert.Equal(2, (await _repo.GetAsync(id, default))!.Summary.Revision);
        Assert.Equal(PresentationErrorCodes.NotFound, (await FailsAsync(() => _repo.ReplaceAsync(999, 1, Import("X", "x.pptx", Slide("z")), default))).Code);
        // El original de OTRA presentación no se puede usar como el de esta.
        var other = await _repo.CreateAsync(Import("Otra", "otra.pptx", Slide("o")), default);
        var dup = await FailsAsync(() => _repo.ReplaceAsync(id, 2, Import("X", "x.pptx", Slide("z")) with { Original = new NewOriginal(other.Presentation.SourceSha256!, ".pptx", 5, "x.pptx") }, default));
        Assert.Equal(PresentationErrorCodes.DuplicateSource, dup.Code);
    }

    private async Task<long> RowCountAsync(string where)
    {
        await using var c = await _db.OpenAsync();
        return await c.ExecuteScalarAsync<long>($"SELECT COUNT(*) FROM MediaItems WHERE {where}");
    }

    [Fact]
    public async Task Replacing_with_the_same_original_regenerates_the_slides_without_a_duplicate_error()
    {
        var import = Import("Culto", "culto.pptx", Slide("a"), Slide("b"));
        var created = await _repo.CreateAsync(import, default);
        var again = await _repo.ReplaceAsync(created.Presentation.Id, 1, import with { Slides = [Slide("a2", 1920, 1440), Slide("b2", 1920, 1440)], LongSidePx = 2000 }, default);   // «volver a convertir»
        Assert.Equal((2, 2000, import.Original.Sha256), (again.Presentation.Revision, again.Presentation.LongSidePx, again.Presentation.SourceSha256));
        Assert.Equal(2, again.CreatedRows.Count);                                                 // las imágenes nuevas; el original ya existía y se reutilizó
        Assert.DoesNotContain(again.CreatedRows, r => r.IsOriginal);
    }

    [Fact]
    public async Task Renaming_needs_the_current_revision_and_deleting_leaves_the_list_items_missing_and_reports_how_many()
    {
        var created = await _repo.CreateAsync(Import("Original", "o.pptx", Slide("a"), Slide("b")), default);
        var id = created.Presentation.Id;
        var renamed = await _repo.RenameAsync(id, 1, "Nuevo título", default);
        Assert.Equal(("Nuevo título", 2), (renamed.Title, renamed.Revision));
        Assert.Equal(PresentationErrorCodes.Conflict, (await FailsAsync(() => _repo.RenameAsync(id, 1, "Otro", default))).Code);
        Assert.Equal(PresentationErrorCodes.NotFound, (await FailsAsync(() => _repo.RenameAsync(999, 1, "Otro", default))).Code);

        await AddToListAsync(id, "Lista 1");
        await AddToListAsync(id, "Lista 2");
        Assert.Equal(2, await _repo.CountListItemsAsync(id, default));
        Assert.Equal(PresentationErrorCodes.Conflict, (await FailsAsync(() => _repo.DeleteAsync(id, 1, default))).Code);   // revisión caducada: no borra nada
        Assert.NotNull(await _repo.GetAsync(id, default));

        var deleted = await _repo.DeleteAsync(id, 2, default);
        Assert.Equal((true, 2), (deleted.Existed, deleted.ListItemsLeftMissing));
        Assert.Null(await _repo.GetAsync(id, default));
        await using var c = await _db.OpenAsync();
        Assert.Equal(0L, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM PresentationSlides"));                         // las diapositivas se fueron en cascada
        Assert.Equal(2L, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM PlaylistItems WHERE IsMissing = 1 AND PresentationId IS NULL"));   // y los elementos NO desaparecieron: quedan faltantes
        Assert.Equal(new[] { 2 }, new[] { await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM PlaylistItems") });
        Assert.False((await _repo.DeleteAsync(id, 2, default)).Existed);                                                         // borrar lo que no existe no falla
    }

    // ───────────── recolección ─────────────

    [Fact]
    public async Task Collecting_removes_only_hidden_rows_nobody_uses_and_never_a_library_row_or_what_the_output_shows()
    {
        var one = await _repo.CreateAsync(Import("Uno", "uno.pptx", Slide("compartida"), Slide("solo-uno")), default);
        var two = await _repo.CreateAsync(Import("Dos", "dos.pptx", Slide("compartida"), Slide("solo-dos")), default);
        var library = await _media.InsertAsync(new NewMediaItem(MediaItemKind.Image, "De la biblioteca", null, "b.png", ".png", 10, Sha("biblioteca"), null, 10, 10, null, null, null, false, null), default);
        Assert.Empty(await _repo.CollectUnreferencedAsync(new HashSet<string>(), default));                                   // todo está en uso: no se recolecta nada

        await _repo.DeleteAsync(one.Presentation.Id, 1, default);
        var collected = await _repo.CollectUnreferencedAsync(new HashSet<string>(), default);
        // Solo «solo-uno» y el original de «Uno»: «compartida» la usa todavía «Dos»; la de la biblioteca no es de presentaciones.
        Assert.Equal(new[] { Sha("solo-uno"), one.Presentation.SourceSha256 }.OrderBy(x => x), collected.Select(r => r.Sha256).OrderBy(x => x));
        Assert.All(collected, r => Assert.True(r.MediaId > 0));
        Assert.Equal(1, await CountByShaAsync(Sha("compartida")));
        Assert.Equal(1, await CountByShaAsync(Sha("biblioteca")));
        Assert.Equal(0, await CountByShaAsync(Sha("solo-uno")));

        // Lo que la salida muestra o precarga se protege (sin distinguir mayúsculas) aunque ya nadie lo use; la siguiente pasada, sin protección, lo recoge.
        await _repo.DeleteAsync(two.Presentation.Id, 1, default);
        var shown = await _repo.CollectUnreferencedAsync(new HashSet<string> { Sha("solo-dos").ToUpperInvariant() }, default);
        Assert.DoesNotContain(Sha("solo-dos"), shown.Select(r => r.Sha256));
        Assert.Equal(1, await CountByShaAsync(Sha("solo-dos")));
        var rest = await _repo.CollectUnreferencedAsync(new HashSet<string>(), default);
        Assert.Contains(Sha("solo-dos"), rest.Select(r => r.Sha256));
        Assert.Equal(1, await CountByShaAsync(Sha("biblioteca")));                                                            // la de la biblioteca sigue ahí
        Assert.Equal(library.Id, (await _media.ListAsync(new MediaQuery(), default)).Items.Single().Id);
    }

    [Fact]
    public async Task An_image_the_operator_imported_that_was_a_slide_is_not_collected_after_it_becomes_a_library_item()
    {
        var created = await _repo.CreateAsync(Import("Uno", "uno.pptx", Slide("foto")), default);
        var slide = (await _repo.GetAsync(created.Presentation.Id, default))!.Slides.Single().MediaId!.Value;
        await _media.PromoteToImportAsync(slide, "Mi foto", null, default);
        await _repo.DeleteAsync(created.Presentation.Id, 1, default);
        var collected = await _repo.CollectUnreferencedAsync(new HashSet<string>(), default);
        Assert.DoesNotContain(Sha("foto"), collected.Select(r => r.Sha256));                                                  // ya es de la biblioteca: no se toca
        Assert.Equal(1, await CountByShaAsync(Sha("foto")));
    }

    private async Task<int> CountByShaAsync(string sha) { await using var c = await _db.OpenAsync(); return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM MediaItems WHERE Sha256 = @sha", new { sha }); }

    // ───────────── miniaturas, faltantes y registros ─────────────

    [Fact]
    public async Task Thumbnails_are_marked_through_the_presentation_repository_only_and_a_missing_slide_or_original_shows_in_the_summary()
    {
        var created = await _repo.CreateAsync(Import("Uno", "uno.pptx", Slide("a", thumb: false), Slide("b", thumb: false)), default);
        var detail = (await _repo.GetAsync(created.Presentation.Id, default))!;
        Assert.All(detail.Slides, s => Assert.False(s.HasThumbnail));
        Assert.False(detail.Summary.FirstSlideHasThumbnail);
        await _repo.SetThumbnailsAsync([detail.Slides[0].MediaId!.Value], default);
        Assert.True((await _repo.GetAsync(created.Presentation.Id, default))!.Summary.FirstSlideHasThumbnail);
        // La biblioteca de medios NO deja tocar estas filas (otra capa de la defensa).
        Assert.Equal(MediaErrorCodes.ManagedByPresentation, (await Assert.ThrowsAsync<MediaException>(() => _media.SetThumbnailAsync(detail.Slides[1].MediaId!.Value, true, default))).Code);
        // SetThumbnails ignora silenciosamente lo que no es de una presentación.
        var library = await _media.InsertAsync(new NewMediaItem(MediaItemKind.Image, "Biblioteca", null, "b.png", ".png", 10, Sha("bib"), null, 10, 10, null, null, null, false, null), default);
        await _repo.SetThumbnailsAsync([library.Id], default);
        Assert.False((await _media.GetAsync(library.Id, default))!.HasThumbnail);

        // «Verificar biblioteca» marca archivos desaparecidos: la presentación lo refleja.
        await _media.SetStatusAsync([detail.Slides[1].MediaId!.Value, created.Presentation.SourceMediaId!.Value], MediaStatus.Missing, MediaErrorCodes.MissingFile, default);
        var after = (await _repo.GetAsync(created.Presentation.Id, default))!;
        Assert.Equal((1, true), (after.Summary.MissingSlides, after.Summary.OriginalMissing));
        Assert.Equal([false, true], after.Slides.Select(s => s.Missing));
        Assert.Equal((1, true), ((await _repo.ListAsync(null, 10, default)).Items.Single().MissingSlides, (await _repo.ListAsync(null, 10, default)).Items.Single().OriginalMissing));
        // Si la fila de una diapositiva desaparece (SET NULL), también cuenta como faltante.
        await using var c = await _db.OpenAsync();
        await c.ExecuteAsync("DELETE FROM MediaItems WHERE Id = @id", new { id = detail.Slides[0].MediaId });
        var gone = (await _repo.GetAsync(created.Presentation.Id, default))!;
        Assert.Equal(2, gone.Summary.MissingSlides);
        Assert.Null(gone.Slides[0].MediaId);
        Assert.True(gone.Slides[0].Missing);
    }

    [Fact]
    public async Task The_log_carries_only_ids_and_counts_never_a_title_or_a_file_name()
    {
        var created = await _repo.CreateAsync(Import("Título Sensible del Operador", "nombre-privado-2026.pptx", Slide("a"), Slide("b")), default);
        await _repo.RenameAsync(created.Presentation.Id, 1, "Otro Título Privado", default);
        await _repo.ReplaceAsync(created.Presentation.Id, 2, Import("x", "otro-nombre-privado.pptx", Slide("c")), default);
        await _repo.DeleteAsync(created.Presentation.Id, 3, default);
        await _repo.CollectUnreferencedAsync(new HashSet<string>(), default);
        await FailsAsync(() => _repo.CreateAsync(Import("Rota", "rota.pptx", Slide("z")) with { Slides = [] }, default));

        Assert.NotEmpty(_log.Entries);
        var text = string.Join("\n", _log.Entries.Select(e => e.Message + e.Exception));
        foreach (var secret in new[] { "Sensible", "nombre-privado", "Privado", "otro-nombre", ".pptx" }) Assert.DoesNotContain(secret, text);
        Assert.DoesNotContain(_log.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Writes_use_the_busy_timeout_and_a_second_writer_gets_presentation_busy_instead_of_hanging()
    {
        await using var holder = await _db.OpenAsync();
        await using var tx = holder.BeginTransaction();            // un escritor largo: toma el bloqueo de escritura y no lo suelta
        await holder.ExecuteAsync("UPDATE Presentations SET Id = Id WHERE Id = -1", transaction: tx);
        var started = DateTime.UtcNow;
        var ex = await FailsAsync(() => _repo.CreateAsync(Import("Ocupada", "ocupada.pptx", Slide("a")), default));
        Assert.Equal(PresentationErrorCodes.Busy, ex.Code);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(6), "el tiempo de espera de la escritura debe estar acotado");
        await tx.RollbackAsync();
        Assert.Equal((0L, 0L, 0L), await CountRowsAsync());        // y no se cambió nada
    }
}
