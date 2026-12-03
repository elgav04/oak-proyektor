namespace OakProyektor.Core.Output;

/// <summary>
/// Duración del fundido al cambiar de control maestro (solo los BOTONES del panel; ver <c>output.setMaster</c>). Función pura.
/// <para>El operador ajusta UN valor base (<c>AppSettings.ModeFadeMs</c>, 0 = corte, por defecto 300 ms); la duración de cada par se deriva de él:
/// Negro y Logo (con Live, Freeze o Texto limpio) = la base; Live ↔ Texto limpio y Negro ↔ Logo = 2/3 de la base (200 ms con la base por defecto).
/// Live ↔ Freeze no cambia nada visible: 0.</para>
/// <para><b>Los atajos globales, la emergencia y la pausa de monitores NO pasan por aquí: siguen siendo inmediatos (0 ms).</b>
/// <c>OutputController.ToggleMaster</c> (atajos globales) llama a <see cref="OutputState.WithMaster(MasterMode, int)"/> sin fundido; <c>SourceRulesTests</c> lo vigila.</para>
/// </summary>
public static class MasterFade
{
    public const int DefaultMs = 300;
    public const int MaxMs = 1000;

    /// <summary>Mensaje de error si <paramref name="ms"/> no es una duración válida; nulo si lo es.</summary>
    public static string? Validate(int ms) => ms is >= 0 and <= MaxMs ? null : $"La duración de los cambios de modo debe estar entre 0 y {MaxMs} ms.";

    private static bool IsCurtain(MasterMode m) => m is MasterMode.Black or MasterMode.Logo;

    /// <summary>Duración efectiva del fundido de <paramref name="from"/> a <paramref name="to"/> con la base <paramref name="baseMs"/> (fuera de rango se acota a 0–<see cref="MaxMs"/>).</summary>
    public static int Duration(MasterMode from, MasterMode to, int baseMs)
    {
        var b = Math.Clamp(baseMs, 0, MaxMs);
        if (from == to) return 0;
        // Freeze sostiene lo que se proyectaba: visualmente es Live; entre ellos no hay nada que fundir.
        var f = from == MasterMode.Freeze ? MasterMode.Live : from;
        var t = to == MasterMode.Freeze ? MasterMode.Live : to;
        if (f == t) return 0;
        if (IsCurtain(f) && IsCurtain(t)) return Short(b);   // Negro ↔ Logo
        if (IsCurtain(f) || IsCurtain(t)) return b;           // una cortina contra Live o Texto limpio
        return Short(b);                                      // Live ↔ Texto limpio
    }

    private static int Short(int baseMs) => (int)Math.Round(baseMs * 2.0 / 3.0, MidpointRounding.AwayFromZero);
}
