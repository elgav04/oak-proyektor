using System.Globalization;
using Microsoft.Extensions.Logging;
using OakProyektor.Core.Media;
using OakProyektor.Data.Media;

namespace OakProyektor.App.Media;

/// <param name="Quarantined">Archivos de <c>files\</c> sin fila en la BD que se MOVIERON a la cuarentena (nunca se borran).</param>
/// <param name="OrphanThumbsDeleted">Miniaturas sin fila borradas (se regeneran solas: no son datos del operador).</param>
public sealed record MediaVerifyResult(int Checked, int Missing, int Restored, int Quarantined, int OrphanThumbsDeleted);

/// <summary>Lo que el panel necesita saber del mantenimiento de la biblioteca: avisos y una señal de que la primera pasada (la del arranque) terminó.</summary>
public interface IMediaLibraryStatus
{
    IReadOnlyList<string> Warnings { get; }
    Task FirstRun { get; }
}

/// <summary>
/// Mantenimiento de la biblioteca: (1) borra los <c>tmp\*.partial</c> de una copia que se cortó (no son datos: nunca se llegó a nombrar un medio); (2) <b>NUNCA borra archivos de <c>files\</c></b>: uno sin fila
/// en la BD (típico al restaurar un respaldo de la base anterior a unas importaciones, o al copiar la carpeta <c>media</c> a otro equipo) se MUEVE a <c>quarantine\&lt;sello&gt;\files\…</c> y el panel avisa
/// cuántos fueron y dónde (<c>settings.getStatus</c>); como el nombre en disco es su SHA-256, volver a importarlo o devolverlo a su sitio lo recupera; (3) borra las miniaturas sin fila (se regeneran);
/// (4) marca como <c>Missing</c> los elementos cuyo archivo ya no está y devuelve a <c>Pending</c> (para que el panel los vuelva a verificar) los que reaparecieron. Corre al arrancar (en segundo plano) y con
/// «Verificar biblioteca». Toma la misma puerta que la importación: nunca corren a la vez. Registra solo conteos.
/// </summary>
public sealed class MediaLibraryMaintenance(IMediaRepository repository, MediaStorage storage, ILogger<MediaLibraryMaintenance> logger) : IMediaLibraryStatus
{
    private readonly object _gate = new();
    private readonly TaskCompletionSource _firstRun = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _quarantinedTotal;

    public Task FirstRun => _firstRun.Task;

    /// <summary>Un único aviso que acumula lo movido a la cuarentena en esta sesión (vacío si no se movió nada).</summary>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            lock (_gate)
            {
                if (_quarantinedTotal == 0) return [];
                return [$"Se movieron {_quarantinedTotal} archivo{(_quarantinedTotal == 1 ? "" : "s")} de la biblioteca de medios que no tenía{(_quarantinedTotal == 1 ? "" : "n")} registro en la base de datos "
                    + $"(¿se restauró un respaldo anterior?) a la carpeta de cuarentena «{storage.QuarantineDir}». No se borró nada: puedes volver a importarlos o devolverlos a «files» con la aplicación cerrada."];
            }
        }
    }

    public async Task<MediaVerifyResult> VerifyAsync(CancellationToken ct)
    {
        await storage.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            storage.EnsureDirectories();
            foreach (var partial in Directory.EnumerateFiles(storage.TmpDir, "*.partial")) TryDelete(partial);

            var items = await repository.AllAsync(ct).ConfigureAwait(false);
            var known = new HashSet<string>(items.Select(i => storage.FilePathFor(i)), StringComparer.OrdinalIgnoreCase);
            var knownThumbs = new HashSet<string>(items.Where(i => i.HasThumbnail).Select(i => storage.ThumbPathFor(i.Id)), StringComparer.OrdinalIgnoreCase);

            var quarantined = 0;
            string? stampDir = null;
            foreach (var file in Directory.EnumerateFiles(storage.FilesDir, "*", SearchOption.AllDirectories).ToList())
            {
                if (known.Contains(file)) continue;
                stampDir ??= Path.Combine(storage.QuarantineDir, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
                if (MoveToQuarantine(file, stampDir)) quarantined++;
            }
            var thumbs = 0;
            foreach (var file in Directory.EnumerateFiles(storage.ThumbsDir, "*.jpg"))
                if (!knownThumbs.Contains(file) && TryDelete(file)) thumbs++;

            var missing = new List<long>(); var restored = new List<long>();
            foreach (var item in items)
            {
                var exists = File.Exists(storage.FilePathFor(item));
                if (!exists && item.Status != MediaStatus.Missing) missing.Add(item.Id);
                else if (exists && item.Status == MediaStatus.Missing) restored.Add(item.Id);
            }
            if (missing.Count > 0) await repository.SetStatusAsync(missing, MediaStatus.Missing, MediaErrorCodes.MissingFile, ct).ConfigureAwait(false);
            if (restored.Count > 0) await repository.SetStatusAsync(restored, MediaStatus.Pending, null, ct).ConfigureAwait(false);
            var totalMissing = items.Count(i => i.Status == MediaStatus.Missing) + missing.Count - restored.Count;
            if (quarantined > 0) lock (_gate) _quarantinedTotal += quarantined;
            logger.LogInformation("Biblioteca verificada: {Checked} elementos, {Missing} faltan, {Restored} reaparecieron, {Quarantined} archivos sin registro movidos a cuarentena, {Thumbs} miniaturas huérfanas borradas",
                items.Count, totalMissing, restored.Count, quarantined, thumbs);
            return new MediaVerifyResult(items.Count, Math.Max(0, totalMissing), restored.Count, quarantined, thumbs);
        }
        finally { storage.Gate.Release(); }
    }

    /// <summary>Al arrancar: nunca lanza ni retrasa nada (todo fallo queda en el registro).</summary>
    public async Task RunAtStartupAsync(CancellationToken ct)
    {
        try { await VerifyAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* apagado */ }
        catch (Exception ex) { logger.LogWarning(ex, "No se pudo verificar la biblioteca de medios al arrancar"); }
        finally { _firstRun.TrySetResult(); }
    }

    /// <summary>Mueve <paramref name="file"/> a <c>&lt;stampDir&gt;\files\…</c> conservando su subcarpeta. Si el destino existe (dos pasadas en el mismo segundo) añade un sufijo: nunca sobrescribe.</summary>
    private bool MoveToQuarantine(string file, string stampDir)
    {
        try
        {
            var relative = Path.GetRelativePath(storage.FilesDir, file);
            var target = Path.Combine(stampDir, "files", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            for (var n = 2; File.Exists(target); n++) target = Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(relative)}.{n}{Path.GetExtension(relative)}");
            File.Move(file, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("No se pudo mover a la cuarentena un archivo sin registro ({Type}); se queda donde está", ex.GetType().Name);
            return false;   // nunca se borra: si no se puede mover, se queda
        }
    }

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
