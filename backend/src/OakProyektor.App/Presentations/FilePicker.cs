using Microsoft.Extensions.Logging;
using OakProyektor.Ipc;
using OakProyektor.Ipc.Messages;
using Photino.NET;

namespace OakProyektor.App.Presentations;

/// <summary>El diálogo nativo para elegir el archivo de una presentación (la página no obtiene rutas reales). Devuelve nulo si el operador cancela.</summary>
internal interface IFilePicker
{
    Task<string?> PickPresentationAsync(CancellationToken ct);
}

/// <summary>
/// Diálogo de Photino (<c>ShowOpenFile</c>, que se despacha al hilo de UI y vuelve cuando el operador cierra el diálogo; el hilo de UI sigue procesando mensajes, así que la salida no se congela). Se llama desde un hilo
/// del pool, NUNCA desde el de UI ni desde un carril de entrada (el diálogo puede tardar minutos).
/// </summary>
internal sealed class PhotinoFilePicker(PhotinoWindow main) : IFilePicker
{
    public Task<string?> PickPresentationAsync(CancellationToken ct) => Task.Run(() =>
    {
        var chosen = main.ShowOpenFile("Elegir presentación", null, false, [("Presentaciones", ["pptx", "ppt", "pdf"])]);
        return chosen is { Length: > 0 } ? chosen[0] : null;
    }, CancellationToken.None);
}