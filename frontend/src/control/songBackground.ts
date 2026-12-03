import type { IpcClient } from "@/ipc/client";
import type { SongBackgroundDto } from "@/ipc/protocol";

/**
 * Manda el fondo propio de una canción a la salida y devuelve el id del comando (para saber si falló). Un fondo de la BIBLIOTECA (`kind: "media"`, v19) va por `media.setBackground`: el backend
 * resuelve la copia local por id y la valida; nunca viaja una ruta. Un fondo heredado por ruta sigue yendo por `output.setBackground`. Quien llama decide CUÁNDO (una sola vez por canción, y
 * nunca para una canción sin fondo: no corta el que ya tenga la salida).
 */
export function sendSongBackground(api: Pick<IpcClient, "send">, bg: SongBackgroundDto, transitionMs: number): string {
  if (bg.kind === "media" && bg.mediaId !== null) return api.send("media.setBackground", { mediaId: bg.mediaId, muted: bg.muted, transitionMs, loop: bg.loop });
  return api.send("output.setBackground", {
    kind: bg.kind === "color" ? "color" : bg.kind === "image" ? "image" : "video",
    path: bg.kind === "color" ? null : bg.path,
    color: bg.color,
    muted: bg.muted,
    transitionMs,
    loop: bg.loop,
  });
}
