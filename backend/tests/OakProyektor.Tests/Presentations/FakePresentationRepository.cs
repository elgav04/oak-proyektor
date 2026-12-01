using OakProyektor.Core.Presentations;
using OakProyektor.Data.Presentations;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// Un repositorio de presentaciones EN MEMORIA para las pruebas de los handlers del protocolo (sin base de datos): lista, lectura, renombrar y borrar con la misma regla de revisión que el real. Lo que no usan esas
/// pruebas (altas, recolección) no se implementa.
/// </summary>
internal sealed class FakePresentationRepository : IPresentationRepository
{
    public Dictionary<long, PresentationDetail> Items { get; } = [];
    public int ListItemsLeftMissing { get; set; }
    public int Gets { get; private set; }

    public static PresentationDetail Make(long id, string title, int slides, int revision = 1, int missing = 0, (int W, int H)? size = null, bool thumbs = true)
    {
        var rows = Enumerable.Range(0, slides).Select(i => i < missing
            ? new PresentationSlideRow(i, null, null, null, false, true, null, null)
            : new PresentationSlideRow(i, id * 1000 + i, size?.W ?? 1920, size?.H ?? 1080, thumbs, false, $"{id:D2}{i:D2}".PadRight(64, 'a'), ".png")).ToList();
        var summary = new PresentationSummary(id, title, PresentationSourceType.Pptx, id * 1000 + 999, new string('b', 64), title + ".pptx", 4096, slides, 0, 1920, revision,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, missing, false, 1000, rows.FirstOrDefault(r => !r.Missing)?.MediaId, rows.FirstOrDefault(r => !r.Missing)?.HasThumbnail ?? false);
        return new PresentationDetail(summary, rows);
    }

    public Task<PresentationListResult> ListAsync(string? text, int limit, CancellationToken ct)
    {
        var all = Items.Values.Select(d => d.Summary).Where(s => string.IsNullOrEmpty(text) || s.Title.Contains(text, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Title).ToList();
        return Task.FromResult(new PresentationListResult([.. all.Take(limit)], all.Count > limit, Items.Count));
    }

    public Task<PresentationDetail?> GetAsync(long id, CancellationToken ct) { Gets++; return Task.FromResult(Items.GetValueOrDefault(id)); }

    public Task<PresentationSummary?> FindBySourceShaAsync(string sha256, CancellationToken ct) => Task.FromResult<PresentationSummary?>(null);
    public Task<IReadOnlyList<PresentationSummary>> FindSimilarAsync(string originalFileName, string title, CancellationToken ct) => Task.FromResult<IReadOnlyList<PresentationSummary>>([]);
    public Task<PresentationSaveResult> CreateAsync(PresentationImport import, CancellationToken ct) => throw new NotSupportedException();
    public Task<PresentationSaveResult> ReplaceAsync(long id, int expectedRevision, PresentationImport import, CancellationToken ct) => throw new NotSupportedException();

    public Task<PresentationSummary> RenameAsync(long id, int expectedRevision, string title, CancellationToken ct)
    {
        if (!Items.TryGetValue(id, out var d)) throw new PresentationException(PresentationErrorCodes.NotFound, "La presentación ya no existe.");
        if (d.Summary.Revision != expectedRevision) throw new PresentationException(PresentationErrorCodes.Conflict, "La presentación cambió.");
        var renamed = d.Summary with { Title = title, Revision = expectedRevision + 1 };
        Items[id] = d with { Summary = renamed };
        return Task.FromResult(renamed);
    }

    public Task<PresentationDeleteResult> DeleteAsync(long id, int expectedRevision, CancellationToken ct)
    {
        if (!Items.TryGetValue(id, out var d)) return Task.FromResult(new PresentationDeleteResult(false, 0));
        if (d.Summary.Revision != expectedRevision) throw new PresentationException(PresentationErrorCodes.Conflict, "La presentación cambió.");
        Items.Remove(id);
        return Task.FromResult(new PresentationDeleteResult(true, ListItemsLeftMissing));
    }

    public Task<int> CountListItemsAsync(long id, CancellationToken ct) => Task.FromResult(ListItemsLeftMissing);
    public List<OakProyektor.Core.Playlists.PlaylistRef> Lists { get; } = [];
    public Task<IReadOnlyList<OakProyektor.Core.Playlists.PlaylistRef>> ListsUsingAsync(long id, CancellationToken ct) => Task.FromResult<IReadOnlyList<OakProyektor.Core.Playlists.PlaylistRef>>([.. Lists]);
    public Task SetThumbnailsAsync(IReadOnlyCollection<long> mediaIds, CancellationToken ct) => Task.CompletedTask;
    public int Collected { get; private set; }
    public Task<IReadOnlyList<CollectedMediaRow>> CollectUnreferencedAsync(IReadOnlySet<string> protectedSha256, CancellationToken ct) { Collected++; LastProtected = protectedSha256; return Task.FromResult<IReadOnlyList<CollectedMediaRow>>([]); }
    public IReadOnlySet<string> LastProtected { get; private set; } = new HashSet<string>();
}

/// <summary>El diálogo de archivos de mentira: devuelve lo que el test pida (o queda esperando hasta que lo suelte).</summary>
internal sealed class FakeFilePicker : OakProyektor.App.Presentations.IFilePicker
{
    public string? Result { get; set; }
    public TaskCompletionSource? Hold { get; set; }
    public int Calls { get; private set; }
    public bool Throws { get; set; }
    public async Task<string?> PickPresentationAsync(CancellationToken ct) { Calls++; if (Hold is not null) await Hold.Task; if (Throws) throw new InvalidOperationException("diálogo roto"); return Result; }
}