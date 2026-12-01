using System.Text.Json;
using OakProyektor.App;
using OakProyektor.App.Handlers;
using OakProyektor.Core.Output;
using OakProyektor.Ipc;
using OakProyektor.Ipc.Messages;
using OakProyektor.Tests.App;

namespace OakProyektor.Tests.Core;

/// <summary>
/// La guarda de orden del CONTENIDO (docs/DISENO_PRESENTACIONES.md §5.4): «Enter y enseguida Esc» deja la pantalla limpia aunque la orden lenta (<c>presentation.show</c>) se procese DESPUÉS de la rápida (Esc). Cada
/// prueba de carrera falla si se quita la guarda (<see cref="ContentOrderGuard.TryAdmit"/> o su uso en <see cref="ContentChanges"/>); las de «sin cambios» fijan que <c>output.showContent</c> y <c>output.clearContent</c>
/// se comportan igual que antes de la guarda.
/// </summary>
public sealed class ContentOrderGuardTests
{
    private static readonly TextTheme Theme = TextTheme.Default;

    private static Slide SlideOf(string id) => new(id, [new TextBlock("x")], Theme);

    // ───────────── la guarda sola ─────────────

    [Fact]
    public void An_older_order_is_ignored_and_an_equal_or_newer_one_is_admitted()
    {
        var guard = new ContentOrderGuard();
        Assert.True(guard.TryAdmit(5));
        Assert.False(guard.TryAdmit(4));                     // numerado antes de uno ya aplicado
        Assert.True(guard.TryAdmit(5));
        Assert.True(guard.TryAdmit(9));
        Assert.False(guard.TryAdmit(8));
        Assert.Equal(9, guard.Latest);                       // un rechazo no cambia nada
    }

    // ───────────── carrera: la orden lenta se procesa después de la rápida ─────────────

    [Fact]
    public void A_slow_show_numbered_before_an_Esc_is_ignored_when_it_is_processed_after_it()
    {
        var guard = new ContentOrderGuard();
        var state = OutputState.Initial;
        // El operador pulsó Enter (show, número 6) y enseguida Esc (clear, número 7). La Esc, por el carril rápido, se procesa PRIMERO.
        state = ContentChanges.Clear(state, guard, 7, 0) ?? state;
        var late = ContentChanges.Show(state, guard, 6, SlideOf("a"), 0);

        Assert.Null(late);                                   // el show tardío se ignora…
        Assert.Null(state.Content.Slide);                    // …y la pantalla queda limpia
    }

    [Fact]
    public void A_show_numbered_after_an_Esc_still_wins_even_if_the_Esc_was_processed_first()
    {
        var guard = new ContentOrderGuard();
        var state = ContentChanges.Clear(OutputState.Initial, guard, 5, 0)!;
        state = ContentChanges.Show(state, guard, 8, SlideOf("b"), 0) ?? state;
        Assert.Equal("b", state.Content.Slide!.Id);
    }

    [Fact]
    public void A_clear_numbered_before_a_show_that_is_already_applied_is_ignored_the_last_intention_wins()
    {
        var guard = new ContentOrderGuard();
        var state = ContentChanges.Show(OutputState.Initial, guard, 9, SlideOf("c"), 0)!;
        Assert.Null(ContentChanges.Clear(state, guard, 8, 0));
        Assert.Equal("c", state.Content.Slide!.Id);
    }

    [Fact]
    public async Task Through_the_real_handlers_a_late_show_loses_to_an_earlier_numbered_but_already_applied_Esc_and_nothing_is_published()
    {
        var output = new FakeOutputController();
        var show = new OutputShowContentHandler(output);
        var clear = new OutputClearContentHandler(output);

        await clear.HandleAsync(Envelope(IpcTypes.OutputClearContent, new OutputClearContentPayload(0), order: 12), default);          // la Esc (12) llega y se aplica
        await show.HandleAsync(Envelope(IpcTypes.OutputShowContent, new OutputShowContentPayload(["x"], Theme, 0, null), order: 11), default);   // el show (11) llega tarde

        Assert.Equal(["clearContent:0", "showContent:IGNORED"], output.Calls);
        Assert.Null(output.State.Content.Slide);
    }

    // ───────────── lo que NO cambia: el camino en vivo de siempre ─────────────

    [Fact]
    public async Task Show_and_clear_behave_exactly_as_before_when_they_arrive_in_order_or_without_a_number()
    {
        var output = new FakeOutputController();
        var show = new OutputShowContentHandler(output);
        var clear = new OutputClearContentHandler(output);

        // Con número creciente (lo normal: un solo carril, FIFO).
        await show.HandleAsync(Envelope(IpcTypes.OutputShowContent, new OutputShowContentPayload(["uno"], Theme, 280, null), order: 1), default);
        await show.HandleAsync(Envelope(IpcTypes.OutputShowContent, new OutputShowContentPayload(["dos", "tres"], Theme, 0, null), order: 2), default);
        Assert.NotNull(output.State.Content.Slide);
        await clear.HandleAsync(Envelope(IpcTypes.OutputClearContent, new OutputClearContentPayload(100), order: 3), default);
        Assert.Null(output.State.Content.Slide);
        // Sin número (llamadas internas y pruebas antiguas): siempre cuentan como «ahora».
        await show.HandleAsync(Envelope(IpcTypes.OutputShowContent, new OutputShowContentPayload(["cuatro"], Theme, 0, null), order: 0), default);
        await clear.HandleAsync(Envelope(IpcTypes.OutputClearContent, new OutputClearContentPayload(0), order: 0), default);
        await show.HandleAsync(Envelope(IpcTypes.OutputShowContent, new OutputShowContentPayload(["cinco"], Theme, 0, null), order: 0), default);

        Assert.Equal(["showContent:1:280", "showContent:2:0", "clearContent:100", "showContent:1:0", "clearContent:0", "showContent:1:0"], output.Calls);
        Assert.NotNull(output.State.Content.Slide);
    }

    [Fact]
    public async Task Equal_numbers_both_apply_so_a_repeated_command_is_never_swallowed()
    {
        var output = new FakeOutputController();
        var show = new OutputShowContentHandler(output);
        await show.HandleAsync(Envelope(IpcTypes.OutputShowContent, new OutputShowContentPayload(["a"], Theme, 0, null), order: 4), default);
        await show.HandleAsync(Envelope(IpcTypes.OutputShowContent, new OutputShowContentPayload(["b"], Theme, 0, null), order: 4), default);
        Assert.Equal(["showContent:1:0", "showContent:1:0"], output.Calls);
    }

    private static IpcEnvelope Envelope(string type, object payload, long order) =>
        IpcEnvelope.Create(IpcKind.Command, type, payload) with { Order = order };
}
