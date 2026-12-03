namespace OakProyektor.Core.Output;

/// <summary>
/// Snapshot completo e idempotente de lo que debe mostrar la ventana de salida, en tres capas más los controles maestros:
/// <list type="number">
/// <item><see cref="Background"/>: ninguno | color | imagen | video en bucle.</item>
/// <item><see cref="Content"/>: un slide con bloques de texto y su tema.</item>
/// <item><see cref="Overlays"/>: superposiciones (v15: la alerta, cinta estática o con desplazamiento).</item>
/// </list>
/// <para><b>Controles maestros</b> (<see cref="Master"/>), lo que cada uno hace en la salida (los snapshots llevan siempre TODAS las capas; qué se ve lo decide el modo):
/// <c>Live</c> todas las capas; <c>ClearText</c> solo el fondo (el slide se conserva en el estado y reaparece al volver a Live);
/// <c>Black</c> negro total (el video de fondo sigue reproduciéndose por debajo); <c>Logo</c> la pantalla de logo;
/// <c>Freeze</c>: ver abajo. Cambiar de modo con un atajo global o la emergencia es instantáneo; con los botones del panel se funde (ver «Fundido entre modos»).</para>
/// <para><b>Freeze</b>: la salida DEJA DE APLICAR snapshots nuevos de contenido y fondo (texto, slide, y también el CAMBIO de fondo)
/// y conserva lo que tenía pintado; los snapshots que llegan mientras tanto se guardan y, al salir de Freeze (cualquier otro modo maestro), se aplica el ÚLTIMO.
/// El video de fondo que ya estaba en pantalla SIGUE reproduciéndose (congelar un fotograma parecería un fallo). <b>EXCEPCIÓN (v15): la ALERTA no se congela</b>:
/// mostrarla y, sobre todo, QUITARLA (botón, caducidad del reloj del backend o el atajo global) debe funcionar siempre; si Freeze la retuviera, un aviso quedaría clavado
/// en pantalla sin forma de quitarlo. Freeze sostiene lo que se proyectaba; la alerta es un canal operativo aparte. La emergencia y la política
/// de monitores no dependen de Freeze. Lo implementa la salida (<c>frontend/src/output/freeze.ts</c>) a partir de <see cref="Master"/>; aquí
/// solo viaja el modo y el estado sigue acumulando los cambios.</para>
/// <para><b>Fundido entre modos (v20)</b>: <see cref="MasterFadeMs"/> es la duración del fundido del ÚLTIMO cambio de modo (0 = corte). Solo los botones del panel lo piden; <b>los atajos globales,
/// la emergencia y la pausa de monitores siguen siendo inmediatos</b> (ver <see cref="MasterFade"/>). La salida lo aplica con opacidad (compositor) y la última orden gana.</para>
/// <see cref="Revision"/> solo cuenta cambios de los controles maestros; el orden de los snapshots lo da la secuencia global (<c>seq</c>) del protocolo.
/// <see cref="SchemaVersion"/> versiona la forma del modelo (sube si cambia el significado de un campo; la forma la fija además el test de protocolo).
/// <para><b>Video en primer plano (v18)</b>: <see cref="Foreground"/> es una capa entre el contenido y las superposiciones. Texto limpio, Negro y Logo lo OCULTAN y lo PAUSAN y silencian
/// (conservando la posición: el elemento de la salida sigue montado), y la pausa de la salida también; <b>Freeze NO lo congela</b> (como a la alerta: poder pausar o detener siempre). Reanudar
/// es siempre una acción del operador. El fondo en bucle de debajo no se toca.</para>
/// </summary>
public sealed record OutputState(int SchemaVersion, long Revision, MasterMode Master, BackgroundLayer Background, ContentLayer Content, OverlayLayer Overlays, ForegroundMedia? Foreground = null, int MasterFadeMs = 0)
{
    /// <summary>
    /// 2 (protocolo v13): el <see cref="Slide"/> lleva <c>origin</c> (de qué elemento de una lista viene, o nulo).
    /// 3 (protocolo v15): <c>overlays</c> pasa a <c>{ alert }</c> (antes <c>{ items }</c>, siempre vacío).
    /// 4 (protocolo v18): <c>foreground</c> (video en primer plano o nulo).
    /// </summary>
    public const int CurrentSchemaVersion = 5;      // v20: el slide puede llevar una imagen (diapositiva de presentación)

    /// <summary>¿Este control maestro oculta (y por tanto pausa) el video en primer plano? Freeze no.</summary>
    public static bool MasterHidesForeground(MasterMode master) => master is MasterMode.ClearText or MasterMode.Black or MasterMode.Logo;

    /// <summary>Pone o quita el video en primer plano. Solo toca esa capa: ni el fondo (el video de debajo no se reinicia) ni el contenido ni el modo maestro.</summary>
    public OutputState WithForeground(ForegroundMedia? foreground) => foreground == Foreground ? this : this with { Foreground = foreground };

