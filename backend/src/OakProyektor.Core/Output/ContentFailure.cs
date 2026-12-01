namespace OakProyektor.Core.Output;

/// <summary>Por qué la salida no pudo mostrar la imagen de una diapositiva (v20). La salida manda el CÓDIGO; el texto para el operador lo pone el backend (<see cref="ContentFailures.Describe"/>).</summary>
public enum ContentFailureReason
{
    /// <summary>El archivo existe pero no se pudo decodificar (dañado, o sin memoria para decodificarlo).</summary>
    DecodeFailed,
    /// <summary>La imagen no llegó a cargar a tiempo (archivo borrado o unidad atascada).</summary>
    LoadTimeout,
}

public static class ContentFailures
{
    /// <summary>El texto del aviso. Lleva la POSICIÓN de la diapositiva (desde 1), nunca el nombre del archivo ni de la presentación.</summary>
    public static string Describe(ContentFailureReason reason, int? slideNumber)
    {
        var which = slideNumber is { } n and > 0 ? $"la diapositiva {n}" : "la diapositiva";
        var what = reason switch
        {
            ContentFailureReason.DecodeFailed => "el archivo no está o está dañado.",
            ContentFailureReason.LoadTimeout => "no cargó a tiempo (¿se borró el archivo o la unidad está lenta?).",
            _ => "falló la carga.",
        };
        return $"No se pudo mostrar {which}: {what} La salida sigue mostrando lo anterior.";
    }
}
