import type { PlaylistItemDto } from "@/ipc/protocol";

/** Etiqueta del tipo de un elemento («Video» y «Audio» para los medios). */
export function typeLabel(item: Pick<PlaylistItemDto, "itemType" | "mediaKind">): string {
  if (item.itemType === "media") return item.mediaKind === "audio" ? "Audio" : "Video";
  return item.itemType === "song" ? "Canción" : item.itemType === "passage" ? "Pasaje" : item.itemType === "note" ? "Nota" : item.itemType;
}

const START_TEXT: Record<string, string> = { PLAY: "arranca solo", READY: "queda listo en pausa (▶ para sonar)" };
const END_TEXT: Record<string, string> = { BACK: "al terminar vuelve a lo anterior", STAY: "al terminar se queda", NEXT: "al terminar sigue con el siguiente" };

/** Cómo se comporta un elemento de medio, en una línea para el operador. */
export function mediaSummary(item: Pick<PlaylistItemDto, "startMode" | "onEnd" | "loop">): string {
  return [START_TEXT[item.startMode ?? ""] ?? "", item.loop ? "se repite" : END_TEXT[item.onEnd ?? ""] ?? ""].filter((t) => t !== "").join(" · ");
}

/** Por qué un elemento de medio no se puede reproducir, o null. */
export function mediaProblemText(item: Pick<PlaylistItemDto, "itemType" | "isMissing" | "mediaProblem" | "title">): string | null {
  if (item.itemType !== "media") return null;
  if (item.mediaProblem === "fileMissing") return `El archivo de «${item.title}» ya no está en la biblioteca.`;
  if (item.mediaProblem === "unsupported") return `Este equipo no puede reproducir «${item.title}».`;
  if (item.isMissing) return `Falta el medio «${item.title}»: se borró de la biblioteca.`;
  return null;
}