    /// <summary>Estado inicial: salida en negro, sin contenido.</summary>
    public static OutputState Initial { get; } = new(CurrentSchemaVersion, 0, MasterMode.Black, BackgroundLayer.Empty, ContentLayer.Empty, OverlayLayer.Empty);

    /// <summary>
    /// Aplica un control maestro. Solo cambia el modo: las capas se conservan. Repetir el mismo modo no cambia nada (devuelve la misma instancia).
    /// <paramref name="fadeMs"/> (0 = corte, el valor de los atajos globales y la emergencia) es la duración del fundido que la salida aplica a ESTE cambio (<see cref="MasterFadeMs"/>).
    /// <b>Con fundido, el video en primer plano NO se pausa aquí</b>: la salida baja su audio a la vez que la imagen y la pausa se aplica al terminar el fundido
    /// (<see cref="WithForegroundPausedAfterFade"/>); si el operador vuelve a Live a mitad, esa pausa se cancela.
    /// </summary>
    public OutputState WithMaster(MasterMode master, int fadeMs = 0)
    {
        if (!Enum.IsDefined(master)) throw new ArgumentOutOfRangeException(nameof(master), master, "Modo maestro desconocido");
        if (fadeMs is < 0 or > MasterFade.MaxMs) throw new ArgumentOutOfRangeException(nameof(fadeMs), fadeMs, "Duración de fundido fuera de rango");
        if (master == Master) return this;
        var next = this with { Revision = Revision + 1, Master = master, MasterFadeMs = fadeMs };
        // Texto limpio, Negro y Logo ocultan el video en primer plano: además de ocultarlo se PAUSA (un video oculto que sigue sonando es peor que uno pausado). Volver a Live NO lo reanuda.
        // Con fundido la pausa es DIFERIDA (ver arriba).
        return fadeMs == 0 && MasterHidesForeground(master) && next.Foreground is { Phase: ForegroundPhase.Playing } fg ? next with { Foreground = fg with { Phase = ForegroundPhase.Paused } } : next;
    }

    /// <summary>
    /// Fin del fundido de ocultar: pausa el video en primer plano SOLO si el cambio de modo sigue siendo el mismo (<paramref name="revision"/> = la revisión que dejó ese cambio: cualquier cambio
    /// de modo posterior, p. ej. volver a Live a mitad del fundido, la invalida), el modo sigue ocultando el video y el video sigue sonando. En otro caso devuelve la misma instancia.
    /// </summary>
    public OutputState WithForegroundPausedAfterFade(long revision) =>
        Revision == revision && MasterHidesForeground(Master) && Foreground is { Phase: ForegroundPhase.Playing } fg
            ? this with { Foreground = fg with { Phase = ForegroundPhase.Paused } }
            : this;

    /// <summary>
    /// Cambia el fondo. Un fondo de COLOR o ninguno idéntico al actual no cambia nada. Reaplicar el MISMO medio (imagen o video) cuenta como un reintento:
    /// sube <see cref="BackgroundLayer.Retry"/> para que el estado cambie y la salida pueda volver a intentarlo si había fallado (H2).
    /// NO toca el contenido: cambiar de fondo no reinicia el texto y viceversa.
    /// </summary>
    public OutputState WithBackground(BackgroundLayer background)
    {
        var next = background with { Retry = Background.Retry };
        if (next == Background) return IsMedia(Background) ? WithBackgroundRetry() : this;
        return this with { Background = background with { Retry = 0 } };
    }

    /// <summary>«Reintentar» el fondo actual: sube el contador si es un medio; con otro tipo de fondo no hace nada.</summary>
    public OutputState WithBackgroundRetry() =>
        IsMedia(Background) ? this with { Background = Background with { Retry = Background.Retry + 1 } } : this;

    private static bool IsMedia(BackgroundLayer b) => b.Kind is BackgroundKind.Image or BackgroundKind.Video && b.MediaUrl is not null;

    /// <summary>Muestra un slide (reemplaza al anterior con crossfade). No toca el fondo ni el modo maestro.</summary>
    public OutputState WithSlide(Slide slide, int transitionMs) => this with { Content = new ContentLayer(slide, transitionMs) };

    /// <summary>Pone o quita la alerta (v15). Solo toca <c>overlays</c>: ni el slide (el crossfade se dispara por su id) ni el fondo (el video no se reinicia) ni el modo maestro. Una alerta idéntica no cambia nada.</summary>
    public OutputState WithAlert(AlertOverlay? alert) =>
        Overlays.Alert == alert ? this : this with { Overlays = new OverlayLayer(alert) };

    /// <summary>Quita el slide (queda solo el fondo). Es distinto de <c>ClearText</c>: esto borra el contenido del estado, aquel solo lo oculta. Sin slide no cambia nada.</summary>
    public OutputState WithoutSlide(int transitionMs) =>
        Content.Slide is null ? this : this with { Content = new ContentLayer(null, transitionMs) };
}
