using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.Core.Library;
using OakProyektor.Core.Media;
using OakProyektor.Core.Playlists;
using OakProyektor.Core.Songs;
using OakProyektor.Data;
using OakProyektor.Data.Media;
using OakProyektor.Data.Migrations;
using OakProyektor.Data.Playlists;
using OakProyektor.Data.Songs;
using OakProyektor.Tests.Data;
using OakProyektor.Tests.Ipc;
using OakProyektor.Tests.Songs;

namespace OakProyektor.Tests.Playlists;

/// <summary>
/// Elementos de MEDIO en las listas de culto y fondo de canción desde la biblioteca (protocolo v19, migración 14). Sobre una BD real (SQLite temporal) con datos sintéticos: ni un medio ni una letra
/// de verdad. Lo que más importa: un medio faltante o sin soporte NO rompe la lista (se salta y se avisa), borrar un medio nunca pierde el elemento, y la migración no pierde ni cambia nada.
/// </summary>
public sealed class PlaylistMediaTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    private PlaylistRepository _repo = null!;
    private SongRepository _songs = null!;
    private MediaRepository _media = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _repo = new PlaylistRepository(_db.Connections, new AlwaysReady(), null, new PlaylistRepositoryOptions { WriteTimeoutSeconds = 1 });
        _songs = new SongRepository(_db.Connections, new AlwaysReady());
        _media = new MediaRepository(_db.Connections, new AlwaysReady(), null, new MediaRepositoryOptions { WriteTimeoutSeconds = 1 });
    }

    public Task DisposeAsync() { _db.Dispose(); return Task.CompletedTask; }

    private async Task<long> NewMediaAsync(string name, MediaItemKind kind = MediaItemKind.Video)
    {
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name))).ToLowerInvariant();
        var ext = kind == MediaItemKind.Audio ? ".mp3" : kind == MediaItemKind.Image ? ".png" : ".mp4";
        return (await _media.InsertAsync(new NewMediaItem(kind, name, null, name + ext, ext, 100, sha, 5000, 1920, 1080, "MP4", "H.264", "AAC", true, null), default)).Id;
    }

    private async Task<long> NewSongAsync(string title) =>
        (await _songs.SaveAsync(new SongSaveRequest(null, null, title, null, null, null, null, null, [new(null, "Verso 1", null, SyntheticSong.Text(1))], [0]), default)).SongId;

    private async Task<long> NewListAsync() => (await _repo.CreateAsync("Domingo sintético", "2026-11-29", null, default)).PlaylistId;

    private static PlaylistItemInput Media(long mediaId, string? start = null, string? onEnd = null, bool loop = false) =>
        new(PlaylistItemTypes.Media, null, null, null, null, null, null, null, null, false, mediaId, start, onEnd, loop);

    private async Task<PlaylistDetail> GetAsync(long id) => (await _repo.GetDetailAsync(id, null, default))!;

    private static async Task InvalidAsync(Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<PlaylistException>(action);
        Assert.Equal(PlaylistErrorCodes.InvalidRequest, ex.Code);
    }

    // ───────────── añadir ─────────────

    [Fact]
    public async Task A_video_defaults_to_PLAY_and_an_audio_to_READY_in_pause_and_both_return_to_what_was_there()
    {
        var list = await NewListAsync();
        var video = await NewMediaAsync("Testimonio sintético");
        var audio = await NewMediaAsync("Pista sintética", MediaItemKind.Audio);
        await _repo.AddItemAsync(list, Media(video), null, default);
        await _repo.AddItemAsync(list, Media(audio), null, default);

        var items = (await GetAsync(list)).Items;
        Assert.Equal(["media", "media"], items.Select(i => i.ItemType));
        Assert.Equal(["video", "audio"], items.Select(i => i.MediaKind));
        Assert.Equal(["PLAY", "READY"], items.Select(i => i.StartMode));   // un audio nunca arranca sin pedirlo
        Assert.Equal(["BACK", "BACK"], items.Select(i => i.OnEnd));
        Assert.Equal(["Testimonio sintético", "Pista sintética"], items.Select(i => i.Title));
        Assert.All(items, i => { Assert.True(i.Projectable); Assert.False(i.IsMissing); Assert.Null(i.MediaProblem); Assert.False(i.Loop); });
        Assert.Equal([video, audio], items.Select(i => i.MediaId!.Value));
    }

    [Fact]
    public async Task Options_are_stored_and_invalid_or_misplaced_ones_are_refused_without_changing_anything()
    {
        var list = await NewListAsync();
        var video = await NewMediaAsync("Video");
        var image = await NewMediaAsync("Imagen", MediaItemKind.Image);
        var song = await NewSongAsync("Canción");
        await _repo.AddItemAsync(list, Media(video, "READY", "NEXT", true), null, default);
        var item = (await GetAsync(list)).Items.Single();
        Assert.Equal(("READY", "NEXT", true), (item.StartMode, item.OnEnd, item.Loop));

        await InvalidAsync(() => _repo.AddItemAsync(list, Media(image), null, default));                               // una imagen no se reproduce
        await InvalidAsync(() => _repo.AddItemAsync(list, Media(99999), null, default));                               // el medio no existe
        await InvalidAsync(() => _repo.AddItemAsync(list, Media(video, "AUTO"), null, default));
        await InvalidAsync(() => _repo.AddItemAsync(list, Media(video, null, "SIGUE"), null, default));
        await InvalidAsync(() => _repo.AddItemAsync(list, Media(0), null, default));
        await InvalidAsync(() => _repo.AddItemAsync(list, new PlaylistItemInput(PlaylistItemTypes.Song, song, null, null, null, null, null, null, null, false, video), null, default));   // una canción no lleva medio
        await InvalidAsync(() => _repo.AddItemAsync(list, new PlaylistItemInput(PlaylistItemTypes.Media, song, null, null, null, null, null, null, null, false, video), null, default));
        Assert.Single((await GetAsync(list)).Items);
    }

    [Fact]
    public async Task Options_can_be_changed_with_the_current_revision_and_an_edit_without_changes_is_not_a_change()
    {
        var list = await NewListAsync();
        var video = await NewMediaAsync("Video");
        var add = await _repo.AddItemAsync(list, Media(video), null, default);
        var itemId = add.ItemId!.Value;

        var changed = await _repo.UpdateItemAsync(list, itemId, new PlaylistItemUpdate(null, null, null, null, "READY", "STAY", true), add.Revision, default);
        Assert.True(changed.Changed);
        var item = (await GetAsync(list)).Items.Single();
        Assert.Equal(("READY", "STAY", true), (item.StartMode, item.OnEnd, item.Loop));

        var same = await _repo.UpdateItemAsync(list, itemId, new PlaylistItemUpdate(null, null, null, null, "READY", "STAY", true), changed.Revision, default);
        Assert.False(same.Changed);
        Assert.Equal(changed.Revision, same.Revision);   // sin cambios no sube la revisión

        var stale = await Assert.ThrowsAsync<PlaylistException>(() => _repo.UpdateItemAsync(list, itemId, new PlaylistItemUpdate(null, null, null, null, "PLAY", null, null), add.Revision, default));
        Assert.Equal(PlaylistErrorCodes.Conflict, stale.Code);
        await InvalidAsync(() => _repo.UpdateItemAsync(list, itemId, new PlaylistItemUpdate(null, null, null, null, "AHORA", null, null), changed.Revision, default));
        await InvalidAsync(() => _repo.UpdateItemAsync(list, itemId, new PlaylistItemUpdate("otro título", null, null, null), changed.Revision, default));   // un medio no cambia de título
    }

    // ───────────── faltantes: no rompen la lista ─────────────

    [Fact]
    public async Task A_deleted_medium_keeps_its_item_as_missing_with_its_title_and_navigation_skips_it()
    {
        var list = await NewListAsync();
        var song = await NewSongAsync("Canción A");
        var gone = await NewMediaAsync("Video borrado");
        var kept = await NewMediaAsync("Video que sigue");
        await _repo.AddItemAsync(list, new PlaylistItemInput(PlaylistItemTypes.Song, song, null, null, null, null, null, null, null, false), null, default);
        await _repo.AddItemAsync(list, Media(gone), null, default);
        await _repo.AddItemAsync(list, Media(kept), null, default);

        await _media.DeleteAsync(gone, default);

        var detail = await GetAsync(list);
        Assert.Equal(3, detail.Items.Count);   // no se pierde ningún elemento
        var missing = detail.Items[1];
        Assert.True(missing.IsMissing);
        Assert.Null(missing.MediaId);
        Assert.False(missing.Projectable);
        Assert.Equal("Video borrado", missing.Title);   // conserva su título para avisar «Falta: …»
        Assert.Equal(1, detail.MissingCount);
        Assert.Equal(2, PlaylistNavigation.Step(detail.Items, 0, 1));   // salta el faltante
        Assert.Equal(0, PlaylistNavigation.Step(detail.Items, 2, -1));
    }

    [Theory]
    [InlineData(MediaStatus.Missing, "fileMissing")]
    [InlineData(MediaStatus.Unsupported, "unsupported")]
    public async Task A_medium_whose_file_vanished_or_that_cannot_play_here_is_flagged_with_its_reason_and_skipped(MediaStatus status, string problem)
    {
        var list = await NewListAsync();
        var id = await NewMediaAsync("Video con problema");
        await _repo.AddItemAsync(list, Media(id), null, default);
        await _media.SetStatusAsync([id], status, status == MediaStatus.Unsupported ? MediaErrorCodes.DecodeFailed : null, default);

        var item = (await GetAsync(list)).Items.Single();
        Assert.Equal(problem, item.MediaProblem);
        Assert.True(item.IsMissing);
        Assert.False(item.Projectable);
        Assert.Equal(id, item.MediaId);   // el medio sigue ahí: «Verificar biblioteca» o importarlo de nuevo lo arregla sin tocar la lista
    }

    [Fact]
    public async Task A_manual_unlink_of_a_medium_is_refused_so_missing_only_comes_from_deleting_the_record()
    {
        var list = await NewListAsync();
        var id = await NewMediaAsync("Video");
        await _repo.AddItemAsync(list, Media(id), null, default);
        await using var c = await _db.OpenAsync();
        var ex = await Assert.ThrowsAsync<SqliteException>(() => c.ExecuteAsync("UPDATE PlaylistItems SET MediaId = NULL WHERE MediaId = @id", new { id }));
        Assert.Contains("solo queda faltante", ex.Message);
        Assert.Equal(0L, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM PlaylistItems WHERE MediaId IS NULL"));
    }

    [Fact]
    public async Task Duplicating_a_list_copies_the_media_options_and_skips_the_deleted_ones_counting_them()
    {
        var list = await NewListAsync();
        var a = await NewMediaAsync("A");
        var b = await NewMediaAsync("B", MediaItemKind.Audio);
        await _repo.AddItemAsync(list, Media(a, "PLAY", "NEXT", true), null, default);
        await _repo.AddItemAsync(list, Media(b, "PLAY", "STAY"), null, default);
        await _media.DeleteAsync(b, default);

        var copy = await _repo.DuplicateAsync(list, "Copia", "2026-12-06", default);

        Assert.Equal((1, 1), (copy.Copied, copy.Skipped));
        var item = (await GetAsync(copy.NewPlaylistId)).Items.Single();
        Assert.Equal((a, "PLAY", "NEXT", true), (item.MediaId, item.StartMode, item.OnEnd, item.Loop));
    }

    // ───────────── fondo de canción desde la biblioteca ─────────────

    private Task<SongSaveResult> SaveSongAsync(long? id, int? revision, SongBackground? background) =>
        _songs.SaveAsync(new SongSaveRequest(id, revision, "Canción con fondo", null, null, null, null, background, [new(null, "Verso 1", null, SyntheticSong.Text(1))], [0]), default);

    [Fact]
    public async Task A_song_background_from_the_library_is_stored_by_id_and_read_back()
    {
        var media = await NewMediaAsync("Fondo sintético");
        var saved = await SaveSongAsync(null, null, new SongBackground("media", null, null, true, media));
        var song = (await _songs.GetAsync(saved.SongId, default))!;
        Assert.Equal(("media", media, null), (song.Background!.Kind, song.Background.MediaId, song.Background.Path));
        await using var c = await _db.OpenAsync();
        Assert.Equal((long?)media, await c.ExecuteScalarAsync<long?>("SELECT BackgroundMediaId FROM Songs WHERE Id = @id", new { id = saved.SongId }));
        Assert.Null(await c.ExecuteScalarAsync<string?>("SELECT BackgroundKind FROM Songs WHERE Id = @id", new { id = saved.SongId }));   // las columnas por ruta no se usan
    }

    [Fact]
    public async Task Switching_between_a_path_background_and_a_library_background_clears_the_other_one()
    {
        var media = await NewMediaAsync("Fondo");
        var saved = await SaveSongAsync(null, null, new SongBackground("video", "C:\\fondos\\a.mp4", null, true));
        var toMedia = await SaveSongAsync(saved.SongId, saved.Revision, new SongBackground("media", null, null, true, media));
        Assert.Equal("media", (await _songs.GetAsync(saved.SongId, default))!.Background!.Kind);
        await using (var c = await _db.OpenAsync())
            Assert.Null(await c.ExecuteScalarAsync<string?>("SELECT BackgroundPath FROM Songs WHERE Id = @id", new { id = saved.SongId }));
        var toPath = await SaveSongAsync(saved.SongId, toMedia.Revision, new SongBackground("image", "C:\\fondos\\b.png", null, true));
        var song = (await _songs.GetAsync(saved.SongId, default))!;
        Assert.Equal(("image", null), (song.Background!.Kind, song.Background.MediaId));
        var none = await SaveSongAsync(saved.SongId, toPath.Revision, null);
        Assert.Null((await _songs.GetAsync(saved.SongId, default))!.Background);
        Assert.True(none.Revision > toPath.Revision);
    }

    [Fact]
    public async Task A_library_background_needs_its_medium_and_a_vanished_one_leaves_the_song_without_background_instead_of_failing()
    {
        await Assert.ThrowsAsync<SongException>(() => SaveSongAsync(null, null, new SongBackground("media", null, null, true, null)));
        await Assert.ThrowsAsync<SongException>(() => SaveSongAsync(null, null, new SongBackground("video", "C:\\x.mp4", null, true, 5)));   // solo «media» lleva MediaId
        var saved = await SaveSongAsync(null, null, new SongBackground("media", null, null, true, 424242));   // ese medio no existe
        Assert.Null((await _songs.GetAsync(saved.SongId, default))!.Background);
    }

    [Fact]
    public async Task A_medium_used_as_a_song_background_cannot_be_deleted_until_the_song_changes_it()
    {
        var media = await NewMediaAsync("Fondo en uso");
        var saved = await SaveSongAsync(null, null, new SongBackground("media", null, null, true, media));
        var ex = await Assert.ThrowsAsync<MediaException>(() => _media.DeleteAsync(media, default));
        Assert.Equal("media.inUse", ex.Code);
        Assert.NotNull(await _media.GetAsync(media, default));

        await SaveSongAsync(saved.SongId, saved.Revision, null);
        Assert.True((await _media.DeleteAsync(media, default)).Existed);
    }

    [Fact]
    public async Task Restoring_an_earlier_version_brings_back_its_library_background_and_the_snapshot_keeps_it()
    {
        var media = await NewMediaAsync("Fondo restaurable");
        var first = await SaveSongAsync(null, null, new SongBackground("media", null, null, true, media));
        var second = await SaveSongAsync(first.SongId, first.Revision, null);   // la versión 1 queda como copia previa
        await _songs.RestoreRevisionAsync(first.SongId, null, second.Revision, default);
        var restored = (await _songs.GetAsync(first.SongId, default))!;
        Assert.Equal(("media", media), (restored.Background!.Kind, restored.Background.MediaId));
    }

    // ───────────── migración 14 sobre una base existente ─────────────

    [Fact]
    public async Task Migration_14_rebuilds_the_items_table_without_losing_or_changing_anything_and_media_items_work_afterwards()
    {
        var embedded = Migration.LoadEmbedded(typeof(DatabaseInitializer).Assembly);
        using var fresh = new TestDatabase();
        long list, deletedSong;
        List<string> before;
        await using (var c = await fresh.OpenAsync())
        {
            await new MigrationRunner([.. embedded.Take(13)], fresh.Options, NullLogger<MigrationRunner>.Instance).RunAsync(c, CancellationToken.None);
            Assert.Equal(13L, await c.ExecuteScalarAsync<long>("PRAGMA user_version"));
            async Task<long> Insert(string sql, object? p = null) => await c.ExecuteScalarAsync<long>(sql + "; SELECT last_insert_rowid();", p);
            var kept = await Insert("INSERT INTO Songs (Title, BackgroundKind, BackgroundPath, BackgroundMuted) VALUES ('Canción sintética A', 'video', 'C:\\fondos\\a.mp4', 1)");
            deletedSong = await Insert("INSERT INTO Songs (Title) VALUES ('Canción sintética B')");
            await c.ExecuteAsync("INSERT INTO Bibles (Abbreviation, Name, Language) VALUES ('TST', 'Biblia sintética', 'es')");
            list = await Insert("INSERT INTO Playlists (Name, ServiceDate) VALUES ('Domingo sintético', '2026-11-22')");
            const string item = "INSERT INTO PlaylistItems (PlaylistId, SequenceIndex, ItemType, Title, SongId, BookNumber, Chapter, VerseStart, VerseEnd, BibleAbbreviation, Note, ClearOnActivate) VALUES (@p, @i, @t, @title, @s, @b, @c, @v, @e, @a, @n, @k)";
            await c.ExecuteAsync(item, new { p = list, i = 0, t = "SONG", title = "Canción sintética A", s = (long?)kept, b = (int?)null, c = (int?)null, v = (int?)null, e = (int?)null, a = (string?)null, n = (string?)null, k = 0 });
            await c.ExecuteAsync(item, new { p = list, i = 1, t = "SONG", title = "Canción sintética A", s = (long?)kept, b = (int?)null, c = (int?)null, v = (int?)null, e = (int?)null, a = (string?)null, n = (string?)null, k = 0 });   // repetida
            await c.ExecuteAsync(item, new { p = list, i = 2, t = "SONG", title = "Canción sintética B", s = (long?)deletedSong, b = (int?)null, c = (int?)null, v = (int?)null, e = (int?)null, a = (string?)null, n = (string?)null, k = 0 });
            await c.ExecuteAsync(item, new { p = list, i = 3, t = "PASSAGE", title = "Libro 43 3:16", s = (long?)null, b = (int?)43, c = (int?)3, v = (int?)16, e = (int?)null, a = "TST", n = (string?)null, k = 0 });
            await c.ExecuteAsync(item, new { p = list, i = 4, t = "NOTE", title = "Ofrendas", s = (long?)null, b = (int?)null, c = (int?)null, v = (int?)null, e = (int?)null, a = (string?)null, n = "Pasan los diáconos", k = 1 });
            await c.ExecuteAsync("DELETE FROM Songs WHERE Id = @id", new { id = deletedSong });
            before = await SnapshotAsync(c);
        }
        Assert.Equal(5, before.Count);

        var result = await fresh.Initializer.InitializeAsync(CancellationToken.None);

        Assert.Equal((13, 16), (result.FromVersion, result.ToVersion));
        Assert.Equal([14, 15, 16], result.Applied);
        Assert.NotNull(result.BackupPath);   // copia previa a migrar
        Assert.True(File.Exists(result.BackupPath));
        await using var d = await fresh.OpenAsync();
        Assert.Equal(before, await SnapshotAsync(d));   // los 5, idénticos: ids, orden, tipos, títulos, referencias, notas y el flag de faltante
        Assert.Equal(1L, await d.ExecuteScalarAsync<long>("SELECT IsMissing FROM PlaylistItems WHERE SequenceIndex = 2"));
        Assert.Equal("C:\\fondos\\a.mp4", await d.ExecuteScalarAsync<string>("SELECT BackgroundPath FROM Songs WHERE Title = 'Canción sintética A'"));   // el fondo por ruta no se toca
        Assert.Null(await d.ExecuteScalarAsync<long?>("SELECT BackgroundMediaId FROM Songs WHERE Title = 'Canción sintética A'"));
        Assert.Empty(await d.QueryAsync("PRAGMA foreign_key_check"));
        Assert.Equal("ok", await d.ExecuteScalarAsync<string>("PRAGMA integrity_check"));
        Assert.Empty((await fresh.Initializer.InitializeAsync(CancellationToken.None)).Applied);   // idempotente

        // Ya con la 14: un elemento de medio se crea, queda faltante al borrar el medio y no se puede desvincular a mano.
        var media = await d.ExecuteScalarAsync<long>(
            "INSERT INTO MediaItems (Kind, Name, OriginalFileName, Ext, Bytes, Sha256, CreatedAt, UpdatedAt) VALUES ('VIDEO', 'Video sintético', 'v.mp4', '.mp4', 10, @sha, '2026-11-29T00:00:00.000Z', '2026-11-29T00:00:00.000Z'); SELECT last_insert_rowid();",
            new { sha = new string('a', 64) });
        await d.ExecuteAsync("INSERT INTO PlaylistItems (PlaylistId, SequenceIndex, ItemType, Title, MediaId, MediaStartMode, MediaOnEnd) VALUES (@list, 5, 'MEDIA', 'Video sintético', @media, 'PLAY', 'NEXT')", new { list, media });
        Assert.Equal(0L, await d.ExecuteScalarAsync<long>("SELECT IsMissing FROM PlaylistItems WHERE ItemType = 'MEDIA'"));
        await Assert.ThrowsAsync<SqliteException>(() => d.ExecuteAsync("INSERT INTO PlaylistItems (PlaylistId, SequenceIndex, ItemType, Title, MediaStartMode, MediaOnEnd) VALUES (@list, 6, 'MEDIA', 'x', 'PLAY', 'BACK')", new { list }));   // nace sin medio: no
        await Assert.ThrowsAsync<SqliteException>(() => d.ExecuteAsync("UPDATE PlaylistItems SET MediaId = NULL WHERE ItemType = 'MEDIA'"));
        await d.ExecuteAsync("DELETE FROM MediaItems WHERE Id = @media", new { media });
        Assert.Equal((1L, "Video sintético"), (await d.ExecuteScalarAsync<long>("SELECT IsMissing FROM PlaylistItems WHERE ItemType = 'MEDIA'"), await d.ExecuteScalarAsync<string>("SELECT Title FROM PlaylistItems WHERE ItemType = 'MEDIA'")));
    }

    private static async Task<List<string>> SnapshotAsync(SqliteConnection c) =>
        [.. (await c.QueryAsync("SELECT Id, PlaylistId, SequenceIndex, ItemType, Title, SongId, PresentationId, BookNumber, Chapter, VerseStart, VerseEnd, BibleAbbreviation, Note, ClearOnActivate, IsMissing FROM PlaylistItems ORDER BY Id"))
            .Select(r => string.Join("|", ((IDictionary<string, object>)r).Select(kv => $"{kv.Key}={kv.Value}")))];
}
