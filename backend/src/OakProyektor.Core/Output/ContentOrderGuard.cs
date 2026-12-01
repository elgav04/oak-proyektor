namespace OakProyektor.Core.Output;

/// <summary>
/// Regla de «la última intención del operador gana» para el CONTENIDO de la salida, por NÚMERO DE LLEGADA (<c>IpcEnvelope.Order</c>: lo asigna el enrutador al recibir el mensaje). Hace falta porque
/// <c>presentation.show</c> va por el carril LENTO (valida los archivos en disco) y <c>output.clearContent</c> (Esc) por el carril EN VIVO: sin esta guarda, «Enter y enseguida Esc» podía terminar con la
/// diapositiva en pantalla, porque el <c>show</c> numerado ANTES de la Esc se procesaba DESPUÉS. Todo cambio de contenido (<c>output.showContent</c>, <c>output.clearContent</c>, <c>presentation.show</c>,
/// <c>presentation.goto</c>) pasa por <see cref="TryAdmit"/>: solo se aplica el de número más alto visto hasta ahora; uno más antiguo se IGNORA. Los mensajes del MISMO carril llegan en orden, así que
/// para ellos no cambia nada. Mismo principio que <see cref="TransportOrder"/> y <see cref="AlertEngine"/>. NO es seguro entre hilos: lo llama quien ya tiene su candado.
/// </summary>
public sealed class ContentOrderGuard
{
    private long _latest;

    /// <summary>El número más alto aplicado hasta ahora (0 = ninguno).</summary>
    public long Latest => _latest;

    /// <summary>¿Puede aplicarse un cambio de contenido con este número? Si puede, lo registra; si hubo uno posterior ya aplicado, se ignora.</summary>
    public bool TryAdmit(long order)
    {
        if (order < _latest) return false;
        _latest = order;
        return true;
    }
}

/// <summary>
/// Los cambios de contenido de la salida con su guarda: lo ÚNICO que <c>OutputController</c> hace con el contenido (bajo su candado) y que el simulacro de las pruebas comparte, para que una carrera entre carriles
/// se pruebe sobre el mismo código. Devuelven el estado nuevo, o <c>null</c> si el cambio se ignoró por llegar DESPUÉS de uno posterior ya aplicado.
/// </summary>
public static class ContentChanges
{
    public static OutputState? Show(OutputState state, ContentOrderGuard guard, long order, Slide slide, int transitionMs) =>
        guard.TryAdmit(order) ? state.WithSlide(slide, transitionMs) : null;

    public static OutputState? Clear(OutputState state, ContentOrderGuard guard, long order, int transitionMs) =>
        guard.TryAdmit(order) ? state.WithoutSlide(transitionMs) : null;
}
