using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.Core.Media;
using OakProyektor.Core.Presentations;
using OakProyektor.Data.Media;

namespace OakProyektor.Data.Presentations;

public interface IPresentationRepository
{
    Task<PresentationListResult> ListAsync(string? text, int limit, CancellationToken ct);
    Task<PresentationDetail?> GetAsync(long id, CancellationToken ct);
    /// <summary>La presentación cuyo ORIGINAL tiene este SHA-256 (la misma importada otra vez), o nula.</summary>
    Task<PresentationSummary?> FindBySourceShaAsync(string sha256, CancellationToken ct);
    /// <summary>Presentaciones con el mismo nombre de archivo original o el mismo título (sin distinguir mayúsculas): candidatas a «versión nueva».</summary>
    Task<IReadOnlyList<PresentationSummary>> FindSimilarAsync(string originalFileName, string title, CancellationToken ct);
    /// <summary>Alta en UNA transacción: el original, las imágenes (las que ya existían por contenido se reutilizan), la presentación y sus diapositivas.</summary>
    Task<PresentationSaveResult> CreateAsync(PresentationImport import, CancellationToken ct);
    /// <summary>Reemplaza el contenido (original, diapositivas) CONSERVANDO el Id (los elementos de las listas siguen apuntando a ella) y sube la revisión. El título se conserva.</summary>
    Task<PresentationSaveResult> ReplaceAsync(long id, int expectedRevision, PresentationImport import, CancellationToken ct);
    Task<PresentationSummary> RenameAsync(long id, int expectedRevision, string title, CancellationToken ct);
    /// <summary>Borra la presentación y sus diapositivas; los elementos de las listas que la usaban quedan «faltantes» (se cuentan). NO borra imágenes ni original: eso lo hace <see cref="CollectUnreferencedAsync"/>.</summary>
    Task<PresentationDeleteResult> DeleteAsync(long id, int expectedRevision, CancellationToken ct);
    /// <summary>Cuántos elementos de listas usan esta presentación.</summary>
    Task<int> CountListItemsAsync(long id, CancellationToken ct);
    /// <summary>Las listas donde está la presentación (id, nombre y fecha; nunca contenido): para avisar ANTES de borrarla.</summary>
    Task<IReadOnlyList<OakProyektor.Core.Playlists.PlaylistRef>> ListsUsingAsync(long id, CancellationToken ct);
    /// <summary>Marca la miniatura de imágenes de presentación (las genera el hijo de conversión; la biblioteca de medios no deja tocarlas).</summary>
    Task SetThumbnailsAsync(IReadOnlyCollection<long> mediaIds, CancellationToken ct);
    /// <summary>
    /// Borra las filas ocultas que NINGUNA presentación usa (ni como imagen de diapositiva ni como original), salvo las de <paramref name="protectedSha256"/> (lo que la salida está mostrando o precargando).
    /// Devuelve lo borrado para que el llamador borre los archivos. Una fila de la biblioteca (<c>Source = 'IMPORT'</c>) JAMÁS se toca.
    /// </summary>
    Task<IReadOnlyList<CollectedMediaRow>> CollectUnreferencedAsync(IReadOnlySet<string> protectedSha256, CancellationToken ct);
}

public sealed record PresentationRepositoryOptions
{
    /// <summary>Cuánto espera cada comando de escritura a que otro escritor suelte el bloqueo (segundos). Pasado ese tiempo: <c>presentation.busy</c> y no se cambia nada.</summary>
    public int WriteTimeoutSeconds { get; init; } = 10;
}

