using Microsoft.Extensions.Logging;
using OakProyektor.App.Media;
using OakProyektor.Data.Presentations;

namespace OakProyektor.App.Presentations;

/// <summary>
/// Recolecta lo que NINGUNA presentación usa (imágenes y originales de versiones anteriores o de presentaciones borradas) y borra sus archivos (docs/DISENO_PRESENTACIONES.md §3.6). Es una eliminación EXPLÍCITA de datos que
/// el usuario pidió (borrar o actualizar), no una limpieza silenciosa de <c>files\</c>: el mantenimiento de la biblioteca sigue sin borrar nunca nada. Lo que la salida muestra o precarga (<c>protectedShas</c>) no se toca; una
/// imagen de la biblioteca (<c>Source = 'IMPORT'</c>) jamás entra. Toma la puerta de la biblioteca (no corre a la vez que una importación ni el mantenimiento); <see cref="CollectLockedAsync"/> es para quien YA la tiene.
/// </summary>
public sealed class PresentationFileCollector(IPresentationRepository repository, MediaStorage storage, ILogger<PresentationFileCollector> logger, Func<IReadOnlySet<string>>? protectedShas = null)
{
    public async Task<int> CollectAsync(CancellationToken ct)
    {
        try
        {
            await storage.Gate.WaitAsync(ct).ConfigureAwait(false);
            try { return await CollectLockedAsync(ct).ConfigureAwait(false); }
            finally { storage.Gate.Release(); }
        }
        catch (OperationCanceledException) { return 0; }
    }

    /// <summary>Con la puerta ya tomada. Nunca lanza: todo fallo queda en el registro.</summary>
    public async Task<int> CollectLockedAsync(CancellationToken ct)
    {
        try
        {
            var rows = await repository.CollectUnreferencedAsync(protectedShas?.Invoke() ?? new HashSet<string>(), ct).ConfigureAwait(false);
            foreach (var r in rows)
            {
                TryDelete(storage.FilePathFor(r.Sha256, r.Ext));
                if (r.HadThumbnail) TryDelete(storage.ThumbPathFor(r.MediaId));
            }
            return rows.Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("No se pudo recolectar archivos de presentaciones ({Type})", ex.GetType().Name);
            return 0;
        }
    }

    private void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("No se pudo borrar un archivo recolectado ({Type})", ex.GetType().Name); }
    }
}

/// <summary>
/// Lo que las presentaciones hacen al ARRANCAR (en segundo plano, nunca retrasa nada y nunca lanza): barrer los PowerPoint propios huérfanos y las carpetas temporales de importaciones interrumpidas, y recolectar lo que ninguna
/// presentación usa. La aplicación arranca y funciona igual sin PowerPoint y con el conversor ausente: aquí no se necesita ninguno de los dos.
/// </summary>
public sealed class PresentationStartup(PowerPointOrphanSweeper sweeper, PresentationFileCollector collector, MediaStorage storage, ILogger<PresentationStartup> logger)
{
    public async Task RunAsync(Task? afterMediaMaintenance, CancellationToken ct)
    {
        try
        {
            sweeper.Sweep(storage.TmpDir);                       // lo primero: un PowerPoint huérfano no debe seguir ahí mientras el operador intenta abrir el suyo
            if (afterMediaMaintenance is not null) await afterMediaMaintenance.WaitAsync(ct).ConfigureAwait(false);   // la recolección espera al mantenimiento (comparten la puerta, pero así no se pisan al arrancar)
            await collector.CollectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* apagado */ }
        catch (Exception ex) { logger.LogWarning(ex, "Falló la limpieza de presentaciones al arrancar"); }
    }
}
