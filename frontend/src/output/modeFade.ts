import type { CSSProperties } from "react";
import { useState } from "react";
import type { MasterMode } from "@/ipc/protocol";
import { EASE_IN, EASE_OUT } from "./easing";

/**
 * Fundido entre controles maestros (v20), PURO y sin temporizadores: todo es opacidad con transiciones de CSS (compositor), así que la última orden gana por construcción: un cambio de modo a mitad
 * de un fundido solo cambia el DESTINO de la transición en curso (el navegador parte del valor actual: sin saltos ni parpadeos) y nunca se encolan fundidos.
 *
 * `ms` = `OutputState.masterFadeMs` (lo decide el backend: 0 = corte, que es lo que piden los atajos globales, la emergencia y la pausa de monitores; la salida no tiene forma de forzar un fundido).
 * Curvas: ease-out al ENTRAR (aparece lo nuevo) y ease-in al SALIR.
 *
 * Qué hace cada capa:
 *  - Cortinas de Negro y Logo: la que entra sube su opacidad (z-index por encima); la que sale baja (o, si sale hacia la otra cortina, se queda opaca hasta que la nueva termina y se quita de golpe).
 *  - Contenido y superposiciones: con Texto limpio funden su opacidad; con Negro o Logo NO funden (las cubre la cortina) y solo se ocultan al terminar el fundido de la cortina.
 *  - Video en primer plano: igual que el contenido para la imagen; además su AUDIO baja a la vez y la pausa llega al terminar (ver `foreground/player.ts` y `OutputState.WithForegroundPausedAfterFade`).
 */


const isVisibleMode = (m: MasterMode): boolean => m === "live" || m === "freeze";
const isCurtain = (m: MasterMode): boolean => m === "black" || m === "logo";

/** El cambio de modo en curso: de qué modo venimos, a cuál vamos y cuánto dura el fundido (0 = corte). */
export interface ModeTransition {
  prev: MasterMode;
  next: MasterMode;
  ms: number;
}

/**
 * Recuerda el último cambio de modo: solo se actualiza cuando CAMBIA el modo (un snapshot con otro texto repite el mismo par y los estilos no se reevalúan: nada se vuelve a animar).
 * Patrón «estado derivado durante el render»: el nuevo estilo se pinta en el mismo commit que el snapshot.
 */
export function useModeTransition(master: MasterMode, fadeMs: number): ModeTransition {
  const [t, setT] = useState<ModeTransition>({ prev: master, next: master, ms: 0 });
  if (t.next !== master) {
    const next: ModeTransition = { prev: t.next, next: master, ms: Math.max(0, Number.isFinite(fadeMs) ? Math.round(fadeMs) : 0) };
    setT(next);
    return next;
  }
  return t;
}

/** Contenido y superposiciones (capas 2 y 3). Sin fundido devuelve el comportamiento de siempre: `visibility` al instante. */
export function layerStyle(t: ModeTransition): CSSProperties {
  const { prev, next, ms } = t;
  if (isVisibleMode(next)) {
    return { visibility: "visible", opacity: 1, transition: ms > 0 && prev === "clearText" ? `opacity ${String(ms)}ms ${EASE_OUT}` : "none" };
  }
  if (next === "clearText") {
    if (ms > 0 && isVisibleMode(prev)) return { visibility: "hidden", opacity: 0, transition: `opacity ${String(ms)}ms ${EASE_IN}, visibility 0s linear ${String(ms)}ms` };
    return { visibility: "hidden", opacity: 0, transition: "none" };
  }
  // Negro o Logo: la cortina cubre; la capa sigue visible y opaca hasta que termina el fundido.
  if (ms > 0 && isVisibleMode(prev)) return { visibility: "hidden", opacity: 1, transition: `visibility 0s linear ${String(ms)}ms` };
  return { visibility: "hidden", opacity: prev === "clearText" ? 0 : 1, transition: "none" };
}

/** Cómo debe tratar el reproductor del video en primer plano este cambio: duración y si la IMAGEN también funde (con Texto limpio sí; con una cortina la cubre la cortina). */
export interface ForegroundFade {
  ms: number;
  image: boolean;
}

export function foregroundFade(t: ModeTransition): ForegroundFade {
  const { prev, next, ms } = t;
  if (ms <= 0) return { ms: 0, image: false };
  const hiding = isVisibleMode(prev) && !isVisibleMode(next);
  const showing = !isVisibleMode(prev) && isVisibleMode(next);
  if (hiding) return { ms, image: next === "clearText" };
  if (showing) return { ms, image: prev === "clearText" };
  return { ms: 0, image: false };
}

/**
 * Una cortina (`which`): visibilidad, opacidad, transición y z-index. `nullState` = todavía no hay estado (la cortina negra cubre).
 * Las cortinas están SIEMPRE en el árbol (con `display` del CSS): una transición de opacidad no corre desde un elemento con `display: none`, así que se ocultan con `visibility` + `opacity`.
 */
export function curtainStyle(which: "black" | "logo", t: ModeTransition, nullState = false): CSSProperties {
  const { prev, next, ms } = t;
  const shown = nullState ? which === "black" : next === which;
  if (ms <= 0 || nullState) return { visibility: shown ? "visible" : "hidden", opacity: shown ? 1 : 0, transition: "none", zIndex: 4 };
  const involved = prev === which || next === which;
  if (!involved) return { visibility: "hidden", opacity: 0, transition: "none", zIndex: 4 };
  const msText = String(ms);
  if (shown) {
    // Entra: sube su opacidad por encima de todo.
    return { visibility: "visible", opacity: 1, transition: "none", zIndex: 5, ...(prev === which ? {} : { transition: `opacity ${msText}ms ${EASE_OUT}` }) };
  }
  if (isCurtain(next)) {
    // Sale hacia la OTRA cortina: se queda opaca (la nueva sube por encima) y se quita de golpe al terminar, sin que se vea el fondo entre las dos.
    return { visibility: "hidden", opacity: 0, transition: `opacity 0s linear ${msText}ms, visibility 0s linear ${msText}ms`, zIndex: 4 };
  }
  // Sale hacia Live, Freeze o Texto limpio: baja su opacidad (ease-in) y revela lo de debajo.
  return { visibility: "hidden", opacity: 0, transition: `opacity ${msText}ms ${EASE_IN}, visibility 0s linear ${msText}ms`, zIndex: 5 };
}
