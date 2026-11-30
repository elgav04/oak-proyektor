using Dapper;
using OakProyektor.Core.Media;
using OakProyektor.Core.Presentations;
using OakProyektor.Data;
using OakProyektor.Data.Media;
using OakProyektor.Data.Presentations;
using OakProyektor.Tests.Data;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// Una imagen que es a la vez de la biblioteca y diapositiva de una presentación (el operador importó lo que ya era diapositiva, o la presentación reutilizó una imagen suya) es UNA fila compartida:
/// borrar la presentación no debe llevarse la imagen de la biblioteca, y borrar la imagen de la biblioteca no debe dejar sin archivo a la diapositiva. Las dos protecciones se prueban por separado.
/// </summary>
public sealed class SharedImageTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    private PresentationRepository _repo = null!;
    private MediaRepository _media = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _repo = new PresentationRepository(_db.Connections, new AlwaysReady(), null, new PresentationRepositoryOptions { WriteTimeoutSeconds = 1 });
        _media = new MediaRepository(_db.Connections, new AlwaysReady(), null, new MediaRepositoryOptions { WriteTimeoutSeconds = 1 });
    }

    public Task DisposeAsync() { _db.Dispose(); return Task.CompletedTask; }

    /// <summary>Una presentación cuya única diapositiva es una imagen que YA estaba en la biblioteca (la presentación la reutiliza), más otra propia.</summary>
    private async Task<(PresentationSaveResult Saved, long SharedId)> PresentationSharingALibraryImageAsync()
    {
        var shared = PresentationRepositoryTests.Slide("compartida");
        var library = await _media.InsertAsync(new NewMediaItem(MediaItemKind.Image, "Mi imagen", null, "mi.png", ".png", shared.Bytes, shared.Sha256, null, 1920, 1080, null, null, null, false, null), default);
        var saved = await _repo.CreateAsync(PresentationRepositoryTests.Import("Con imagen compartida", "compartida.pptx", shared, PresentationRepositoryTests.Slide("propia")), default);
        Assert.DoesNotContain(saved.CreatedRows, r => r.Sha256 == shared.Sha256);               // se reutilizó la fila de la biblioteca
        return (saved, library.Id);
    }

    [Fact]
    public async Task Deleting_the_presentation_never_deletes_the_shared_image_from_the_library()
    {
        var (saved, shared) = await PresentationSharingALibraryImageAsync();

        await _repo.DeleteAsync(saved.Presentation.Id, 1, default);
        var collected = await _repo.CollectUnreferencedAsync(new HashSet<string>(), default);

        Assert.DoesNotContain(collected, r => r.MediaId == shared);                              // la recolección no la toca
        var item = (await _media.GetAsync(shared, default))!;
        Assert.Equal((MediaSource.Import, "Mi imagen"), (item.Source, item.Name));
        Assert.Equal([shared], (await _media.ListAsync(new MediaQuery(), default)).Items.Select(i => i.Id));   // y la biblioteca sigue mostrándola
        Assert.Contains(collected, r => r.Sha256 == PresentationRepositoryTests.Sha("propia"));  // lo que era SOLO de la presentación sí se recogió
    }

    [Fact]
    public async Task Deleting_a_library_image_that_a_presentation_uses_as_a_slide_is_refused_and_the_slide_keeps_its_file_row()
    {
        var (saved, shared) = await PresentationSharingALibraryImageAsync();

        var ex = await Assert.ThrowsAsync<MediaException>(() => _media.DeleteAsync(shared, default));

        Assert.Equal("media.inUse", ex.Code);
        Assert.NotNull(await _media.GetAsync(shared, default));
        var detail = (await _repo.GetAsync(saved.Presentation.Id, default))!;
        Assert.Equal(0, detail.Summary.MissingSlides);
        Assert.Equal(shared, detail.Slides[0].MediaId);                                          // la diapositiva sigue apuntando a su imagen
        Assert.False(detail.Slides[0].Missing);

        // Cuando la presentación ya no la usa, la biblioteca puede borrarla como siempre (y entonces el archivo sí se puede borrar).
        await _repo.DeleteAsync(saved.Presentation.Id, 1, default);
        var result = await _media.DeleteAsync(shared, default);
        Assert.True(result.Existed);
        Assert.Equal(PresentationRepositoryTests.Sha("compartida"), result.Sha256);
    }

    [Fact]
    public async Task Replacing_the_presentation_so_it_no_longer_uses_the_shared_image_lets_the_library_delete_it()
    {
        var (saved, shared) = await PresentationSharingALibraryImageAsync();
        await _repo.ReplaceAsync(saved.Presentation.Id, 1, PresentationRepositoryTests.Import("x", "nueva-version.pptx", PresentationRepositoryTests.Slide("otra")), default);
        Assert.True((await _media.DeleteAsync(shared, default)).Existed);
    }

    [Fact]
    public async Task An_image_the_operator_imported_that_was_a_slide_is_protected_in_both_directions()
    {
        var created = await _repo.CreateAsync(PresentationRepositoryTests.Import("Uno", "uno.pptx", PresentationRepositoryTests.Slide("foto")), default);
        var slide = (await _repo.GetAsync(created.Presentation.Id, default))!.Slides.Single().MediaId!.Value;
        await _media.PromoteToImportAsync(slide, "Mi foto", null, default);                      // el operador la importó: ahora es de la biblioteca Y de la presentación

        Assert.Equal("media.inUse", (await Assert.ThrowsAsync<MediaException>(() => _media.DeleteAsync(slide, default))).Code);
        await _repo.DeleteAsync(created.Presentation.Id, 1, default);
        Assert.Empty(await _repo.CollectUnreferencedAsync(new HashSet<string>(), default).ContinueWith(t => t.Result.Where(r => r.MediaId == slide).ToList()));
        Assert.True((await _media.DeleteAsync(slide, default)).Existed);                         // ya sin presentación, sí se puede
    }
}
