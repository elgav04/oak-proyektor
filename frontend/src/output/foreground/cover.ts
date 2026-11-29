import { useEffect, useState } from "react";
import type { OutputState } from "@/ipc/protocol";
import { visibilityFor } from "../visibility";

/**
 * ¿El video en primer plano cubre ahora TODA la pantalla y pidió pausar el fondo? (v19). Es verdad solo si el backend marcó `pauseBackground` (ajuste activo al cargarlo y `backdrop: black`, que
 * pinta un negro opaco detrás de las franjas) y el control maestro lo muestra. Con Texto limpio, Negro o Logo el video se oculta y se pausa: el fondo vuelve a correr.
 */
export function coversBackground(state: OutputState | null): boolean {
  const fg = state?.foreground;
  if (!state || !fg || !fg.pauseBackground) return false;
  return visibilityFor(state.master).foreground;
}

/** Margen tras el fundido de entrada: el video ya es opaco antes de pausar el fondo (si no, se vería un fotograma congelado a través del fundido). */
export const COVER_SETTLE_MS = 80;

/**
 * `covers` convertido en «suspender el fondo»: se suspende UNA VEZ pasado el fundido de entrada del video, y se reanuda al instante en cuanto deja de cubrir (empieza el fundido de salida
 * o se oculta): el fondo ya corre cuando el video se desvanece, sin hueco.
 */
export function useBackgroundSuspended(covers: boolean, fadeInMs: number): boolean {
  const [suspended, setSuspended] = useState(false);
  useEffect(() => {
    if (!covers) {
      setSuspended(false);
      return;
    }
    const timer = setTimeout(() => { setSuspended(true); }, Math.max(0, fadeInMs) + COVER_SETTLE_MS);
    return () => { clearTimeout(timer); };
  }, [covers, fadeInMs]);
  return covers && suspended;
}
