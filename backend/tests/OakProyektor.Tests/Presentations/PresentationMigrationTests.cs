using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.Data;
using OakProyektor.Data.Backups;
using OakProyektor.Data.Migrations;
using OakProyektor.Tests.Data;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// Migración 15 (presentaciones, docs/DISENO_PRESENTACIONES.md §4). Reconstruye <c>MediaItems</c> y <c>Presentations</c> y suelta y recrea los dos triggers de <c>PlaylistItems</c>. Aquí se comprueba, sobre una
/// base en la versión 14 con datos de TODOS los módulos (Biblia e historial, canciones con secciones y arreglos, listas con los cinco tipos de elemento incluidos faltantes, biblioteca de medios con carpeta, estado
/// faltante y fondo de canción, alertas y una presentación anterior), que NO se pierde ni se altera ninguna fila, que los triggers e índices quedan IDÉNTICOS a los de la 14, que las claves foráneas siguen
/// conectadas a las tablas reconstruidas, que el respaldo previo se crea con el contenido exacto de antes y que se puede restaurar y volver a migrar. Todo con datos sintéticos.
/// </summary>
public sealed class PresentationMigrationTests : IDisposable
{
    private readonly TestDatabase _db = new();
    public void Dispose() => _db.Dispose();

    private static readonly IReadOnlyList<Migration> Embedded = Migration.LoadEmbedded(typeof(DatabaseInitializer).Assembly);
    private static readonly string Sha1 = new('1', 64), Sha2 = new('2', 64), Sha3 = new('3', 64), Sha4 = new('4', 64);

    // ───────────── una base v14 con datos de todos los módulos ─────────────

    private sealed record Seeded(long SongKept, long SongDeleted, long SongWithBackground, long MediaVideo, long MediaImageMissing, long Presentation, long Playlist);

