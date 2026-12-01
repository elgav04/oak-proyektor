using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.App.Media;
using OakProyektor.App.Presentations;
using OakProyektor.Core.Presentations;
using OakProyektor.Data;
using OakProyektor.Data.Media;
using OakProyektor.Data.Presentations;
using OakProyektor.Tests.Data;

namespace OakProyektor.Tests.Presentations;

internal sealed class ThrowingCollectRepository(IPresentationRepository inner) : IPresentationRepository
{
    public Task<PresentationListResult> ListAsync(string? text, int limit, CancellationToken ct) => inner.ListAsync(text, limit, ct);
    public Task<PresentationDetail?> GetAsync(long id, CancellationToken ct) => inner.GetAsync(id, ct);
    public Task<PresentationSummary?> FindBySourceShaAsync(string sha256, CancellationToken ct) => inner.FindBySourceShaAsync(sha256, ct);
    public Task<IReadOnlyList<PresentationSummary>> FindSimilarAsync(string originalFileName, string title, CancellationToken ct) => inner.FindSimilarAsync(originalFileName, title, ct);
    public Task<PresentationSaveResult> CreateAsync(PresentationImport import, CancellationToken ct) => inner.CreateAsync(import, ct);
    public Task<PresentationSaveResult> ReplaceAsync(long id, int expectedRevision, PresentationImport import, CancellationToken ct) => inner.ReplaceAsync(id, expectedRevision, import, ct);
    public Task<PresentationSummary> RenameAsync(long id, int expectedRevision, string title, CancellationToken ct) => inner.RenameAsync(id, expectedRevision, title, ct);
    public Task<PresentationDeleteResult> DeleteAsync(long id, int expectedRevision, CancellationToken ct) => inner.DeleteAsync(id, expectedRevision, ct);
    public Task<int> CountListItemsAsync(long id, CancellationToken ct) => inner.CountListItemsAsync(id, ct);
    public Task<IReadOnlyList<OakProyektor.Core.Playlists.PlaylistRef>> ListsUsingAsync(long id, CancellationToken ct) => inner.ListsUsingAsync(id, ct);
    public Task SetThumbnailsAsync(IReadOnlyCollection<long> mediaIds, CancellationToken ct) => inner.SetThumbnailsAsync(mediaIds, ct);
    public Task<IReadOnlyList<CollectedMediaRow>> CollectUnreferencedAsync(IReadOnlySet<string> protectedSha256, CancellationToken ct) => throw new DatabaseUnavailableException("la base no está lista");
}

