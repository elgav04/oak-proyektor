import type { OutputStateChangedPayload, PresentationImportFinishedPayload, PresentationSlideDto, PresentationWarningDto, SlideOrigin } from "@/ipc/protocol";
import { isTypingTarget, type KeyInput, type KeyTarget } from "../shortcuts";

/** Funciones PURAS de la pestaña «Presentaciones» y del control remoto (clicker). Nada de estado de negocio: todo se deriva de lo que confirma el backend. */

/** Qué diapositiva de qué presentación está en la salida, derivado del slide CONFIRMADO (`image.presentationId` + `image.index`): sobrevive a recargar el panel y no depende de ninguna marca propia. */
export interface LivePresentation {
  presentationId: number;
  index: number;
  /** El elemento de la lista de donde viene (nulo si se abrió desde la pestaña «Presentaciones»). */
  origin: SlideOrigin | null;
}

export function liveFromOutput(output: OutputStateChangedPayload | null): LivePresentation | null {
  const slide = output?.state.content.slide;
  const image = slide?.image;
  if (!slide || !image) return null;
  return { presentationId: image.presentationId, index: image.index, origin: slide.origin };
}

/** ¿Se está viendo la diapositiva? (ventana abierta, sin pausa, modo Live): si no, la presentación sigue «en vivo» para el control remoto pero la insignia dice por qué no se ve. */
export function isShowing(output: OutputStateChangedPayload | null): boolean {
  return !!output && output.window.isOpen && !output.window.isPaused && output.state.master === "live";
}

/** La diapositiva siguiente (`direction` = 1) o anterior (−1) que SÍ tiene imagen, a partir de `from`; nulo si no hay más en esa dirección (las que faltan se saltan). */
export function nextAvailable(slides: readonly Pick<PresentationSlideDto, "missing">[], from: number, direction: 1 | -1): number | null {
  for (let i = from + direction; i >= 0 && i < slides.length; i += direction) if (!slides[i]?.missing) return i;
  return null;
}

/** La primera o la última diapositiva con imagen; nulo si no queda ninguna. */
export function edgeAvailable(slides: readonly Pick<PresentationSlideDto, "missing">[], which: "first" | "last"): number | null {
  return which === "first" ? nextAvailable(slides, -1, 1) : nextAvailable(slides, slides.length, -1);
}

export type ClickerAction = "next" | "prev" | "first" | "last";

/**
 * Las teclas del control remoto (clicker) y del teclado para pasar de diapositiva: Av Pág / Re Pág y las flechas →/←, y Fin/Inicio. Sin modificadores (Ctrl/Alt/Mayús/Meta nunca: Ctrl+Alt+Shift+… son los globales del backend
 * y Ctrl+→/← es «elemento siguiente» de la lista). Con el foco en un cuadro de texto no se interpreta nada. Un clicker de presentador envía exactamente Av Pág / Re Pág (algunos, flechas o Intro: Intro no se usa).
 */
export function matchClickerKey(event: KeyInput, target: KeyTarget | null | undefined): ClickerAction | null {
  if (event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return null;
  if (isTypingTarget(target)) return null;
  switch (event.key) {
    case "ArrowRight":
    case "PageDown":
      return "next";
    case "ArrowLeft":
    case "PageUp":
      return "prev";
    case "Home":
      return "first";
    case "End":
      return "last";
    default:
      return null;
  }
}

/** Tamaño legible (MiB con un decimal). */
export function formatMiB(bytes: number | null): string {
  if (bytes === null) return "—";
  return `${(bytes / (1024 * 1024)).toFixed(1)} MiB`;
}

/** Un aviso de una importación que salió bien, en español. */
export function warningText(w: PresentationWarningDto): string {
  if (w.code === "hiddenSkipped") return w.count === 1 ? "Se omitió 1 diapositiva oculta." : `Se omitieron ${String(w.count)} diapositivas ocultas.`;
  if (w.code === "pagesReplaced") return w.count === 1 ? "1 página no se pudo convertir y salió en gris: revísala." : `${String(w.count)} páginas no se pudieron convertir y salieron en gris: revísalas.`;
  return `Aviso: ${w.code}.`;
}

/** El mensaje de un fallo de importación. El backend ya manda el texto en español (con el texto acordado para PowerPoint abierto); esto solo cubre un mensaje ausente. */
export function importErrorText(code: string | null, message: string | null): string {
  if (message && message.trim() !== "") return message;
  switch (code) {
    case "presentation.powerPointBusy":
      return "PowerPoint está abierto. Cierra PowerPoint (guarda tus cambios) y vuelve a importar.";
    case "presentation.passwordProtected":
      return "El archivo está protegido con contraseña. Quita la protección o expórtalo a PDF sin contraseña.";
    case "presentation.corrupt":
      return "El archivo está dañado o incompleto.";
    case "presentation.tooLarge":
      return "El archivo es demasiado grande.";
    case "presentation.workerUnavailable":
      return "El conversor de presentaciones no está disponible. Exporta la presentación a PDF desde PowerPoint (Archivo → Exportar → PDF) e impórtala.";
    case "media.cancelled":
      return "Importación cancelada. No se cambió nada.";
    default:
      return "No se pudo importar la presentación.";
  }
}

export interface ImportOutcome {
  kind: "ok" | "already" | "decision" | "cancelled" | "error";
  text: string;
  warnings: string[];
}

/** Lo que el panel le dice al operador al terminar una importación. */
export function describeFinished(p: PresentationImportFinishedPayload): ImportOutcome {
  const warnings = p.warnings.map(warningText);
  if (p.ok && p.alreadyImported) return { kind: "already", text: "Esa presentación ya estaba importada.", warnings };
  if (p.ok) return { kind: "ok", text: `Importada: ${String(p.slideCount)} diapositiva${p.slideCount === 1 ? "" : "s"}.`, warnings };
  if (p.decision) return { kind: "decision", text: p.errorMessage ?? "Ya hay una presentación parecida.", warnings };
  if (p.errorCode === "media.cancelled") return { kind: "cancelled", text: importErrorText(p.errorCode, p.errorMessage), warnings };
  return { kind: "error", text: importErrorText(p.errorCode, p.errorMessage), warnings };
}

/** Fracción 0–1 del avance de una importación, o nulo si no se sabe (la barra queda «indeterminada»). */
export function progressFraction(done: number, total: number): number | null {
  return total > 0 ? Math.min(1, Math.max(0, done / total)) : null;
}

/** El aviso de borrado: las listas donde está la presentación (nombre y fecha; nunca contenido). */
export function deleteWarning(lists: readonly { name: string; serviceDate: string | null }[]): string | null {
  if (lists.length === 0) return null;
  const names = lists.map((l) => (l.serviceDate ? `«${l.name}» (${l.serviceDate})` : `«${l.name}»`)).join(", ");
  return lists.length === 1 ? `Está en la lista ${names}: ahí quedará como «Falta».` : `Está en ${String(lists.length)} listas: ${names}. En todas quedará como «Falta».`;
}
