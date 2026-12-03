import type { MasterMode } from "@/ipc/protocol";

/** Qué capas se ven en cada control maestro (el estado FINAL). Con los botones del panel el cambio se funde (v20, `modeFade.ts`); con atajos globales y emergencia es instantáneo. */
export interface LayerVisibility {
  background: boolean;
  content: boolean;
  overlays: boolean;
  /** Video en primer plano (v18): Live y Freeze lo muestran; Texto limpio, Negro y Logo lo ocultan (y el backend lo pausa). */
  foreground: boolean;
  /** Cortina negra encima de todo (el video de fondo sigue reproduciéndose por debajo). */
  black: boolean;
  logo: boolean;
}

export function visibilityFor(master: MasterMode): LayerVisibility {
  switch (master) {
    case "live":
    // Freeze solo llega aquí si es el PRIMER snapshot (no había nada pintado que conservar): se pinta como Live.
    case "freeze":
      return { background: true, content: true, overlays: true, foreground: true, black: false, logo: false };
    case "clearText":
      return { background: true, content: false, overlays: false, foreground: false, black: false, logo: false };
    case "black":
      return { background: false, content: false, overlays: false, foreground: false, black: true, logo: false };
    case "logo":
      return { background: false, content: false, overlays: false, foreground: false, black: false, logo: true };
  }
}
