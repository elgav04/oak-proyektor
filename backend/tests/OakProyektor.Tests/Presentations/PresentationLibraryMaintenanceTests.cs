using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.App.Media;
using OakProyektor.Core.Media;
using OakProyektor.Core.Presentations;
using OakProyektor.Data;
using OakProyektor.Data.Backups;
using OakProyektor.Data.Media;
using OakProyektor.Data.Presentations;
using OakProyektor.Tests.Data;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// «Verificar biblioteca» y la cuarentena con presentaciones (docs/DISENO_PRESENTACIONES.md §3.3 y §3.5): las diapositivas y el original son filas de <c>MediaItems</c>, así que el mantenimiento YA los cubre sin cambios.
/// Un archivo que desaparece se marca «faltante» y la presentación lo refleja; uno que reaparece se recupera; y si se restaura una base ANTERIOR a las importaciones, sus archivos NO se borran: van a la cuarentena
/// (la regla C1: el mantenimiento nunca borra de <c>files\</c>). Con archivos de verdad en una carpeta temporal.
/// </summary>
public sealed class PresentationLibraryMaintenanceTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oak-pres-maintenance-tests", Guid.NewGuid().ToString("N"));
    private MediaStorage _storage = null!;
    private PresentationRepository _repo = null!;
    private MediaRepository _media = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _storage = new MediaStorage(Path.Combine(_dir, "media"));
        _storage.EnsureDirectories();
        _repo = new PresentationRepository(_db.Connections, new AlwaysReady(), null, new PresentationRepositoryOptions { WriteTimeoutSeconds = 1 });
        _media = new MediaRepository(_db.Connections, new AlwaysReady(), null, new MediaRepositoryOptions { WriteTimeoutSeconds = 1 });
    }

    public Task DisposeAsync()
    {
        _db.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private MediaLibraryMaintenance Maintenance() => new(_media, _storage, NullLogger<MediaLibraryMaintenance>.Instance);

    /// <summary>Crea la presentación y los ARCHIVOS que el servicio de importación habría dejado en <c>files\</c> (un contenido distinto por archivo) y sus miniaturas.</summary>
    private async Task<(PresentationSaveResult Saved, List<string> Files)> ImportWithFilesAsync(string title, params string[] slideSeeds)
    {
        var saved = await _repo.CreateAsync(PresentationRepositoryTests.Import(title, title.ToLowerInvariant() + ".pptx", [.. slideSeeds.Select(s => PresentationRepositoryTests.Slide(s))]), default);
        var files = new List<string>();
        foreach (var row in saved.CreatedRows)
        {
            var path = _storage.FilePathFor(row.Sha256, row.Ext);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, System.Text.Encoding.UTF8.GetBytes("contenido sintético " + row.Sha256));
            files.Add(path);
            if (!row.IsOriginal) await File.WriteAllBytesAsync(_storage.ThumbPathFor(row.MediaId), [1, 2, 3]);
        }
        return (saved, files);
    }

    private static string[] AllFiles(string dir) => Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories) : [];

    [Fact]
    public async Task With_every_file_in_place_the_maintenance_changes_nothing_and_counts_slides_and_original_as_library_rows()
    {
        var (saved, files) = await ImportWithFilesAsync("Culto", "a", "b", "c");

        var result = await Maintenance().VerifyAsync(default);

        Assert.Equal((4, 0, 0, 0, 0), (result.Checked, result.Missing, result.Restored, result.Quarantined, result.OrphanThumbsDeleted));   // 3 imágenes + el original
        Assert.All(files, f => Assert.True(File.Exists(f)));
        Assert.Equal(3, AllFiles(_storage.ThumbsDir).Length);                                       // las miniaturas con fila no se tocan
        Assert.Equal(0, (await _repo.GetAsync(saved.Presentation.Id, default))!.Summary.MissingSlides);
    }

    [Fact]
    public async Task A_deleted_slide_file_and_original_become_missing_in_the_presentation_and_a_returning_file_is_recovered()
    {
        var (saved, _) = await ImportWithFilesAsync("Culto", "a", "b");
        var detail = (await _repo.GetAsync(saved.Presentation.Id, default))!;
        var slideFile = _storage.FilePathFor(detail.Slides[1].Sha256!, detail.Slides[1].Ext!);
        var originalFile = _storage.FilePathFor(saved.Presentation.SourceSha256!, ".pptx");
        var reserve = Path.Combine(_dir, "reserva"); Directory.CreateDirectory(reserve);   // fuera de media\: un archivo sin fila DENTRO de files\ iría a la cuarentena (otra prueba)
        File.Move(slideFile, Path.Combine(reserve, "slide")); File.Move(originalFile, Path.Combine(reserve, "original"));

        var result = await Maintenance().VerifyAsync(default);

        Assert.Equal(2, result.Missing);
        var after = (await _repo.GetAsync(saved.Presentation.Id, default))!;
        Assert.Equal((1, true), (after.Summary.MissingSlides, after.Summary.OriginalMissing));
        Assert.Equal([false, true], after.Slides.Select(s => s.Missing));
        Assert.Equal(0, result.Quarantined);                                                         // faltar no es motivo para mover ni borrar nada

        // Los archivos vuelven (p. ej. se copió la carpeta media de otro equipo): se marcan para verificar de nuevo y la presentación deja de estar «faltante».
        File.Move(Path.Combine(reserve, "slide"), slideFile); File.Move(Path.Combine(reserve, "original"), originalFile);
        var again = await Maintenance().VerifyAsync(default);
        Assert.Equal((0, 2), (again.Missing, again.Restored));
        var healed = (await _repo.GetAsync(saved.Presentation.Id, default))!;
        Assert.Equal((0, false), (healed.Summary.MissingSlides, healed.Summary.OriginalMissing));
    }

    [Fact]
    public async Task Restoring_an_older_database_moves_every_slide_and_original_file_to_the_quarantine_and_deletes_nothing()
    {
        // Una copia de la base ANTES de importar nada (como un respaldo diario de ayer).
        var backupPath = Path.Combine(_dir, "ayer.db");
        await using (var c = await _db.OpenAsync()) await c.ExecuteAsync($"VACUUM INTO '{backupPath.Replace("'", "''")}'");
        var (saved, files) = await ImportWithFilesAsync("Culto de hoy", "a", "b", "c");
        var filesBefore = AllFiles(_storage.FilesDir).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(4, filesBefore.Count);

        // Se restaura la base de ayer: no sabe nada de la presentación.
        SqliteConnection.ClearAllPools();
        await new DatabaseRestorer(_db.Options).RestoreAsync(backupPath, CancellationToken.None);
        await _db.Initializer.InitializeAsync(CancellationToken.None);
        Assert.Null(await _repo.GetAsync(saved.Presentation.Id, default));
        Assert.Empty((await _media.AllAsync(default)));

        var maintenance = Maintenance();
        var result = await maintenance.VerifyAsync(default);

        Assert.Equal(4, result.Quarantined);
        Assert.Empty(AllFiles(_storage.FilesDir));                                                   // files\ quedó vacío…
        var quarantined = AllFiles(_storage.QuarantineDir);
        Assert.Equal(filesBefore, quarantined.Select(Path.GetFileName).OrderBy(x => x).ToList());    // …y NADA se borró: los 4 archivos, con su nombre (su SHA-256), están en la cuarentena
        Assert.All(quarantined, q => Assert.Contains(Path.Combine("quarantine"), q));
        Assert.All(files, f => Assert.False(File.Exists(f)));
        Assert.Single(maintenance.Warnings);                                                          // el panel recibe UN aviso con el conteo
        Assert.Contains("4 archivos", maintenance.Warnings[0]);
        Assert.Empty(AllFiles(_storage.ThumbsDir));                                                   // las miniaturas sin fila sí se borran (se regeneran): no son datos del operador
        // Dar de alta de nuevo el MISMO original (la reimportación) no choca con nada.
        var again = await _repo.CreateAsync(PresentationRepositoryTests.Import("Culto de hoy", "culto de hoy.pptx", [PresentationRepositoryTests.Slide("a"), PresentationRepositoryTests.Slide("b"), PresentationRepositoryTests.Slide("c")]), default);
        Assert.Equal(4, again.CreatedRows.Count);
    }
}
