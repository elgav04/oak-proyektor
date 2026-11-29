import { useEffect, useState } from "react";
import { ipc } from "@/ipc/instance";
import type { MediaItemDto, MediaItemKind } from "@/ipc/protocol";

/** Lo mínimo del servicio de consulta que necesita el selector (el cliente real, o uno falso en las pruebas). */
export type LibraryApi = { request: (type: "media.list", payload: { folderId: null; onlyUnfiled: false; kind: null; query: null; limit: number }) => Promise<{ items: MediaItemDto[] }> };

/**
 * Elementos de la biblioteca de los tipos pedidos (una sola consulta `media.list` al montar; el carril lento no se toca: es una lectura). Solo muestra lo que se puede usar ahora (sin los marcados
 * «no soportado» ni «falta el archivo»). Sin estado de negocio: la biblioteca es del backend. `error` = no se pudo leer (el selector lo dice y no ofrece nada).
 */
export function useLibraryItems(kinds: readonly MediaItemKind[], api: LibraryApi = ipc): { items: MediaItemDto[]; loaded: boolean; error: boolean } {
  const [state, setState] = useState<{ items: MediaItemDto[]; loaded: boolean; error: boolean }>({ items: [], loaded: false, error: false });
  const key = kinds.join(",");
  useEffect(() => {
    let alive = true;
    api.request("media.list", { folderId: null, onlyUnfiled: false, kind: null, query: null, limit: 500 }).then(
      (reply) => {
        if (alive) setState({ items: reply.items.filter((i) => kinds.includes(i.kind) && i.status !== "unsupported" && i.status !== "missing"), loaded: true, error: false });
      },
      () => { if (alive) setState({ items: [], loaded: true, error: true }); },
    );
    return () => { alive = false; };
  }, [key, api]);
  return state;
}

/** Selector de un medio de la biblioteca. `value` nulo = ninguno elegido. */
export function LibraryPicker({ kinds, value, onChange, label, api }: { kinds: readonly MediaItemKind[]; value: number | null; onChange: (id: number | null) => void; label: string; api?: LibraryApi }) {
  const { items, loaded, error } = useLibraryItems(kinds, api);
  if (error) return <p className="text-xs text-red-700">No se pudo leer la biblioteca de medios.</p>;
  const known = value === null || items.some((i) => i.id === value);
  return (
    <select
      className="h-10 max-w-80 rounded-md border-2 p-2"
      aria-label={label}
      value={value ?? ""}
      disabled={!loaded}
      onChange={(ev) => { onChange(ev.target.value === "" ? null : Number(ev.target.value)); }}
    >
      <option value="">{loaded ? (items.length === 0 ? "(la biblioteca no tiene nada que usar)" : "Elige un medio…") : "Cargando…"}</option>
      {!known && <option value={String(value)}>(medio que ya no está disponible)</option>}
      {items.map((i) => <option key={i.id} value={i.id}>{i.name}</option>)}
    </select>
  );
}
