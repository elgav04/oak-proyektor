import { useEffect } from "react";
import { matchClickerKey } from "./model";
import type { PresentationsController } from "./controller";

/**
 * El control remoto (clicker) y las flechas, desde CUALQUIER pestaña: mientras haya una presentación EN VIVO y SE VEA (el estado confirmado trae una diapositiva con imagen, la ventana abierta, sin pausa y en modo Live), Av Pág / Re Pág, →/←, Inicio y Fin pasan de diapositiva.
 * Se escucha en la fase de CAPTURA y se detiene la pulsación (`stopImmediatePropagation`) para que la pestaña que esté abierta no la atienda también: sin esto, → en la pestaña de la Biblia pasaría de página del pasaje y en la de
 * canciones, de diapositiva de la canción (las teclas coinciden), y la presentación no avanzaría o avanzaría a la vez que otra cosa. Con Ctrl/Alt/Mayús no se interpreta nada (Ctrl+→ sigue siendo «elemento siguiente» de la lista y
 * los globales Ctrl+Alt+Shift+… son del backend) y con el foco en un cuadro de texto tampoco. En cuanto la presentación se quita (Esc, otro contenido) o se oculta (Texto limpio, Negro, Logo, pausa de la salida) las teclas vuelven a ser de cada pestaña.
 */
export function usePresentationClicker(controller: PresentationsController): void {
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent): void => {
      if (!controller.visible()) return;
      const target = event.target instanceof Element ? (event.target as HTMLElement) : null;
      const action = matchClickerKey(event, target);
      if (!action) return;
      event.preventDefault();
      event.stopImmediatePropagation();
      void controller.clicker(action);
    };
    // Esc (en cualquier pestaña) quita la diapositiva: lo que estuviera por enviarse de una ráfaga se descarta para que no reaparezca. No se detiene: cada pestaña manda su propio `output.clearContent`.
    const onEscape = (event: KeyboardEvent): void => {
      if (event.key === "Escape" && !event.ctrlKey && !event.altKey && !event.metaKey && controller.live()) controller.noteCleared();
    };
    // Soltar un archivo sobre la ventana haría que el navegador lo ABRA y reemplace el panel entero: se impide siempre; y se explica cómo importarlo.
    const onDragOver = (event: DragEvent): void => { if (event.dataTransfer?.types.includes("Files")) event.preventDefault(); };
    const onDrop = (event: DragEvent): void => {
      if (!event.dataTransfer?.types.includes("Files")) return;
      event.preventDefault();
      controller.droppedFile(event.dataTransfer.files[0]?.name ?? "el archivo");
    };
    window.addEventListener("keydown", onKeyDown, true);
    window.addEventListener("keydown", onEscape, true);
    window.addEventListener("dragover", onDragOver);
    window.addEventListener("drop", onDrop);
    return () => {
      window.removeEventListener("keydown", onKeyDown, true);
      window.removeEventListener("keydown", onEscape, true);
      window.removeEventListener("dragover", onDragOver);
      window.removeEventListener("drop", onDrop);
    };
  }, [controller]);
}