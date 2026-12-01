using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.App;
using OakProyektor.App.Handlers;
using OakProyektor.App.Media;
using OakProyektor.Core.Library;
using OakProyektor.Core.Media;
using OakProyektor.Core.Output;
using OakProyektor.Data;
using OakProyektor.Core.Playlists;
using OakProyektor.Core.Songs;
using OakProyektor.Data.Media;
using OakProyektor.Data.Playlists;
using OakProyektor.Data.Songs;
using OakProyektor.Ipc;
using OakProyektor.Ipc.Messages;
using OakProyektor.Tests.Data;
using OakProyektor.Tests.Ipc;
using OakProyektor.Tests.Media;
using OakProyektor.Tests.Songs;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// Migración 15: las diapositivas y los originales de las presentaciones son filas de <c>MediaItems</c> con <c>Source = 'PRESENTATION'</c>. La biblioteca NO las ve (no las lista ni las cuenta) y nadie puede renombrarlas, moverlas,
/// borrarlas, verificarlas, usarlas de fondo ni añadirlas a una lista desde los comandos de medios; el mantenimiento (verificar biblioteca) SÍ las ve. Una imagen que el operador importa y ya existía como diapositiva pasa
/// a ser de la biblioteca. Todo con datos sintéticos.
/// </summary>
public sealed class HiddenMediaRowsTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oak-hidden-media-tests", Guid.NewGuid().ToString("N"));
    private MediaRepository _media = null!;
    private PlaylistRepository _lists = null!;
    private SongRepository _songs = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        Directory.CreateDirectory(Path.Combine(_dir, "src"));
        _media = new MediaRepository(_db.Connections, new AlwaysReady(), null, new MediaRepositoryOptions { WriteTimeoutSeconds = 1 });
        _lists = new PlaylistRepository(_db.Connections, new AlwaysReady(), null, new PlaylistRepositoryOptions { WriteTimeoutSeconds = 1 });
        _songs = new SongRepository(_db.Connections, new AlwaysReady());
    }

    public Task DisposeAsync()
    {
        _db.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private static string Sha(string seed) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed))).ToLowerInvariant();

    private async Task<long> VisibleVideoAsync(string name, long? folder = null) =>
        (await _media.InsertAsync(new NewMediaItem(MediaItemKind.Video, name, folder, name + ".mp4", ".mp4", 1000, Sha(name), 5000, 1920, 1080, "MP4", "H.264", "AAC", true, null), default)).Id;

    /// <summary>Una fila de presentación (lo que escribirá el módulo de presentaciones): una diapositiva (IMAGE) o el original (DOCUMENT).</summary>
    private async Task<long> HiddenAsync(string seed, string kind = "IMAGE", string ext = ".png", long bytes = 500, string? sha = null, long? folder = null)
    {
        await using var c = await _db.OpenAsync();
        return await c.ExecuteScalarAsync<long>(
            "INSERT INTO MediaItems (Kind, Name, FolderId, OriginalFileName, Ext, Bytes, Sha256, Status, Source, CreatedAt, UpdatedAt) VALUES (@kind, 'Diapositiva', @folder, @seed, @ext, @bytes, @sha, 'OK', 'PRESENTATION', '2026-11-29T10:00:00Z', '2026-11-29T10:00:00Z'); SELECT last_insert_rowid();",
            new { kind, folder, seed, ext, bytes, sha = sha ?? Sha(seed) });
    }

    private static async Task<MediaException> RefusedAsync(Func<Task> action) => await Assert.ThrowsAsync<MediaException>(action);

    // ───────────── la biblioteca no las ve ─────────────

    [Fact]
    public async Task Presentation_rows_are_not_listed_counted_or_summed_and_reading_one_reports_where_it_comes_from()
    {
        var folder = (await _media.CreateFolderAsync("Fondos", default)).Id;
        var visible = await VisibleVideoAsync("Video sintético", folder);
        var slide = await HiddenAsync("diapositiva-1", folder: folder);
        var original = await HiddenAsync("original-1", "DOCUMENT", ".pptx", bytes: 7000);

        var list = await _media.ListAsync(new MediaQuery(), default);
        Assert.Equal([visible], list.Items.Select(i => i.Id));
        Assert.Equal((1, 1000L), (list.TotalItems, list.TotalBytes));              // ni el conteo ni el tamaño total incluyen lo oculto
        Assert.Equal(1, list.Folders.Single().ItemCount);                           // ni el conteo de la carpeta
        Assert.Empty((await _media.ListAsync(new MediaQuery(Text: "Diapositiva"), default)).Items);   // ni la búsqueda por nombre
        Assert.Empty((await _media.ListAsync(new MediaQuery(Kind: MediaItemKind.Image), default)).Items);

        var s = (await _media.GetAsync(slide, default))!;
        Assert.Equal((MediaSource.Presentation, MediaItemKind.Image), (s.Source, s.Kind));
        var o = (await _media.GetAsync(original, default))!;
        Assert.Equal((MediaSource.Presentation, MediaItemKind.Document), (o.Source, o.Kind));       // v20: el original es un Document de verdad, no una imagen con una marca
        Assert.Equal((MediaSource.Import, false), ((await _media.GetAsync(visible, default))!.Source, false));
    }

    [Fact]
    public async Task Renaming_moving_deleting_verifying_or_giving_a_thumbnail_to_a_presentation_row_is_refused_and_an_unknown_id_is_still_not_found()
    {
        var folder = (await _media.CreateFolderAsync("Fondos", default)).Id;
        var slide = await HiddenAsync("diapositiva-2");
        var original = await HiddenAsync("original-2", "DOCUMENT", ".pdf");

        foreach (var id in new[] { slide, original })
        {
            Assert.Equal(MediaErrorCodes.ManagedByPresentation, (await RefusedAsync(() => _media.RenameAsync(id, "otro", default))).Code);
            Assert.Equal(MediaErrorCodes.ManagedByPresentation, (await RefusedAsync(() => _media.MoveAsync(id, folder, default))).Code);
            Assert.Equal(MediaErrorCodes.ManagedByPresentation, (await RefusedAsync(() => _media.DeleteAsync(id, default))).Code);
            Assert.Equal(MediaErrorCodes.ManagedByPresentation, (await RefusedAsync(() => _media.ApplyProbeAsync(id, true, 1, 1, 1, null, default))).Code);
            Assert.Equal(MediaErrorCodes.ManagedByPresentation, (await RefusedAsync(() => _media.SetThumbnailAsync(id, true, default))).Code);
        }
        // Nada cambió.
        await using (var c = await _db.OpenAsync())
        {
            Assert.Equal(2L, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM MediaItems WHERE Source = 'PRESENTATION' AND Name = 'Diapositiva' AND FolderId IS NULL AND HasThumbnail = 0 AND Revision = 1"));
        }
        Assert.Equal(MediaErrorCodes.NotFound, (await RefusedAsync(() => _media.RenameAsync(987654, "x", default))).Code);
        Assert.Equal(MediaErrorCodes.NotFound, (await RefusedAsync(() => _media.MoveAsync(987654, null, default))).Code);
        Assert.Equal(MediaErrorCodes.NotFound, (await RefusedAsync(() => _media.SetThumbnailAsync(987654, true, default))).Code);
        Assert.False((await _media.DeleteAsync(987654, default)).Existed);

        // Lo de la biblioteca sigue funcionando como siempre.
        var video = await VisibleVideoAsync("Video normal");
        Assert.Equal("Nuevo nombre", (await _media.RenameAsync(video, "Nuevo nombre", default)).Name);
        Assert.Equal(folder, (await _media.MoveAsync(video, folder, default)).FolderId);
        await _media.SetThumbnailAsync(video, true, default);
        Assert.True((await _media.DeleteAsync(video, default)).Existed);
    }

    [Fact]
    public async Task The_library_maintenance_still_sees_every_row_and_can_mark_a_slide_or_an_original_missing()
    {
        var visible = await VisibleVideoAsync("Video sintético");
        var slide = await HiddenAsync("diapositiva-3");
        var original = await HiddenAsync("original-3", "DOCUMENT", ".ppt");

        var all = await _media.AllAsync(default);
        Assert.Equal([visible, slide, original], all.Select(i => i.Id));
        Assert.Equal([MediaSource.Import, MediaSource.Presentation, MediaSource.Presentation], all.Select(i => i.Source));
        Assert.Equal([false, false, true], all.Select(i => i.Kind == MediaItemKind.Document));

        await _media.SetStatusAsync([slide, original], MediaStatus.Missing, MediaErrorCodes.MissingFile, default);   // lo que hace «Verificar biblioteca»
        Assert.All((await _media.AllAsync(default)).Where(i => i.Id != visible), i => Assert.Equal(MediaStatus.Missing, i.Status));
        await _media.SetStatusAsync([slide, original], MediaStatus.Pending, null, default);
        Assert.All((await _media.AllAsync(default)).Where(i => i.Id != visible), i => Assert.Equal(MediaStatus.Pending, i.Status));
    }

    // ───────────── nadie las usa desde los medios, las listas ni las canciones ─────────────

    [Fact]
    public async Task A_presentation_row_cannot_be_added_to_a_list_as_a_media_item_nor_used_as_a_song_background()
    {
        var slide = await HiddenAsync("diapositiva-4");
        var original = await HiddenAsync("original-4", "DOCUMENT", ".pdf");
        var list = (await _lists.CreateAsync("Domingo sintético", "2026-11-29", null, default)).PlaylistId;
        static PlaylistItemInput Media(long id) => new(PlaylistItemTypes.Media, null, null, null, null, null, null, null, null, false, id, null, null, false);
        foreach (var id in new[] { slide, original })
        {
            var ex = await Assert.ThrowsAsync<PlaylistException>(() => _lists.AddItemAsync(list, Media(id), null, default));
            Assert.Equal(PlaylistErrorCodes.InvalidRequest, ex.Code);
        }
        Assert.Empty((await _lists.GetDetailAsync(list, null, default))!.Items);
        // El mismo caso con un video de verdad sí entra: la regla no rompió lo que ya funcionaba.
        await _lists.AddItemAsync(list, Media(await VisibleVideoAsync("Testimonio sintético")), null, default);
        Assert.Single((await _lists.GetDetailAsync(list, null, default))!.Items);

        // Un fondo de canción apuntando a una diapositiva se guarda como «sin fondo» (igual que un medio que no existe): la canción no depende de lo que borre una presentación.
        var saved = await _songs.SaveAsync(new SongSaveRequest(null, null, "Canción con fondo", null, null, null, null, new SongBackground("media", null, null, true, slide), [new(null, "Verso 1", null, SyntheticSong.Text(1))], [0]), default);
        await using var c = await _db.OpenAsync();
        Assert.Null(await c.ExecuteScalarAsync<long?>("SELECT BackgroundMediaId FROM Songs WHERE Id = @id", new { id = saved.SongId }));
    }

    [Fact]
    public async Task The_media_commands_by_id_treat_a_presentation_row_as_managed_by_the_presentation_and_a_library_row_as_before()
    {
        var storage = new MediaStorage(Path.Combine(_dir, "media"));
        var slide = await HiddenAsync("diapositiva-5");
        var video = await VisibleVideoAsync("Video sintético");

        var slideRow = await _media.GetAsync(slide, default);
        var videoRow = await _media.GetAsync(video, default);
        var ex = Assert.Throws<IpcException>(() => MediaIpc.Require(slideRow));
        Assert.Equal(MediaErrorCodes.ManagedByPresentation, ex.Code);
        Assert.Equal(MediaErrorCodes.NotFound, Assert.Throws<IpcException>(() => MediaIpc.Require(null)).Code);
        Assert.Equal(video, MediaIpc.Require(videoRow).Id);

        // Y el handler real de «media.get».
        var handler = new MediaGetHandler(_media, storage);
        var refused = await Assert.ThrowsAsync<IpcException>(() => handler.HandleAsync(IpcEnvelope.Create(IpcKind.Query, IpcTypes.MediaGet, new MediaGetRequest(slide)), default));
        Assert.Equal(MediaErrorCodes.ManagedByPresentation, refused.Code);
        Assert.NotNull(await handler.HandleAsync(IpcEnvelope.Create(IpcKind.Query, IpcTypes.MediaGet, new MediaGetRequest(video)), default));
    }

    // ───────────── importar lo que ya era una diapositiva ─────────────

    private async Task<MediaImportFinishedPayload> ImportAsync(MediaImportService importer, Outbox outbox, string path, string? name, long? folder)
    {
        importer.Start("imp-1", new MediaImportPayload(path, name, folder));
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            using var cts = new CancellationTokenSource(150);
            try
            {
                await foreach (var (_, json) in outbox.ReadAllAsync(cts.Token))
                {
                    Assert.True(IpcSerializer.TryParse(json, out var e, out var err), err);
                    if (e!.Type == IpcTypes.MediaImportFinished) return e.GetPayload<MediaImportFinishedPayload>();
                }
            }
            catch (OperationCanceledException) { }
        }
        throw new TimeoutException("La importación no terminó");
    }

    [Fact]
    public async Task Importing_an_image_that_already_exists_as_a_slide_makes_that_row_visible_in_the_library_instead_of_reporting_a_hidden_duplicate()
    {
        var png = SyntheticMedia.Png(800, 600);
        var sha = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
        var slide = await HiddenAsync("diapositiva-6", ext: ".png", bytes: png.Length, sha: sha);
        var folder = (await _media.CreateFolderAsync("Fondos", default)).Id;
        var path = Path.Combine(_dir, "src", "Imagen del operador.png"); File.WriteAllBytes(path, png);
        var outbox = new Outbox(NullLogger<Outbox>.Instance);
        using var importer = new MediaImportService(_media, new MediaStorage(Path.Combine(_dir, "media")), new PhysicalMediaFileSystem(), new FakeSpace(), new ScriptedOpener(), outbox, NullLogger<MediaImportService>.Instance);

        var finished = await ImportAsync(importer, outbox, path, "Mi imagen", folder);

        Assert.True(finished.Ok, finished.ErrorMessage);
        Assert.Equal(slide, finished.MediaId);                                       // la MISMA fila: no hay otra ni «ya está» sobre algo oculto
        var item = (await _media.GetAsync(slide, default))!;
        Assert.Equal((MediaSource.Import, "Mi imagen", (long?)folder), (item.Source, item.Name, item.FolderId));
        Assert.Equal([slide], (await _media.ListAsync(new MediaQuery(), default)).Items.Select(i => i.Id));   // ahora la biblioteca la muestra
        Assert.Equal("Mi imagen", (await _media.RenameAsync(slide, "Mi imagen", default)).Name);              // y ya se puede gestionar
    }

    [Fact]
    public async Task Importing_content_that_matches_an_original_document_is_still_a_plain_duplicate_and_never_promotes_it()
    {
        var png = SyntheticMedia.Png(640, 480);
        var sha = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
        var original = await HiddenAsync("original-6", "DOCUMENT", ".pptx", bytes: png.Length, sha: sha);
        var path = Path.Combine(_dir, "src", "igual.png"); File.WriteAllBytes(path, png);
        var outbox = new Outbox(NullLogger<Outbox>.Instance);
        using var importer = new MediaImportService(_media, new MediaStorage(Path.Combine(_dir, "media")), new PhysicalMediaFileSystem(), new FakeSpace(), new ScriptedOpener(), outbox, NullLogger<MediaImportService>.Instance);

        var finished = await ImportAsync(importer, outbox, path, null, null);

        Assert.False(finished.Ok);
        Assert.Equal(MediaErrorCodes.Duplicate, finished.ErrorCode);
        Assert.Equal(MediaSource.Presentation, (await _media.GetAsync(original, default))!.Source);   // sigue oculto
        Assert.Empty((await _media.ListAsync(new MediaQuery(), default)).Items);
    }
}