    private async Task<Seeded> SeedVersion14Async()
    {
        await using var c = await _db.OpenAsync();
        await new MigrationRunner([.. Embedded.Take(14)], _db.Options, NullLogger<MigrationRunner>.Instance).RunAsync(c, CancellationToken.None);
        Assert.Equal(14L, await c.ExecuteScalarAsync<long>("PRAGMA user_version"));
        async Task<long> Insert(string sql, object? p = null) => await c.ExecuteScalarAsync<long>(sql + "; SELECT last_insert_rowid();", p);

        // Biblia e historial de citas (con su tramo).
        await TestDatabase.InsertVerseAsync(c, "versículo sintético de prueba");
        var cite = await Insert("INSERT INTO CitationHistory (BibleAbbreviation, BookNumber, Chapter, VerseStart, VerseEnd, Label) VALUES ('TST', 1, 1, 1, 2, 'Libro uno 1:1-2')");
        await c.ExecuteAsync("INSERT INTO CitationHistorySegments (HistoryId, Position, StartChapter, StartVerse, EndChapter, EndVerse) VALUES (@h, 0, 1, 1, 1, 2)", new { h = cite });

        // Canciones: secciones, arreglo, revisión y un fondo de la biblioteca.
        var kept = await Insert("INSERT INTO Songs (Title, Author) VALUES ('Canción sintética A', 'Autora Ficticia')");
        var deleted = await Insert("INSERT INTO Songs (Title) VALUES ('Canción sintética B')");
        var withBackground = await Insert("INSERT INTO Songs (Title) VALUES ('Canción sintética C')");
        var section = await Insert("INSERT INTO SongSections (SongId, Position, Kind, Label, Text) VALUES (@s, 0, 'verse', 'Verso 1', 'Letra inventada uno')", new { s = kept });
        await c.ExecuteAsync("INSERT INTO SongSections (SongId, Position, Kind, Label, Text) VALUES (@s, 1, 'chorus', 'Coro', 'Letra inventada coro')", new { s = kept });
        var arr = await Insert("INSERT INTO SongArrangements (SongId, Name, IsDefault) VALUES (@s, 'Principal', 1)", new { s = kept });
        await c.ExecuteAsync("INSERT INTO SongArrangementItems (ArrangementId, Position, SectionId) VALUES (@a, 0, @x)", new { a = arr, x = section });
        await c.ExecuteAsync("INSERT INTO SongRevisions (SongId, Reason, Snapshot) VALUES (@s, 'save', '{}')", new { s = kept });

        // Biblioteca de medios: una carpeta, un video con miniatura, un audio, una imagen cuyo archivo desapareció y otro medio que se borrará.
        var folder = await Insert("INSERT INTO MediaFolders (Name, NameKey, CreatedAt) VALUES ('Fondos', 'fondos', '2026-11-01T10:00:00Z')");
        const string media = "INSERT INTO MediaItems (Kind, Name, FolderId, OriginalFileName, Ext, Bytes, Sha256, DurationMs, Width, Height, Container, VideoCodec, AudioCodec, HasAudio, Status, StatusCode, HasThumbnail, Revision, CreatedAt, UpdatedAt) " +
                             "VALUES (@k, @n, @f, @o, @e, @b, @h, @d, @w, @ht, @ct, @vc, @ac, @ha, @st, @sc, @th, @rv, '2026-11-02T10:00:00Z', '2026-11-03T10:00:00Z')";
        var video = await Insert(media, new { k = "VIDEO", n = "Video sintético", f = (long?)folder, o = "v.mp4", e = ".mp4", b = 1000L, h = Sha1, d = (long?)5000, w = (int?)1920, ht = (int?)1080, ct = "mp4", vc = "avc1", ac = "mp4a", ha = 1, st = "OK", sc = (string?)null, th = 1, rv = 3 });
        var audio = await Insert(media, new { k = "AUDIO", n = "Pista sintética", f = (long?)null, o = "a.mp3", e = ".mp3", b = 500L, h = Sha2, d = (long?)90000, w = (int?)null, ht = (int?)null, ct = "mp3", vc = (string?)null, ac = "mp3", ha = 1, st = "OK", sc = (string?)null, th = 0, rv = 1 });
        var imageMissing = await Insert(media, new { k = "IMAGE", n = "Imagen sintética", f = (long?)folder, o = "i.png", e = ".png", b = 200L, h = Sha3, d = (long?)null, w = (int?)800, ht = (int?)600, ct = (string?)null, vc = (string?)null, ac = (string?)null, ha = 0, st = "MISSING", sc = "media.missingFile", th = 0, rv = 2 });
        var toDelete = await Insert(media, new { k = "VIDEO", n = "Video que se borra", f = (long?)null, o = "x.mp4", e = ".mp4", b = 100L, h = Sha4, d = (long?)1000, w = (int?)640, ht = (int?)360, ct = "mp4", vc = "avc1", ac = (string?)null, ha = 0, st = "PENDING", sc = (string?)null, th = 0, rv = 1 });
        await c.ExecuteAsync("UPDATE Songs SET BackgroundMediaId = @m WHERE Id = @s", new { m = video, s = withBackground });

        // Alertas (fijada y reciente) y una presentación anterior (de las que nadie crea todavía) con dos diapositivas.
        await c.ExecuteAsync("INSERT INTO Alerts (Text, TextKey, Pinned, UseCount, LastUsedAt, CreatedAt, UpdatedAt) VALUES ('Aviso fijado', 'aviso fijado', 1, 4, '2026-11-20T10:00:00Z', '2026-11-01T10:00:00Z', '2026-11-20T10:00:00Z'), ('Aviso reciente', 'aviso reciente', 0, 1, '2026-11-22T10:00:00Z', '2026-11-22T10:00:00Z', '2026-11-22T10:00:00Z')");
        var presentation = await Insert("INSERT INTO Presentations (Title, SourceType) VALUES ('Presentación sintética', 'CUSTOM')");
        var presentationDeleted = await Insert("INSERT INTO Presentations (Title, SourceType) VALUES ('Presentación que se borra', 'PPTX')");
        await c.ExecuteAsync("INSERT INTO PresentationSlides (PresentationId, SlideIndex, ImagePath, ContentJson) VALUES (@p, 0, 'a.png', '{\"x\":1}'), (@p, 1, NULL, '{}')", new { p = presentation });

        // Una lista con los CINCO tipos de elemento (canción repetida, pasaje, nota, presentación, medio) y faltantes de canción, presentación y medio.
        var playlist = await Insert("INSERT INTO Playlists (Name, ServiceDate) VALUES ('Domingo sintético', '2026-11-29')");
        await Insert("INSERT INTO Playlists (Name, ServiceDate) VALUES ('Plantilla vacía', NULL)");
        const string item = "INSERT INTO PlaylistItems (PlaylistId, SequenceIndex, ItemType, Title, SongId, PresentationId, BookNumber, Chapter, VerseStart, VerseEnd, BibleAbbreviation, Note, MediaId, MediaStartMode, MediaOnEnd, MediaLoop) " +
                            "VALUES (@p, @i, @t, @title, @s, @pr, @b, @c, @v, @e, @a, @note, @m, @sm, @oe, @lp)";
        async Task Add(int i, string type, string title, long? s = null, long? pr = null, int? b = null, int? ch = null, int? v = null, int? e = null, string? a = null, string? note = null, long? m = null, string? sm = null, string? oe = null, int lp = 0) =>
            await c.ExecuteAsync(item, new { p = playlist, i, t = type, title, s, pr, b, c = ch, v, e, a, note, m, sm, oe, lp });
        await Add(0, "SONG", "Canción sintética A", s: kept);
        await Add(1, "SONG", "Canción sintética A", s: kept);                                   // la misma canción dos veces
        await Add(2, "SONG", "Canción sintética B", s: deleted);                                // se borrará: faltante
        await Add(3, "PASSAGE", "Libro 1 1:1-2", b: 1, ch: 1, v: 1, e: 2, a: "TST");
        await Add(4, "NOTE", "Ofrendas", note: "Pasan los diáconos");
        await Add(5, "PRESENTATION", "Presentación sintética", pr: presentation);
        await Add(6, "PRESENTATION", "Presentación que se borra", pr: presentationDeleted);     // se borrará: faltante
        await Add(7, "MEDIA", "Video sintético", m: video, sm: "PLAY", oe: "BACK");
        await Add(8, "MEDIA", "Pista sintética", m: audio, sm: "READY", oe: "NEXT", lp: 1);
        await Add(9, "MEDIA", "Video que se borra", m: toDelete, sm: "PLAY", oe: "STAY");       // se borrará: faltante

        await c.ExecuteAsync("DELETE FROM Songs WHERE Id = @id", new { id = deleted });
        await c.ExecuteAsync("DELETE FROM Presentations WHERE Id = @id", new { id = presentationDeleted });
        await c.ExecuteAsync("DELETE FROM MediaItems WHERE Id = @id", new { id = toDelete });
        Assert.Equal(3L, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM PlaylistItems WHERE IsMissing = 1"));
        return new Seeded(kept, deleted, withBackground, video, imageMissing, presentation, playlist);
    }

    // ───────────── volcado de TODAS las tablas ─────────────

    private sealed record TableColumns(string Table, IReadOnlyList<string> Columns);

    /// <summary>Las tablas reales (no virtuales, ni las auxiliares del FTS, ni <c>sqlite_*</c>) con sus columnas, generadas incluidas.</summary>
    private static async Task<List<TableColumns>> TablesAsync(SqliteConnection c)
    {
        var names = (await c.QueryAsync<string>("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND sql NOT LIKE 'CREATE VIRTUAL%' ORDER BY name")).ToList();
        var virtualNames = (await c.QueryAsync<string>("SELECT name FROM sqlite_master WHERE type = 'table' AND sql LIKE 'CREATE VIRTUAL%'")).ToList();
        var shadows = new[] { "_data", "_idx", "_content", "_docsize", "_config" };
        var result = new List<TableColumns>();
        foreach (var name in names)
        {
            if (virtualNames.Any(v => shadows.Any(s => name == v + s))) continue;   // tablas internas del FTS5
            var cols = (await c.QueryAsync<(long Cid, string Name, string Type, long NotNull, string? Default, long Pk, long Hidden)>($"PRAGMA table_xinfo(\"{name}\")"))
                .Where(x => x.Hidden is 0 or 2 or 3).Select(x => x.Name).ToList();   // 0 = normal, 2/3 = generada
            result.Add(new TableColumns(name, cols));
        }
        return result;
    }

    /// <summary>Todas las filas de cada tabla (solo las columnas indicadas), ordenadas, como texto.</summary>
    private static async Task<Dictionary<string, List<string>>> DumpAsync(SqliteConnection c, IReadOnlyList<TableColumns> tables)
    {
        var dump = new Dictionary<string, List<string>>();
        foreach (var t in tables)
        {
            await using var cmd = c.CreateCommand();
            var select = string.Join(", ", t.Columns.Select(x => $"\"{x}\""));
            var order = string.Join(", ", Enumerable.Range(1, t.Columns.Count));   // por posición de columna: hay tablas sin rowid
            cmd.CommandText = $"SELECT {select} FROM \"{t.Table}\" ORDER BY {order}";
            var rows = new List<string>();
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                rows.Add(string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "∅" : r.GetValue(i) is byte[] b ? Convert.ToHexString(b) : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))));
            dump[t.Table] = rows;
        }
        return dump;
    }

    private static async Task<List<string>> SchemaObjectsAsync(SqliteConnection c, string type) =>
        [.. (await c.QueryAsync<(string Name, string Table, string? Sql)>("SELECT name, tbl_name, sql FROM sqlite_master WHERE type = @type AND sql IS NOT NULL ORDER BY name", new { type }))
            .Select(x => $"{x.Name}@{x.Table}: {x.Sql}")];

    private static void AssertSameRows(Dictionary<string, List<string>> before, Dictionary<string, List<string>> after, string where)
    {
        Assert.Equal(before.Keys.OrderBy(k => k), after.Keys.OrderBy(k => k));
        foreach (var (table, rows) in before) Assert.True(rows.SequenceEqual(after[table]), $"{where}: la tabla {table} cambió ({rows.Count} filas antes, {after[table].Count} después)");
    }

    // ───────────── la migración ─────────────

    [Fact]
    public async Task No_row_of_any_module_is_lost_or_changed_and_the_triggers_and_indexes_stay_identical()
    {
        await SeedVersion14Async();
        List<TableColumns> tables; Dictionary<string, List<string>> before; List<string> triggersBefore, indexesBefore;
        await using (var c = await _db.OpenAsync())
        {
            tables = await TablesAsync(c);
            before = await DumpAsync(c, tables);
            triggersBefore = await SchemaObjectsAsync(c, "trigger");
            indexesBefore = await SchemaObjectsAsync(c, "index");
        }
        Assert.Contains(tables, t => t.Table == "PlaylistItems" && t.Columns.Contains("IsMissing"));   // la columna generada también se compara
        Assert.True(before.Values.Sum(v => v.Count) > 40, "la base de partida debe tener datos de verdad");
        foreach (var table in new[] { "Bibles", "Verses", "CitationHistory", "CitationHistorySegments", "Songs", "SongSections", "SongArrangements", "SongRevisions", "Playlists", "PlaylistItems", "MediaFolders", "MediaItems", "Alerts", "Presentations", "PresentationSlides" })
            Assert.NotEmpty(before[table]);

        var result = await _db.Initializer.InitializeAsync(CancellationToken.None);

        Assert.Equal((14, 16), (result.FromVersion, result.ToVersion));   // la 16 (bucle del fondo de canción) se aplica a continuación
        Assert.Equal([15, 16], result.Applied);
        Assert.NotNull(result.BackupPath);
        await using var d = await _db.OpenAsync();
        var after = await DumpAsync(d, tables);                    // las MISMAS columnas de antes, en TODAS las tablas
        AssertSameRows(before, after, "migración 14→15");

        // Los triggers (los dos de PlaylistItems y todos los demás) son IDÉNTICOS, texto incluido; los índices de antes siguen con el mismo texto.
        Assert.Equal(triggersBefore, await SchemaObjectsAsync(d, "trigger"));
        var indexesAfter = await SchemaObjectsAsync(d, "index");
        foreach (var index in indexesBefore.Where(i => !i.StartsWith("IX_Presentations_", StringComparison.Ordinal))) Assert.Contains(index, indexesAfter);
        Assert.Contains(indexesAfter, i => i.StartsWith("IX_Presentations_SourceSha256@Presentations", StringComparison.Ordinal));
        Assert.Contains(indexesAfter, i => i.StartsWith("IX_PresentationSlides_Unique@PresentationSlides", StringComparison.Ordinal));
        Assert.Contains(indexesAfter, i => i.StartsWith("IX_MediaItems_Source@MediaItems", StringComparison.Ordinal));

        Assert.Empty(await d.QueryAsync("PRAGMA foreign_key_check"));
        Assert.Equal(1L, await d.ExecuteScalarAsync<long>("PRAGMA foreign_keys"));
        Assert.Equal(16L, await d.ExecuteScalarAsync<long>("PRAGMA user_version"));
        Assert.Equal("ok", await d.ExecuteScalarAsync<string>("PRAGMA integrity_check"));
        await using (var fts = d.CreateCommand()) { fts.CommandText = "INSERT INTO VersesFts(VersesFts, rank) VALUES('integrity-check', 1)"; await fts.ExecuteNonQueryAsync(); }   // el FTS de versículos sigue íntegro
    }

    [Fact]
    public async Task The_new_columns_start_with_their_defaults_and_the_rebuilt_tables_keep_every_foreign_key_wired()
    {
        var seeded = await SeedVersion14Async();
        await _db.Initializer.InitializeAsync(CancellationToken.None);
        await using var d = await _db.OpenAsync();

        Assert.Equal(0L, await d.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM MediaItems WHERE Source <> 'IMPORT'"));         // todo lo existente es «importado por el operador»
        var presentation = await d.QuerySingleAsync<(string Title, string SourceType, long SlideCount, long Skipped, long LongSide, long Revision, long? SourceMediaId, string? Sha)>(
            "SELECT Title, SourceType, SlideCount, SkippedHidden, LongSidePx, Revision, SourceMediaId, SourceSha256 FROM Presentations WHERE Id = @id", new { id = seeded.Presentation });
        Assert.Equal(("Presentación sintética", "CUSTOM", 0L, 0L, 1920L, 1L, (long?)null, (string?)null), presentation);
        Assert.Equal(2L, await d.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM PresentationSlides WHERE MediaId IS NULL AND PresentationId = @id", new { id = seeded.Presentation }));
        Assert.Equal(("a.png", "{\"x\":1}"), await d.QuerySingleAsync<(string, string)>("SELECT ImagePath, ContentJson FROM PresentationSlides WHERE SlideIndex = 0"));   // lo viejo no se toca

        // Las claves foráneas apuntan a las tablas reconstruidas POR NOMBRE.
        async Task<List<string>> Fks(string table) => [.. (await d.QueryAsync<(long Id, long Seq, string Table, string From, string To, string OnUpdate, string OnDelete, string Match)>($"PRAGMA foreign_key_list(\"{table}\")")).Select(f => $"{f.From}->{f.Table}.{f.To} {f.OnDelete}")];
        Assert.Contains("MediaId->MediaItems.Id SET NULL", await Fks("PlaylistItems"));
        Assert.Contains("PresentationId->Presentations.Id SET NULL", await Fks("PlaylistItems"));
        Assert.Contains("BackgroundMediaId->MediaItems.Id SET NULL", await Fks("Songs"));
        Assert.Contains("MediaId->MediaItems.Id SET NULL", await Fks("PresentationSlides"));
        Assert.Contains("PresentationId->Presentations.Id CASCADE", await Fks("PresentationSlides"));
        Assert.Contains("SourceMediaId->MediaItems.Id SET NULL", await Fks("Presentations"));
        Assert.Contains("FolderId->MediaFolders.Id SET NULL", await Fks("MediaItems"));

        // Borrar un medio sigue dejando «faltante» al elemento de lista, sin fondo a la canción y sin imagen a la diapositiva.
        await d.ExecuteAsync("UPDATE PresentationSlides SET MediaId = @m WHERE SlideIndex = 1", new { m = seeded.MediaVideo });
        await d.ExecuteAsync("DELETE FROM MediaItems WHERE Id = @m", new { m = seeded.MediaVideo });
        Assert.Equal(1L, await d.ExecuteScalarAsync<long>("SELECT IsMissing FROM PlaylistItems WHERE Title = 'Video sintético'"));
        Assert.Null(await d.ExecuteScalarAsync<long?>("SELECT BackgroundMediaId FROM Songs WHERE Id = @s", new { s = seeded.SongWithBackground }));
        Assert.Null(await d.ExecuteScalarAsync<long?>("SELECT MediaId FROM PresentationSlides WHERE SlideIndex = 1"));
        // Borrar la presentación se lleva sus diapositivas y deja «faltante» su elemento.
        await d.ExecuteAsync("DELETE FROM Presentations WHERE Id = @p", new { p = seeded.Presentation });
        Assert.Equal(0L, await d.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM PresentationSlides"));
        Assert.Equal(1L, await d.ExecuteScalarAsync<long>("SELECT IsMissing FROM PlaylistItems WHERE Title = 'Presentación sintética'"));
        Assert.Empty(await d.QueryAsync("PRAGMA foreign_key_check"));
    }

    [Fact]
    public async Task The_new_schema_accepts_pdf_ppt_and_documents_and_every_guarantee_of_the_old_one_still_holds()
    {
        var seeded = await SeedVersion14Async();
        await _db.Initializer.InitializeAsync(CancellationToken.None);
        await using var d = await _db.OpenAsync();
        async Task Rejects(string sql, object? p = null) => await Assert.ThrowsAsync<SqliteException>(async () => await d.ExecuteAsync(sql, p));
        const string media = "INSERT INTO MediaItems (Kind, Name, OriginalFileName, Ext, Bytes, Sha256, Source, CreatedAt, UpdatedAt) VALUES (@k, 'x', 'f', '.x', 9, @h, @s, '2026-01-01', '2026-01-01')";

        // Nuevo: el original (DOCUMENT) y la diapositiva (IMAGE) como filas ocultas; las presentaciones PDF y PPT con su original.
        await d.ExecuteAsync(media, new { k = "DOCUMENT", h = new string('a', 64), s = "PRESENTATION" });
        await d.ExecuteAsync(media, new { k = "IMAGE", h = new string('b', 64), s = "PRESENTATION" });
        var original = await d.ExecuteScalarAsync<long>("SELECT Id FROM MediaItems WHERE Kind = 'DOCUMENT'");
        await d.ExecuteAsync("INSERT INTO Presentations (Title, SourceType, SourceMediaId, SourceSha256, SlideCount) VALUES ('Desde PDF', 'PDF', @o, @h, 2), ('Desde PPT', 'PPT', NULL, NULL, 0)", new { o = original, h = new string('a', 64) });
        Assert.Equal(2L, await d.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Presentations WHERE SourceType IN ('PDF', 'PPT')"));

        // Sigue rechazado lo que ya se rechazaba (y lo nuevo mal formado).
        await Rejects(media, new { k = "VIDEO", h = Sha1, s = "IMPORT" });                                     // Sha256 sigue siendo ÚNICO
        await Rejects(media, new { k = "OTRO", h = new string('c', 64), s = "IMPORT" });                       // tipo desconocido
        await Rejects(media, new { k = "IMAGE", h = new string('d', 64), s = "OTRO" });                        // origen desconocido
        await Rejects("INSERT INTO Presentations (Title, SourceType) VALUES ('mala', 'ODP')");
        await Rejects("INSERT INTO Presentations (Title, SourceType, SourceSha256) VALUES ('mala', 'PDF', 'corto')");
        await Rejects("INSERT INTO Presentations (Title, SourceType, SourceSha256) VALUES ('otra', 'PDF', @h)", new { h = new string('a', 64) });   // el mismo original no se importa dos veces
        await Rejects("INSERT INTO PresentationSlides (PresentationId, SlideIndex) VALUES (@p, 0)", new { p = seeded.Presentation });              // (presentación, posición) único
        await Rejects("INSERT INTO PresentationSlides (PresentationId, SlideIndex, MediaId) VALUES (@p, 5, 987654)", new { p = seeded.Presentation }); // la clave foránea se aplica
        // Los triggers de PlaylistItems siguen vigentes y funcionando.
        await Rejects("INSERT INTO PlaylistItems (PlaylistId, SequenceIndex, ItemType, Title) VALUES (@p, 20, 'PRESENTATION', 'sin presentación')", new { p = seeded.Playlist });
        await Rejects("INSERT INTO PlaylistItems (PlaylistId, SequenceIndex, ItemType, Title, MediaStartMode, MediaOnEnd) VALUES (@p, 20, 'MEDIA', 'sin medio', 'PLAY', 'BACK')", new { p = seeded.Playlist });
        await Rejects("INSERT INTO PlaylistItems (PlaylistId, SequenceIndex, ItemType, Title) VALUES (@p, 20, 'SONG', 'sin canción')", new { p = seeded.Playlist });
        await Rejects("UPDATE PlaylistItems SET PresentationId = NULL WHERE ItemType = 'PRESENTATION' AND PresentationId IS NOT NULL");         // desvincular a mano
        await Rejects("UPDATE PlaylistItems SET MediaId = NULL WHERE ItemType = 'MEDIA' AND MediaId IS NOT NULL AND MediaId IN (SELECT Id FROM MediaItems)");
        await Rejects("UPDATE PlaylistItems SET SongId = NULL WHERE SequenceIndex = 0");
        // Y los nuevos elementos válidos entran.
        await d.ExecuteAsync("INSERT INTO PlaylistItems (PlaylistId, SequenceIndex, ItemType, Title, PresentationId) VALUES (@p, 21, 'PRESENTATION', 'otra', @pr)", new { p = seeded.Playlist, pr = seeded.Presentation });
    }

    [Fact]
    public async Task The_migration_is_applied_once_and_a_second_start_changes_nothing()
    {
        await SeedVersion14Async();
        var first = await _db.Initializer.InitializeAsync(CancellationToken.None);
        List<TableColumns> tables; Dictionary<string, List<string>> afterFirst;
        await using (var c = await _db.OpenAsync()) { tables = await TablesAsync(c); afterFirst = await DumpAsync(c, tables); }
        var second = await _db.Initializer.InitializeAsync(CancellationToken.None);
        Assert.Equal([15, 16], first.Applied);
        Assert.Empty(second.Applied);
        Assert.Null(second.BackupPath);   // sin migración pendiente no hay copia
        await using var d = await _db.OpenAsync();
        AssertSameRows(afterFirst, await DumpAsync(d, tables), "segundo arranque");
    }

    [Fact]
    public async Task A_database_with_no_data_migrates_cleanly()
    {
        await using (var c = await _db.OpenAsync())
            await new MigrationRunner([.. Embedded.Take(14)], _db.Options, NullLogger<MigrationRunner>.Instance).RunAsync(c, CancellationToken.None);
        var result = await _db.Initializer.InitializeAsync(CancellationToken.None);
        Assert.Equal([15, 16], result.Applied);
        await using var d = await _db.OpenAsync();
        Assert.Equal(0L, await d.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Presentations"));
        Assert.Empty(await d.QueryAsync("PRAGMA foreign_key_check"));
    }

    // ───────────── el respaldo previo a la migración ─────────────

    [Fact]
    public async Task The_automatic_backup_before_the_migration_is_created_holds_exactly_the_old_data_and_can_be_restored_and_migrated_again()
    {
        await SeedVersion14Async();
        List<TableColumns> tables; Dictionary<string, List<string>> before;
        await using (var c = await _db.OpenAsync()) { tables = await TablesAsync(c); before = await DumpAsync(c, tables); }

        var result = await _db.Initializer.InitializeAsync(CancellationToken.None);

        // 1) La copia existe, con el nombre de «antes de una migración» desde la versión 14, y es una base sana y completa de la versión 14.
        var backup = result.BackupPath!;
        Assert.True(File.Exists(backup));
        Assert.Matches(@"^oak-proyektor\.v14\.\d+.*\.db$", Path.GetFileName(backup));
        Assert.Equal(_db.Options.BackupDirectory, Path.GetDirectoryName(backup));
        var verification = await new SqliteBackupVerifier().VerifyAsync(backup, CancellationToken.None);
        Assert.True(verification.Ok, verification.Detail);
        Assert.Equal(14, verification.SchemaVersion);
        await using (var b = await SqliteConnectionFactory.OpenFileReadOnlyAsync(backup, CancellationToken.None))
            AssertSameRows(before, await DumpAsync(b, tables), "copia previa");        // idéntica a la base de antes de migrar, tabla por tabla

        // 2) Se puede restaurar: la base vuelve a ser la 14 con TODO su contenido, y la 15 recién migrada queda guardada aparte.
        SqliteConnection.ClearAllPools();
        var restored = await new DatabaseRestorer(_db.Options).RestoreAsync(backup, CancellationToken.None);
        Assert.NotNull(restored.PreviousSavedAs);
        await using (var r = await SqliteConnectionFactory.OpenFileReadOnlyAsync(_db.Options.DatabasePath, CancellationToken.None))
        {
            Assert.Equal(14L, await r.ExecuteScalarAsync<long>("PRAGMA user_version"));
            AssertSameRows(before, await DumpAsync(r, tables), "base restaurada");
        }
        await using (var saved = await SqliteConnectionFactory.OpenFileReadOnlyAsync(restored.PreviousSavedAs!, CancellationToken.None))
            Assert.Equal(16L, await saved.ExecuteScalarAsync<long>("PRAGMA user_version"));   // lo migrado no se perdió: está en el before-restore

        // 3) Y la aplicación puede volver a migrarla con normalidad, con el mismo resultado.
        SqliteConnection.ClearAllPools();
        var again = await _db.Initializer.InitializeAsync(CancellationToken.None);
        Assert.Equal((14, 16), (again.FromVersion, again.ToVersion));
        await using var d = await _db.OpenAsync();
        AssertSameRows(before, await DumpAsync(d, tables), "re-migrada");
        Assert.Empty(await d.QueryAsync("PRAGMA foreign_key_check"));
    }
}
