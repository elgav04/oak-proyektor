using Microsoft.Extensions.Logging.Abstractions;
using OakProyektor.Core.Library;
using OakProyektor.Core.Media;
using OakProyektor.Core.Playlists;
using OakProyektor.Core.Presentations;
using OakProyektor.Data.Media;
using OakProyektor.Data.Playlists;
using OakProyektor.Data.Presentations;
using OakProyektor.Data;
using OakProyektor.Tests.Data;
using OakProyektor.Tests.Ipc;

namespace OakProyektor.Tests.Presentations;

/// <summary>El elemento PRESENTATION de las listas (v20) contra la base de verdad: alta, título, proyectable, faltantes, duplicar y las listas donde está.</summary>
public sealed class PlaylistPresentationItemTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    private PlaylistRepository _lists = null!;
    private PresentationRepository _presentations = null!;
    private MediaRepository _media = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _lists = new PlaylistRepository(_db.Connections, new AlwaysReady(), null, new PlaylistRepositoryOptions { WriteTimeoutSeconds = 1 });
        _presentations = new PresentationRepository(_db.Connections, new AlwaysReady(), null, new PresentationRepositoryOptions { WriteTimeoutSeconds = 1 });
        _media = new MediaRepository(_db.Connections, new AlwaysReady(), null, new MediaRepositoryOptions { WriteTimeoutSeconds = 1 });
    }

    public Task DisposeAsync() { _db.Dispose(); return Task.CompletedTask; }

    private static PlaylistItemInput Item(long presentationId) => new(PlaylistItemTypes.Presentation, null, null, null, null, null, null, null, null, false, PresentationId: presentationId);

    private async Task<(PresentationSaveResult Saved, long ListId)> SeedAsync(string title = "Culto de prueba", int slides = 3)
    {
        var saved = await _presentations.CreateAsync(PresentationRepositoryTests.Import(title, title + ".pptx", [.. Enumerable.Range(0, slides).Select(i => PresentationRepositoryTests.Slide($"{title}-{i}"))]), default);
        var list = await _lists.CreateAsync("Domingo", null, null, default);
        return (saved, list.PlaylistId);
    }

    [Fact]
    public async Task A_presentation_is_added_with_its_current_title_slide_count_and_is_projectable()
    {
        var (saved, listId) = await SeedAsync(slides: 4);
        var added = await _lists.AddItemAsync(listId, Item(saved.Presentation.Id), null, default);
        var item = (await _lists.GetDetailAsync(listId, null, default))!.Items.Single();

        Assert.Equal(added.ItemId, item.Id);
        Assert.Equal(("presentation", "Culto de prueba", 4, saved.Presentation.Id), (item.ItemType, item.Title, item.SlideCount, item.PresentationId));
        Assert.True(item.Projectable);
        Assert.False(item.IsMissing);
        Assert.Null(item.PresentationProblem);
    }

    [Fact]
    public async Task Renaming_the_presentation_changes_the_title_shown_in_the_list()
    {
        var (saved, listId) = await SeedAsync();
        await _lists.AddItemAsync(listId, Item(saved.Presentation.Id), null, default);
        await _presentations.RenameAsync(saved.Presentation.Id, saved.Presentation.Revision, "Otro título", default);
        Assert.Equal("Otro título", (await _lists.GetDetailAsync(listId, null, default))!.Items.Single().Title);
    }

    [Fact]
    public async Task Some_missing_slides_keep_it_projectable_with_a_warning_and_all_missing_makes_it_not_projectable()
    {
        var (saved, listId) = await SeedAsync(slides: 3);
        await _lists.AddItemAsync(listId, Item(saved.Presentation.Id), null, default);
        var detail = (await _presentations.GetAsync(saved.Presentation.Id, default))!;

        await _media.SetStatusAsync([detail.Slides[1].MediaId!.Value], MediaStatus.Missing, MediaErrorCodes.MissingFile, default);
        var some = (await _lists.GetDetailAsync(listId, null, default))!.Items.Single();
        Assert.True(some.Projectable);
        Assert.Equal("missingSlides", some.PresentationProblem);

        await _media.SetStatusAsync([.. detail.Slides.Select(s => s.MediaId!.Value)], MediaStatus.Missing, MediaErrorCodes.MissingFile, default);
        var all = (await _lists.GetDetailAsync(listId, null, default))!.Items.Single();
        Assert.False(all.Projectable);                                              // sin ninguna imagen no hay nada que proyectar: la navegación lo salta
        Assert.Equal("missingSlides", all.PresentationProblem);
    }

    [Fact]
    public async Task Deleting_the_presentation_leaves_the_item_missing_with_its_title_and_not_projectable()
    {
        var (saved, listId) = await SeedAsync("Para borrar");
        await _lists.AddItemAsync(listId, Item(saved.Presentation.Id), null, default);
        await _presentations.DeleteAsync(saved.Presentation.Id, saved.Presentation.Revision, default);

        var item = (await _lists.GetDetailAsync(listId, null, default))!.Items.Single();
        Assert.True(item.IsMissing);
        Assert.False(item.Projectable);
        Assert.Equal("Para borrar", item.Title);                                    // la instantánea del título
        Assert.Equal("missingPresentation", item.PresentationProblem);
        Assert.Null(item.PresentationId);
    }

    [Fact]
    public async Task The_lists_that_use_a_presentation_are_named_so_the_panel_can_warn_before_deleting_it()
    {
        var (saved, listId) = await SeedAsync();
        var other = await _lists.CreateAsync("Miércoles", "2026-12-02", null, default);
        await _lists.AddItemAsync(listId, Item(saved.Presentation.Id), null, default);
        await _lists.AddItemAsync(listId, Item(saved.Presentation.Id), null, default);        // dos veces en la misma lista: se nombra una vez
        await _lists.AddItemAsync(other.PlaylistId, Item(saved.Presentation.Id), null, default);

        var lists = await _presentations.ListsUsingAsync(saved.Presentation.Id, default);
        Assert.Equal(["Domingo", "Miércoles"], lists.Select(l => l.Name).Order());
        Assert.Empty(await _presentations.ListsUsingAsync(9999, default));
    }

    [Fact]
    public async Task Duplicating_a_list_keeps_the_presentation_items_and_a_nonexistent_presentation_is_rejected()
    {
        var (saved, listId) = await SeedAsync();
        await _lists.AddItemAsync(listId, Item(saved.Presentation.Id), null, default);
        var copy = await _lists.DuplicateAsync(listId, "Copia", null, default);
        var item = (await _lists.GetDetailAsync(copy.NewPlaylistId, null, default))!.Items.Single();
        Assert.Equal((saved.Presentation.Id, "Culto de prueba"), (item.PresentationId, item.Title));

        var ex = await Assert.ThrowsAsync<PlaylistException>(() => _lists.AddItemAsync(listId, Item(424242), null, default));
        Assert.Equal(PlaylistErrorCodes.InvalidRequest, ex.Code);
        Assert.Equal(PlaylistErrorCodes.InvalidRequest, (await Assert.ThrowsAsync<PlaylistException>(() => _lists.AddItemAsync(listId, Item(0), null, default))).Code);
    }

    [Fact]
    public async Task Only_a_presentation_item_may_carry_a_presentation_id()
    {
        var (saved, listId) = await SeedAsync();
        var song = new PlaylistItemInput(PlaylistItemTypes.Note, null, null, null, null, null, null, "Nota", null, false, PresentationId: saved.Presentation.Id);
        Assert.Equal(PlaylistErrorCodes.InvalidRequest, (await Assert.ThrowsAsync<PlaylistException>(() => _lists.AddItemAsync(listId, song, null, default))).Code);
    }

    [Fact]
    public void Navigation_skips_a_presentation_item_that_is_not_projectable_and_stops_at_one_that_is()
    {
        Assert.True(PlaylistNavigation.IsProjectable(PlaylistItemTypes.Presentation, false, null, null, presentationHasSlides: true));
        Assert.False(PlaylistNavigation.IsProjectable(PlaylistItemTypes.Presentation, false, null, null, presentationHasSlides: false));
        Assert.False(PlaylistNavigation.IsProjectable(PlaylistItemTypes.Presentation, true, null, null, presentationHasSlides: true));
    }
}
