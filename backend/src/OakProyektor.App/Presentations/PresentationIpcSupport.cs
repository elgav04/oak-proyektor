using OakProyektor.Core.Output;
using OakProyektor.Core.Presentations;
using OakProyektor.Ipc;
using OakProyektor.Ipc.Messages;

namespace OakProyektor.App.Presentations;

/// <summary>
/// La SESIÓN de una presentación proyectada (docs/DISENO_PRESENTACIONES.md §5.4): las URL de TODAS sus diapositivas, ya validadas por <c>presentation.show</c> (que toca disco, por eso va por el carril lento). Con ella
/// <c>presentation.goto</c> (carril EN VIVO) solo toca memoria: avanzar diapositivas cuesta lo mismo que avanzar versículos y nunca espera detrás de un disco lento. Una sola sesión a la vez (la última presentación
/// abierta). Se INVALIDA cuando la presentación cambia (renombrar, borrar, volver a convertir, actualizar) o la biblioteca se verifica: el siguiente <c>goto</c> responde <c>presentation.notLoaded</c> y el panel manda
/// <c>show</c>. Seguro entre hilos (show y goto corren en carriles distintos).
/// </summary>
internal sealed class PresentationSessionStore
{
    public sealed record Session(long PresentationId, IReadOnlyList<string?> Urls)
    {
        /// <summary>Las URL de las diapositivas vecinas que la salida debe tener decodificadas: las dos SIGUIENTES y la ANTERIOR (hasta <see cref="SlideImage.MaxPreload"/>), sin las que faltan.</summary>
        public IReadOnlyList<string> PreloadFor(int index) =>
            [.. new[] { index + 1, index + 2, index - 1 }.Where(i => i >= 0 && i < Urls.Count && i != index).Select(i => Urls[i]).OfType<string>().Take(SlideImage.MaxPreload)];
    }

    private readonly object _gate = new();
    private Session? _current;

    public void Set(Session session) { lock (_gate) _current = session; }

    /// <summary>La sesión de esa presentación, o nulo si no hay o es de otra.</summary>
    public Session? TryGet(long presentationId) { lock (_gate) return _current is { } s && s.PresentationId == presentationId ? s : null; }

    /// <summary>Descarta la sesión (de cualquier presentación). El coste es un <c>show</c> más al navegar.</summary>
    public void Invalidate() { lock (_gate) _current = null; }

    public void Invalidate(long presentationId) { lock (_gate) { if (_current?.PresentationId == presentationId) _current = null; } }
}

/// <summary>Convierte el avance y el resultado del servicio de importación en los eventos del protocolo v20. Solo ids, conteos y códigos: nunca nombres ni rutas.</summary>
internal sealed class OutboxPresentationImportSink(IOutbox outbox, PresentationSessionStore sessions) : IPresentationImportSink
{
    public void Progress(string importId, string phase, long done, long total)
    {
        try { outbox.Publish(IpcEnvelope.Create(IpcKind.Event, IpcTypes.PresentationImportProgress, new PresentationImportProgressPayload(importId, phase, done, total)), Targets.Control); }
        catch (Exception) { /* un fallo al avisar nunca debe afectar a la importación */ }
    }

    public void Finished(string importId, PresentationImportOutcome outcome)
    {
        sessions.Invalidate();   // la presentación pudo cambiar (actualizada o vuelta a convertir): el siguiente goto pide un show nuevo
        try { outbox.Publish(IpcEnvelope.Create(IpcKind.Event, IpcTypes.PresentationImportFinished, Describe(importId, outcome)), Targets.Control); }
        catch (Exception) { /* idem */ }
    }

    public static PresentationImportFinishedPayload Describe(string importId, PresentationImportOutcome o)
    {
        var warnings = new List<PresentationWarningDto>();
        if (o.HiddenSkipped > 0) warnings.Add(new PresentationWarningDto("hiddenSkipped", o.HiddenSkipped));
        if (o.FailedPages > 0) warnings.Add(new PresentationWarningDto("pagesReplaced", o.FailedPages));
        var decision = o.ErrorCode == ConversionErrorCodes.NeedsDecision && o.ExistingId is { } existing ? new PresentationDecisionDto(o.DecisionKind ?? "similar", existing) : null;
        return new PresentationImportFinishedPayload(importId, o.Ok, o.ErrorCode, o.Message, o.PresentationId ?? (o.AlreadyImported ? o.ExistingId : null), o.SlideCount, warnings, decision, o.AlreadyImported);
    }
}

/// <summary>Lo que la SALIDA está mostrando o precargando: la recolección de archivos nunca borra esas imágenes (borrar una presentación que está en pantalla no puede dejar la imagen sin archivo).</summary>
internal static class PresentationProtection
{
    public static IReadOnlySet<string> ShasOf(OutputState state)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (state.Content.Slide?.Image is { } image)
        {
            Add(set, image.Url);
            foreach (var u in image.Preload) Add(set, u);
        }
        return set;
    }

    /// <summary>El nombre del archivo en <c>files\</c> es su SHA-256 (con la extensión): se saca de la URL.</summary>
    private static void Add(HashSet<string> set, string url)
    {
        try { if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile) set.Add(Path.GetFileNameWithoutExtension(uri.LocalPath)); }
        catch (Exception) { /* una URL rara no protege nada: la recolección no borra lo que no puede nombrar */ }
    }
}