/// <summary>
/// Lo que las presentaciones hacen al ARRANCAR y la recolección de archivos. Lo esencial: la aplicación arranca y funciona igual SIN PowerPoint y con el conversor AUSENTE o dañado (aquí no se necesita ninguno de los
/// dos); un fallo de la limpieza nunca se propaga; la recolección no corre a la vez que una importación; y respeta lo que la salida muestra.
/// </summary>
public sealed class PresentationStartupTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oak-pres-startup-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeProcessControl _control = new();
    private PresentationRepository _repo = null!;
    private MediaStorage _storage = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _storage = new MediaStorage(Path.Combine(_dir, "media")); _storage.EnsureDirectories();
        _repo = new PresentationRepository(_db.Connections, new AlwaysReady(), null, new PresentationRepositoryOptions { WriteTimeoutSeconds = 1 });
    }

    public Task DisposeAsync() { _db.Dispose(); try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } return Task.CompletedTask; }

    private PresentationFileCollector Collector(IPresentationRepository? repo = null, Func<IReadOnlySet<string>>? keep = null) => new(repo ?? _repo, _storage, NullLogger<PresentationFileCollector>.Instance, keep);
    private PresentationStartup Startup(PresentationFileCollector? collector = null) => new(new PowerPointOrphanSweeper(_control), collector ?? Collector(), _storage, NullLogger<PresentationStartup>.Instance);

    /// <summary>Una presentación con sus archivos de verdad en <c>files\</c> y miniaturas.</summary>
    private async Task<(PresentationSaveResult Saved, string[] Files)> PresentationWithFilesAsync(string title)
    {
        var saved = await _repo.CreateAsync(PresentationRepositoryTests.Import(title, title + ".pptx", PresentationRepositoryTests.Slide(title + "-a"), PresentationRepositoryTests.Slide(title + "-b")), default);
        var files = new List<string>();
        foreach (var row in saved.CreatedRows)
        {
            var path = _storage.FilePathFor(row.Sha256, row.Ext); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, row.Sha256); files.Add(path);
            if (!row.IsOriginal) { File.WriteAllText(_storage.ThumbPathFor(row.MediaId), "t"); }
        }
        await _repo.SetThumbnailsAsync([.. saved.CreatedRows.Where(r => !r.IsOriginal).Select(r => r.MediaId)], default);
        return (saved, [.. files]);
    }

    [Fact]
    public async Task At_startup_the_orphan_powerpoint_of_an_interrupted_import_is_closed_and_unused_presentation_files_are_collected()
    {
        _control.Processes.AddRange([new PowerPointProcess(111, 5), new PowerPointProcess(999, 77)]);                // el huérfano propio y el del operador
        var orphanDir = Path.Combine(_storage.TmpDir, "pres-interrumpida"); Directory.CreateDirectory(orphanDir);
        File.WriteAllText(Path.Combine(orphanDir, PowerPointOrphanSweeper.PidFileName), PowerPointOrphanSweeper.Format(111, 5));
        var (saved, files) = await PresentationWithFilesAsync("Vieja");
        await _repo.DeleteAsync(saved.Presentation.Id, 1, default);                                                  // se borró, pero sus archivos siguen ahí hasta la recolección

        await Startup().RunAsync(Task.CompletedTask, default);

        Assert.Equal([new PowerPointProcess(111, 5)], _control.Killed);
        Assert.Equal([new PowerPointProcess(999, 77)], _control.Running());                                          // el del operador, intacto
        Assert.False(Directory.Exists(orphanDir));
        Assert.All(files, f => Assert.False(File.Exists(f)));                                                        // recolectados
        Assert.Empty(Directory.GetFiles(_storage.ThumbsDir));
    }

    [Fact]
    public async Task The_collection_keeps_what_the_output_shows_what_a_presentation_uses_and_every_library_file()
    {
        var (live, liveFiles) = await PresentationWithFilesAsync("Viva");
        var (dead, deadFiles) = await PresentationWithFilesAsync("Muerta");
        await _repo.DeleteAsync(dead.Presentation.Id, 1, default);
        var shown = dead.CreatedRows.First(r => !r.IsOriginal).Sha256;                                               // la salida está mostrando una de sus diapositivas
        var libraryFile = Path.Combine(_storage.FilesDir, "zz", "biblioteca.mp4"); Directory.CreateDirectory(Path.GetDirectoryName(libraryFile)!); File.WriteAllText(libraryFile, "video del operador");

        var collected = await Collector(keep: () => new HashSet<string> { shown.ToUpperInvariant() }).CollectAsync(default);

        Assert.Equal(dead.CreatedRows.Count - 1, collected);
        Assert.All(liveFiles, f => Assert.True(File.Exists(f)));                                                     // la presentación viva, intacta
        Assert.True(File.Exists(_storage.FilePathFor(shown, ".png")));                                                // lo protegido sigue
        Assert.Single(deadFiles, File.Exists);
        Assert.True(File.Exists(libraryFile));                                                                       // un archivo sin fila ni nombre de presentación NO se toca (eso es de la cuarentena)
        Assert.Equal(0, (await _repo.GetAsync(live.Presentation.Id, default))!.Summary.MissingSlides);
    }

    [Fact]
    public async Task Collecting_waits_for_the_library_gate_so_it_never_runs_alongside_an_import_or_the_maintenance()
    {
        var (dead, deadFiles) = await PresentationWithFilesAsync("Muerta");
        await _repo.DeleteAsync(dead.Presentation.Id, 1, default);
        await _storage.Gate.WaitAsync();                                                                             // una importación (o el mantenimiento) tiene la puerta
        var collecting = Collector().CollectAsync(default);
        await Task.Delay(300);
        Assert.False(collecting.IsCompleted);
        Assert.All(deadFiles, f => Assert.True(File.Exists(f)));
        _storage.Gate.Release();
        Assert.Equal(deadFiles.Length, await collecting.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.All(deadFiles, f => Assert.False(File.Exists(f)));
    }

    [Fact]
    public async Task A_failing_database_or_a_broken_tmp_folder_never_stops_the_startup_or_throws()
    {
        var failing = new PresentationFileCollector(new ThrowingCollectRepository(_repo), _storage, NullLogger<PresentationFileCollector>.Instance);
        Assert.Equal(0, await failing.CollectAsync(default));                                                         // el fallo queda en el registro
        await Startup(failing).RunAsync(Task.CompletedTask, default);                                                 // y el arranque sigue

        // «tmp» es un archivo (instalación rara): el barrido no lanza.
        var broken = new MediaStorage(Path.Combine(_dir, "otra")); Directory.CreateDirectory(broken.Root); File.WriteAllText(broken.TmpDir, "no soy una carpeta");
        await new PresentationStartup(new PowerPointOrphanSweeper(_control), Collector(), broken, NullLogger<PresentationStartup>.Instance).RunAsync(null, default);

        // Cancelado (apagado de la aplicación): termina sin lanzar.
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await Startup().RunAsync(new TaskCompletionSource().Task, cts.Token);
    }

    [Fact]
    public void Nothing_in_the_startup_needs_powerpoint_or_the_worker_exe()
    {
        // Sin conversor y sin PowerPoint: el supervisor y el detector solo se construyen y dicen «no disponible»; nada se lanza.
        var worker = new RenderWorkerSupervisor(new ProcessWorkerLauncher(Path.Combine(_dir, "no-existe", WorkerProtocolNames.Exe)), _control, () => File.Exists(Path.Combine(_dir, "no-existe", WorkerProtocolNames.Exe)), NullLogger<RenderWorkerSupervisor>.Instance);
        Assert.False(worker.IsAvailable);
        Assert.Equal(ConversionErrorCodes.WorkerUnavailable, worker.Preflight(RenderRoute.Pdf));
        Assert.Equal(PowerPointInfo.NotInstalled, new RegistryPowerPointDetector(() => null).Detect());
        Assert.Empty(_control.Processes);
        Assert.EndsWith(Path.Combine("worker", "OakProyektor.RenderWorker.exe"), RenderWorkerLocator.DefaultPath);        // dónde lo busca la aplicación real
    }

    private static class WorkerProtocolNames { public const string Exe = "OakProyektor.RenderWorker.exe"; }
}