/// <summary>
/// Repositorio de presentaciones. Mismas reglas que listas, canciones, alertas y medios: conexiones de la fábrica con <c>OpenWhenReadyAsync</c>; cada escritura es UNA transacción DIFERIDA cuya PRIMERA sentencia es
/// una escritura (toma el bloqueo ya, con el tiempo del comando acotado); lecturas con columnas calculadas con ADO a mano; los registros llevan SOLO ids y conteos (nunca títulos ni nombres de archivo).
/// Las imágenes y el original son filas de <c>MediaItems</c> con <c>Source = 'PRESENTATION'</c> (ocultas en la biblioteca); sus archivos los mueve el servicio de importación ANTES del alta.
/// </summary>
public sealed class PresentationRepository(
    ISqliteConnectionFactory connections, IDatabaseReadiness readiness, ILogger<PresentationRepository>? logger = null, PresentationRepositoryOptions? options = null, TimeProvider? clock = null) : IPresentationRepository
{
    private readonly ILogger<PresentationRepository> _logger = logger ?? NullLogger<PresentationRepository>.Instance;
    private readonly PresentationRepositoryOptions _options = options ?? new PresentationRepositoryOptions();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private const string SummarySelect =
        """
        SELECT p.Id, p.Title, p.SourceType, p.SourceMediaId, p.SourceSha256, p.OriginalFileName, p.SourceBytes, p.SlideCount, p.SkippedHidden, p.LongSidePx, p.Revision, p.CreatedAt, p.UpdatedAt,
               (SELECT COUNT(*) FROM PresentationSlides s LEFT JOIN MediaItems m ON m.Id = s.MediaId WHERE s.PresentationId = p.Id AND (s.MediaId IS NULL OR m.Status = 'MISSING')),
               CASE WHEN p.SourceType = 'CUSTOM' THEN 0
                    WHEN p.SourceMediaId IS NULL THEN 1
                    ELSE EXISTS (SELECT 1 FROM MediaItems o WHERE o.Id = p.SourceMediaId AND o.Status = 'MISSING') END,
               (SELECT COALESCE(SUM(m.Bytes), 0) FROM MediaItems m WHERE m.Id IN (SELECT MediaId FROM PresentationSlides WHERE PresentationId = p.Id)),
               (SELECT s.MediaId FROM PresentationSlides s WHERE s.PresentationId = p.Id ORDER BY s.SlideIndex LIMIT 1),
               COALESCE((SELECT m.HasThumbnail FROM PresentationSlides s JOIN MediaItems m ON m.Id = s.MediaId WHERE s.PresentationId = p.Id ORDER BY s.SlideIndex LIMIT 1), 0)
        FROM Presentations p
        """;

    // ───────────────────────────── lectura ─────────────────────────────

    public async Task<PresentationListResult> ListAsync(string? text, int limit, CancellationToken ct)
    {
        await using var c = await connections.OpenWhenReadyAsync(readiness, ct).ConfigureAwait(false);
        var max = Math.Clamp(limit, 1, PresentationLimits.MaxListed);
        await using var cmd = c.CreateCommand();
        var where = "";
        if (!string.IsNullOrWhiteSpace(text)) { where = "WHERE p.Title LIKE @text ESCAPE '\\' COLLATE NOCASE"; cmd.Parameters.AddWithValue("@text", "%" + EscapeLike(text.Trim()) + "%"); }
        cmd.CommandText = $"{SummarySelect} {where} ORDER BY p.Title COLLATE NOCASE, p.Id LIMIT @limit";
        cmd.Parameters.AddWithValue("@limit", max + 1);
        var items = new List<PresentationSummary>();
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false)) items.Add(Map(r));
        var total = await c.ExecuteScalarAsync<long>(new CommandDefinition("SELECT COUNT(*) FROM Presentations", cancellationToken: ct)).ConfigureAwait(false);
        return new PresentationListResult([.. items.Take(max)], items.Count > max, (int)total);
    }

    public async Task<PresentationDetail?> GetAsync(long id, CancellationToken ct)
    {
        await using var c = await connections.OpenWhenReadyAsync(readiness, ct).ConfigureAwait(false);
        return await ReadDetailAsync(c, null, id, ct).ConfigureAwait(false);
    }

    public async Task<PresentationSummary?> FindBySourceShaAsync(string sha256, CancellationToken ct)
    {
        await using var c = await connections.OpenWhenReadyAsync(readiness, ct).ConfigureAwait(false);
        return await ReadSummaryAsync(c, null, "p.SourceSha256 = @v", sha256.ToLowerInvariant(), ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PresentationSummary>> FindSimilarAsync(string originalFileName, string title, CancellationToken ct)
    {
        await using var c = await connections.OpenWhenReadyAsync(readiness, ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = $"{SummarySelect} WHERE p.OriginalFileName = @file COLLATE NOCASE OR p.Title = @title COLLATE NOCASE ORDER BY p.Id";
        cmd.Parameters.AddWithValue("@file", originalFileName);
        cmd.Parameters.AddWithValue("@title", MediaRules.NormalizeName(title, PresentationLimits.MaxTitleChars));
        var items = new List<PresentationSummary>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) items.Add(Map(r));
        return items;
    }

    public async Task<int> CountListItemsAsync(long id, CancellationToken ct)
    {
        await using var c = await connections.OpenWhenReadyAsync(readiness, ct).ConfigureAwait(false);
        return (int)await c.ExecuteScalarAsync<long>(new CommandDefinition("SELECT COUNT(*) FROM PlaylistItems WHERE PresentationId = @id", new { id }, cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OakProyektor.Core.Playlists.PlaylistRef>> ListsUsingAsync(long id, CancellationToken ct)
    {
        await using var c = await connections.OpenWhenReadyAsync(readiness, ct).ConfigureAwait(false);
        var rows = await c.QueryAsync<(long Id, string Name, string? ServiceDate)>(new CommandDefinition(
            "SELECT DISTINCT p.Id, p.Name, p.ServiceDate FROM PlaylistItems pi JOIN Playlists p ON p.Id = pi.PlaylistId WHERE pi.PresentationId = @id ORDER BY (p.ServiceDate IS NULL), p.ServiceDate DESC, p.Name COLLATE NOCASE, p.Id",
            new { id }, cancellationToken: ct)).ConfigureAwait(false);
        return [.. rows.Select(r => new OakProyektor.Core.Playlists.PlaylistRef(r.Id, r.Name, r.ServiceDate))];
    }

    // ───────────────────────────── escritura ─────────────────────────────

    public Task<PresentationSaveResult> CreateAsync(PresentationImport import, CancellationToken ct) =>
        WriteAsync(async (c, tx) =>
        {
            var title = Validate(import);
            await LockAsync(c, tx, ct).ConfigureAwait(false);
            await EnsureSourceIsNewAsync(c, tx, import.Original.Sha256, null, ct).ConfigureAwait(false);
            var created = new List<CreatedMediaRow>();
            var now = Stamp();
            var originalId = await EnsureOriginalAsync(c, tx, import.Original, now, created, ct).ConfigureAwait(false);
            var slideIds = await EnsureSlideImagesAsync(c, tx, import.Slides, now, created, ct).ConfigureAwait(false);
            var id = await c.ExecuteScalarAsync<long>(Write(
                """
                INSERT INTO Presentations (Title, SourceType, SourceMediaId, SourceSha256, OriginalFileName, SourceBytes, SlideCount, SkippedHidden, LongSidePx, Revision, CreatedAt, UpdatedAt)
                VALUES (@title, @type, @originalId, @sha, @file, @bytes, @count, @skipped, @longSide, 1, @now, @now);
                SELECT last_insert_rowid();
                """,
                new { title, type = TypeName(import.SourceType), originalId, sha = import.Original.Sha256.ToLowerInvariant(), file = import.Original.OriginalFileName, bytes = import.Original.Bytes,
                      count = import.Slides.Count, skipped = import.SkippedHidden, longSide = import.LongSidePx, now }, tx, ct)).ConfigureAwait(false);
            await InsertSlidesAsync(c, tx, id, slideIds, ct).ConfigureAwait(false);
            _logger.LogInformation("Presentación {PresentationId} creada ({Slides} diapositivas, {NewRows} archivos nuevos)", id, import.Slides.Count, created.Count);
            return new PresentationSaveResult(await ReadSummaryAsync(c, tx, "p.Id = @v", id, ct).ConfigureAwait(false) ?? throw NotFound(), created);
        }, "crear una presentación", ct);

    public Task<PresentationSaveResult> ReplaceAsync(long id, int expectedRevision, PresentationImport import, CancellationToken ct) =>
        WriteAsync(async (c, tx) =>
        {
            Validate(import);
            await LockAsync(c, tx, ct).ConfigureAwait(false);
            await EnsureRevisionAsync(c, tx, id, expectedRevision, ct).ConfigureAwait(false);
            await EnsureSourceIsNewAsync(c, tx, import.Original.Sha256, id, ct).ConfigureAwait(false);
            var created = new List<CreatedMediaRow>();
            var now = Stamp();
            var originalId = await EnsureOriginalAsync(c, tx, import.Original, now, created, ct).ConfigureAwait(false);
            var slideIds = await EnsureSlideImagesAsync(c, tx, import.Slides, now, created, ct).ConfigureAwait(false);
            await c.ExecuteAsync(Write("DELETE FROM PresentationSlides WHERE PresentationId = @id", new { id }, tx, ct)).ConfigureAwait(false);
            await c.ExecuteAsync(Write(
                """
                UPDATE Presentations SET SourceType = @type, SourceMediaId = @originalId, SourceSha256 = @sha, OriginalFileName = @file, SourceBytes = @bytes, SlideCount = @count,
                                         SkippedHidden = @skipped, LongSidePx = @longSide, Revision = Revision + 1, UpdatedAt = @now
                WHERE Id = @id
                """,
                new { type = TypeName(import.SourceType), originalId, sha = import.Original.Sha256.ToLowerInvariant(), file = import.Original.OriginalFileName, bytes = import.Original.Bytes,
                      count = import.Slides.Count, skipped = import.SkippedHidden, longSide = import.LongSidePx, now, id }, tx, ct)).ConfigureAwait(false);
            await InsertSlidesAsync(c, tx, id, slideIds, ct).ConfigureAwait(false);
            _logger.LogInformation("Presentación {PresentationId} actualizada ({Slides} diapositivas, {NewRows} archivos nuevos)", id, import.Slides.Count, created.Count);
            return new PresentationSaveResult(await ReadSummaryAsync(c, tx, "p.Id = @v", id, ct).ConfigureAwait(false) ?? throw NotFound(), created);
        }, "actualizar una presentación", ct);

    public Task<PresentationSummary> RenameAsync(long id, int expectedRevision, string title, CancellationToken ct) =>
        WriteAsync(async (c, tx) =>
        {
            var clean = MediaRules.NormalizeName(title, PresentationLimits.MaxTitleChars);
            await LockAsync(c, tx, ct).ConfigureAwait(false);
            await EnsureRevisionAsync(c, tx, id, expectedRevision, ct).ConfigureAwait(false);
            await c.ExecuteAsync(Write("UPDATE Presentations SET Title = @clean, Revision = Revision + 1, UpdatedAt = @now WHERE Id = @id", new { clean, now = Stamp(), id }, tx, ct)).ConfigureAwait(false);
            return await ReadSummaryAsync(c, tx, "p.Id = @v", id, ct).ConfigureAwait(false) ?? throw NotFound();
        }, "renombrar una presentación", ct);

    public Task<PresentationDeleteResult> DeleteAsync(long id, int expectedRevision, CancellationToken ct) =>
        WriteAsync(async (c, tx) =>
        {
            await LockAsync(c, tx, ct).ConfigureAwait(false);
            var current = await c.ExecuteScalarAsync<long?>(Write("SELECT Revision FROM Presentations WHERE Id = @id", new { id }, tx, ct)).ConfigureAwait(false);
            if (current is null) return new PresentationDeleteResult(false, 0);
            if (current != expectedRevision) throw Conflict();
            var items = (int)await c.ExecuteScalarAsync<long>(Write("SELECT COUNT(*) FROM PlaylistItems WHERE PresentationId = @id", new { id }, tx, ct)).ConfigureAwait(false);
            await c.ExecuteAsync(Write("DELETE FROM Presentations WHERE Id = @id", new { id }, tx, ct)).ConfigureAwait(false);   // sus diapositivas caen en cascada; los elementos de listas pasan a «faltante» (SET NULL)
            _logger.LogInformation("Presentación {PresentationId} borrada ({Items} elementos de listas quedan faltantes)", id, items);
            return new PresentationDeleteResult(true, items);
        }, "borrar una presentación", ct);

    public Task SetThumbnailsAsync(IReadOnlyCollection<long> mediaIds, CancellationToken ct) =>
        WriteAsync(async (c, tx) =>
        {
            await LockAsync(c, tx, ct).ConfigureAwait(false);
            foreach (var mediaId in mediaIds)
                await c.ExecuteAsync(Write("UPDATE MediaItems SET HasThumbnail = 1, Revision = Revision + 1, UpdatedAt = @now WHERE Id = @mediaId AND Source = 'PRESENTATION'", new { now = Stamp(), mediaId }, tx, ct)).ConfigureAwait(false);
            return 0;
        }, "guardar las miniaturas de una presentación", ct);

    public Task<IReadOnlyList<CollectedMediaRow>> CollectUnreferencedAsync(IReadOnlySet<string> protectedSha256, CancellationToken ct) =>
        WriteAsync<IReadOnlyList<CollectedMediaRow>>(async (c, tx) =>
        {
            await LockAsync(c, tx, ct).ConfigureAwait(false);
            var keep = new HashSet<string>(protectedSha256.Select(s => s.ToLowerInvariant()));
            var rows = (await c.QueryAsync<(long Id, string Sha256, string Ext, long HasThumbnail)>(Write(
                """
                SELECT m.Id, m.Sha256, m.Ext, m.HasThumbnail FROM MediaItems m
                WHERE m.Source = 'PRESENTATION'
                  AND NOT EXISTS (SELECT 1 FROM PresentationSlides s WHERE s.MediaId = m.Id)
                  AND NOT EXISTS (SELECT 1 FROM Presentations p WHERE p.SourceMediaId = m.Id)
                ORDER BY m.Id
                """, new { }, tx, ct)).ConfigureAwait(false)).Where(r => !keep.Contains(r.Sha256.ToLowerInvariant())).ToList();
            foreach (var r in rows)
                await c.ExecuteAsync(Write("DELETE FROM MediaItems WHERE Id = @Id AND Source = 'PRESENTATION'", new { r.Id }, tx, ct)).ConfigureAwait(false);
            if (rows.Count > 0) _logger.LogInformation("Se recolectaron {Rows} archivos de presentaciones que nadie usaba", rows.Count);
            return [.. rows.Select(r => new CollectedMediaRow(r.Id, r.Sha256, r.Ext, r.HasThumbnail != 0))];
        }, "recolectar archivos de presentaciones", ct);

    // ───────────────────────────── piezas ─────────────────────────────

    private string Validate(PresentationImport import)
    {
        var title = MediaRules.NormalizeName(import.Title, PresentationLimits.MaxTitleChars);
        if (import.Slides.Count is < 1 or > PresentationLimits.HardMaxSlides) throw Invalid($"Una presentación tiene entre 1 y {PresentationLimits.HardMaxSlides} diapositivas.");
        if (import.SourceType == PresentationSourceType.Custom) throw Invalid("Solo se importan presentaciones PDF, PPT o PPTX.");
        if (!IsSha(import.Original.Sha256) || import.Original.Bytes < 1 || string.IsNullOrWhiteSpace(import.Original.Ext) || string.IsNullOrWhiteSpace(import.Original.OriginalFileName)) throw Invalid("El original no es válido.");
        if (import.LongSidePx is < PresentationLimits.MinLongSidePx or > PresentationLimits.MaxLongSidePx) throw Invalid($"El lado largo debe estar entre {PresentationLimits.MinLongSidePx} y {PresentationLimits.MaxLongSidePx} píxeles.");
        if (import.SkippedHidden < 0) throw Invalid("El número de diapositivas ocultas no es válido.");
        foreach (var s in import.Slides)
            if (!IsSha(s.Sha256) || s.Bytes < 1 || s.Width < 1 || s.Height < 1 || string.IsNullOrWhiteSpace(s.Ext)) throw Invalid("Una diapositiva no es válida.");
        return title;
    }

    private static bool IsSha(string s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);

    /// <summary>Una presentación con el mismo original ya existe (otra, no la que se está actualizando): no se importa dos veces.</summary>
    private async Task EnsureSourceIsNewAsync(SqliteConnection c, SqliteTransaction tx, string sha, long? exceptId, CancellationToken ct)
    {
        var other = await c.ExecuteScalarAsync<long?>(Write("SELECT Id FROM Presentations WHERE SourceSha256 = @sha AND Id <> @except", new { sha = sha.ToLowerInvariant(), except = exceptId ?? -1 }, tx, ct)).ConfigureAwait(false);
        if (other is not null) throw new PresentationException(PresentationErrorCodes.DuplicateSource, "Esa presentación ya está importada.");
    }

    private async Task EnsureRevisionAsync(SqliteConnection c, SqliteTransaction tx, long id, int expected, CancellationToken ct)
    {
        var current = await c.ExecuteScalarAsync<long?>(Write("SELECT Revision FROM Presentations WHERE Id = @id", new { id }, tx, ct)).ConfigureAwait(false);
        if (current is null) throw NotFound();
        if (current != expected) throw Conflict();
    }

    /// <summary>La fila del original: si ya existe una con ese contenido se reutiliza; si no, se crea oculta (<c>Kind = 'DOCUMENT'</c>).</summary>
    private async Task<long> EnsureOriginalAsync(SqliteConnection c, SqliteTransaction tx, NewOriginal o, string now, List<CreatedMediaRow> created, CancellationToken ct)
    {
        var sha = o.Sha256.ToLowerInvariant();
        if (await c.ExecuteScalarAsync<long?>(Write("SELECT Id FROM MediaItems WHERE Sha256 = @sha", new { sha }, tx, ct)).ConfigureAwait(false) is { } existing) return existing;
        var id = await c.ExecuteScalarAsync<long>(Write(
            """
            INSERT INTO MediaItems (Kind, Name, OriginalFileName, Ext, Bytes, Sha256, HasAudio, Status, HasThumbnail, Source, CreatedAt, UpdatedAt)
            VALUES ('DOCUMENT', 'Original', @file, @ext, @bytes, @sha, 0, 'OK', 0, 'PRESENTATION', @now, @now);
            SELECT last_insert_rowid();
            """, new { file = o.OriginalFileName, ext = o.Ext.ToLowerInvariant(), bytes = o.Bytes, sha, now }, tx, ct)).ConfigureAwait(false);
        created.Add(new CreatedMediaRow(id, sha, o.Ext.ToLowerInvariant(), true));
        return id;
    }

    /// <summary>Una fila por imagen DISTINTA (por contenido): las repetidas dentro de la presentación y las que ya existían (de otra presentación o de la biblioteca) se reutilizan. Devuelve el id de cada diapositiva, en orden.</summary>
    private async Task<List<long>> EnsureSlideImagesAsync(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<NewSlideImage> slides, string now, List<CreatedMediaRow> created, CancellationToken ct)
    {
        var bySha = new Dictionary<string, long>();
        var ids = new List<long>(slides.Count);
        for (var i = 0; i < slides.Count; i++)
        {
            var s = slides[i];
            var sha = s.Sha256.ToLowerInvariant();
            if (!bySha.TryGetValue(sha, out var id))
            {
                id = await c.ExecuteScalarAsync<long?>(Write("SELECT Id FROM MediaItems WHERE Sha256 = @sha", new { sha }, tx, ct)).ConfigureAwait(false) ?? 0;
                if (id == 0)
                {
                    id = await c.ExecuteScalarAsync<long>(Write(
                        """
                        INSERT INTO MediaItems (Kind, Name, OriginalFileName, Ext, Bytes, Sha256, Width, Height, HasAudio, Status, HasThumbnail, Source, CreatedAt, UpdatedAt)
                        VALUES ('IMAGE', 'Diapositiva', @file, @ext, @bytes, @sha, @w, @h, 0, 'OK', @thumb, 'PRESENTATION', @now, @now);
                        SELECT last_insert_rowid();
                        """, new { file = $"diapositiva-{i + 1}{s.Ext.ToLowerInvariant()}", ext = s.Ext.ToLowerInvariant(), bytes = s.Bytes, sha, w = s.Width, h = s.Height, thumb = s.HasThumbnail ? 1 : 0, now }, tx, ct)).ConfigureAwait(false);
                    created.Add(new CreatedMediaRow(id, sha, s.Ext.ToLowerInvariant(), false));
                }
                bySha[sha] = id;
            }
            ids.Add(id);
        }
        return ids;
    }

    private async Task InsertSlidesAsync(SqliteConnection c, SqliteTransaction tx, long presentationId, List<long> mediaIds, CancellationToken ct)
    {
        for (var i = 0; i < mediaIds.Count; i++)
            await c.ExecuteAsync(Write("INSERT INTO PresentationSlides (PresentationId, SlideIndex, MediaId) VALUES (@presentationId, @i, @mediaId)", new { presentationId, i, mediaId = mediaIds[i] }, tx, ct)).ConfigureAwait(false);
    }

    // ───────────────────────────── núcleo ─────────────────────────────

    private async Task<T> WriteAsync<T>(Func<SqliteConnection, SqliteTransaction, Task<T>> action, string what, CancellationToken ct)
    {
        try
        {
            await using var connection = await connections.OpenWhenReadyAsync(readiness, ct).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction(deferred: true);
            var result = await action(connection, transaction).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)   // SQLITE_BUSY, SQLITE_LOCKED
        {
            _logger.LogWarning("Se abandonó {What}: la base de datos está ocupada", what);
            throw new PresentationException(PresentationErrorCodes.Busy, "La base de datos está ocupada (otra operación larga). No se cambió nada; inténtalo de nuevo en unos segundos.", ex);
        }
    }

    /// <summary>La primera sentencia de la transacción es una escritura: toma el bloqueo ya, con el tiempo del comando acotado.</summary>
    private Task LockAsync(SqliteConnection c, SqliteTransaction tx, CancellationToken ct) =>
        c.ExecuteAsync(Write("UPDATE Presentations SET Id = Id WHERE Id = -1", new { }, tx, ct));

    private CommandDefinition Write(string sql, object parameters, SqliteTransaction tx, CancellationToken ct) =>
        new(sql, parameters, tx, commandTimeout: Math.Max(1, _options.WriteTimeoutSeconds), cancellationToken: ct);

    private static async Task<PresentationSummary?> ReadSummaryAsync(SqliteConnection c, SqliteTransaction? tx, string where, object value, CancellationToken ct)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"{SummarySelect} WHERE {where}";
        cmd.Parameters.AddWithValue("@v", value);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Map(r) : null;
    }

    private static async Task<PresentationDetail?> ReadDetailAsync(SqliteConnection c, SqliteTransaction? tx, long id, CancellationToken ct)
    {
        var summary = await ReadSummaryAsync(c, tx, "p.Id = @v", id, ct).ConfigureAwait(false);
        if (summary is null) return null;
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT s.SlideIndex, s.MediaId, m.Width, m.Height, COALESCE(m.HasThumbnail, 0), (s.MediaId IS NULL OR m.Status = 'MISSING'), m.Sha256, m.Ext
            FROM PresentationSlides s LEFT JOIN MediaItems m ON m.Id = s.MediaId WHERE s.PresentationId = @id ORDER BY s.SlideIndex
            """;
        cmd.Parameters.AddWithValue("@id", id);
        var slides = new List<PresentationSlideRow>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            slides.Add(new PresentationSlideRow((int)r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.IsDBNull(2) ? null : (int)r.GetInt64(2), r.IsDBNull(3) ? null : (int)r.GetInt64(3),
                r.GetInt64(4) != 0, r.GetInt64(5) != 0, r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7)));
        return new PresentationDetail(summary, slides);
    }

    private static PresentationSummary Map(SqliteDataReader r)
    {
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        long? L(int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
        return new PresentationSummary(r.GetInt64(0), r.GetString(1), TypeOf(r.GetString(2)), L(3), S(4), S(5), L(6), (int)r.GetInt64(7), (int)r.GetInt64(8), (int)r.GetInt64(9), (int)r.GetInt64(10),
            ParseTime(r.GetString(11)), ParseTime(r.GetString(12)), (int)r.GetInt64(13), r.GetInt64(14) != 0, r.GetInt64(15), L(16), r.GetInt64(17) != 0);
    }

    private static PresentationException NotFound() => new(PresentationErrorCodes.NotFound, "La presentación no existe (puede que se haya borrado).");
    private static PresentationException Conflict() => new(PresentationErrorCodes.Conflict, "La presentación cambió desde que la abriste (otra importación o edición). Vuelve a cargarla y repite la acción; no se cambió nada.");
    private static PresentationException Invalid(string message) => new(PresentationErrorCodes.InvalidRequest, message);

    private string Stamp() => MediaRepository.Stamp(_clock.GetUtcNow());
    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string TypeName(PresentationSourceType t) => t switch { PresentationSourceType.Pdf => "PDF", PresentationSourceType.Ppt => "PPT", PresentationSourceType.Pptx => "PPTX", _ => "CUSTOM" };
    private static PresentationSourceType TypeOf(string s) => s switch { "PDF" => PresentationSourceType.Pdf, "PPT" => PresentationSourceType.Ppt, "PPTX" => PresentationSourceType.Pptx, _ => PresentationSourceType.Custom };
    private static DateTimeOffset ParseTime(string s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : DateTimeOffset.UnixEpoch;
}
