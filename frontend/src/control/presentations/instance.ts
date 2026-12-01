import { ipc } from "@/ipc/instance";
import { useControlStore } from "../store";
import { createPresentationsController, type PresentationsController } from "./controller";

let controller: PresentationsController | null = null;

/**
 * Controlador único de las presentaciones. Vive mientras vive la página: cambiar de pestaña no pierde una importación en curso ni lo cargado, y el control remoto (clicker) funciona desde cualquier pestaña.
 * Qué presentación y qué diapositiva están en vivo se deriva SIEMPRE del estado de la salida que confirma el backend, así que tras recargar el panel (Ctrl+Alt+Shift+R) se recupera solo.
 */
export function getPresentationsController(): PresentationsController {
  if (!controller) {
    controller = createPresentationsController({ api: ipc, getOutput: () => useControlStore.getState().output });
    controller.init();
  }
  return controller;
}