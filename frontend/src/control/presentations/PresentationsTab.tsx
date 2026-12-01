import { useEffect, useRef, useState } from "react";
import { useStore } from "zustand";
import { Button } from "@/components/ui/button";
import type { OutputStateChangedPayload, PresentationItemDto } from "@/ipc/protocol";
import { visibilityStatus } from "../bible/liveStatus";
import type { PresentationsController } from "./controller";
import { formatMiB, liveFromOutput, nextAvailable, progressFraction } from "./model";

const PHASE_TEXT: Record<string, string> = { empezando: "Empezando…", copiando: "Copiando el archivo…", convirtiendo: "Convirtiendo diapositivas…", guardando: "Guardando…" };
const OUTCOME_CLASS = { ok: "border-green-700 bg-green-50 text-green-950", already: "border-blue-700 bg-blue-50 text-blue-950", decision: "border-amber-600 bg-amber-100 text-amber-950", cancelled: "border-neutral-500 bg-neutral-100 text-neutral-900", error: "border-red-700 bg-red-50 text-red-950" } as const;

function Row({ item, selected, live, controller, connected, canRerender }: { item: PresentationItemDto; selected: boolean; live: boolean; controller: PresentationsController; connected: boolean; canRerender: boolean }) {
  const [renaming, setRenaming] = useState<string | null>(null);
  return (
    <li
      data-testid="presentation-row" data-presentation-id={item.id} data-selected={selected ? "true" : undefined} data-live={live ? "true" : undefined}
      className={`flex items-center gap-3 rounded-md border px-2 py-2 ${selected ? "border-blue-700 bg-blue-50" : "bg-white"} ${live ? "border-l-8 border-l-red-600" : ""}`}
    >
      <button type="button" className="flex min-w-0 flex-1 items-center gap-3 text-left" onClick={() => { controller.select(item.id); }}>
        <span className="flex h-[54px] w-24 shrink-0 items-center justify-center overflow-hidden rounded bg-neutral-200 text-neutral-500" aria-hidden="true">
          {item.thumbnailUrl ? <img src={item.thumbnailUrl} alt="" className="h-full w-full object-contain" loading="lazy" /> : "▭"}
        </span>
        <span className="min-w-0 flex-1">
          {renaming !== null ? (
            <input
              autoFocus className="h-8 w-full rounded border-2 px-2" aria-label="Título" value={renaming}
              onClick={(e) => { e.stopPropagation(); }}
              onChange={(e) => { setRenaming(e.target.value); }}
              onKeyDown={(e) => { e.stopPropagation(); if (e.key === "Enter") { controller.rename(item, renaming); setRenaming(null); } else if (e.key === "Escape") setRenaming(null); }}
              onBlur={() => { setRenaming(null); }}
            />
          ) : (
            <span className="block truncate font-semibold" title={item.title}>{item.title}{live ? " · EN PANTALLA" : ""}</span>
          )}
          <span className="block truncate text-xs text-neutral-600">
            {item.slideCount} diapositiva{item.slideCount === 1 ? "" : "s"} · {item.sourceType.toUpperCase()} · {formatMiB(item.imagesBytes)}
            {item.skippedHidden > 0 ? ` · ${String(item.skippedHidden)} oculta${item.skippedHidden === 1 ? "" : "s"} omitida${item.skippedHidden === 1 ? "" : "s"}` : ""}
          </span>
          {item.missingSlides > 0 && <span className="block text-xs font-semibold text-red-700" data-testid="missing-slides">Faltan {item.missingSlides} imagen{item.missingSlides === 1 ? "" : "es"}{item.originalMissing ? " y no está el original" : ": usa «Volver a convertir»"}</span>}
        </span>
      </button>
      <div className="flex shrink-0 items-center gap-2">
        <Button size="sm" disabled={!connected || item.slideCount - item.missingSlides === 0} title="Proyectar desde la primera diapositiva" onClick={() => { controller.open(item.id, null); }}>▶ Proyectar</Button>
        <Button size="sm" variant="outline" disabled={!connected || item.originalMissing || !canRerender} title="Volver a convertir desde el original conservado" onClick={() => { controller.rerender(item); }}>Reconvertir</Button>
        <Button size="sm" variant="outline" disabled={!connected} aria-label={`Renombrar ${item.title}`} onClick={() => { setRenaming(item.title); }}>✎</Button>
        <Button size="sm" variant="outline" disabled={!connected} aria-label={`Borrar ${item.title}`} onClick={() => { controller.requestDelete(item); }}>✕</Button>
      </div>
    </li>
  );
}

/**
 * Pestaña «Presentaciones»: importar (diálogo de archivos, con avance por diapositiva y Cancelar), la biblioteca de presentaciones y la cuadrícula de miniaturas de la seleccionada con la diapositiva EN PANTALLA marcada y la
 * SIGUIENTE visible. Sin estado de negocio: todo sale de `presentation.*` y de lo que confirma el backend. Las flechas / Av Pág / Re Pág / Inicio / Fin pasan de diapositiva desde cualquier pestaña (ver `clicker.ts`).
 */
export function PresentationsTab({ controller, connected, output = null }: { controller: PresentationsController; connected: boolean; output?: OutputStateChangedPayload | null }) {
  const s = useStore(controller.store);
  const [path, setPath] = useState("");
  const searchRef = useRef<HTMLInputElement>(null);

  useEffect(() => { controller.refresh(); }, [controller]);

  const live = liveFromOutput(output);
  const selected = s.items.find((i) => i.id === s.selectedId) ?? null;
  const detail = selected ? s.details[selected.id] : undefined;
  const liveHere = live !== null && selected !== null && live.presentationId === selected.id;
  const liveIndex = liveHere ? live.index : null;
  const nextIndex = detail && liveIndex !== null ? nextAvailable(detail.slides, liveIndex, 1) : null;
  const status = output ? visibilityStatus(output) : null;
  const importing = s.import.running;
  const fraction = progressFraction(s.import.done, s.import.total);
  const powerPoint = s.capabilities?.powerPoint;
  const ppt = s.capabilities?.pdf === false ? "El conversor no está disponible: no se pueden importar presentaciones." : powerPoint?.state === "available" ? `PowerPoint ${powerPoint.version ?? ""} detectado.` : "No hay PowerPoint: solo se pueden importar PDF (en PowerPoint: Archivo → Exportar → PDF).";

  // Teclas propias de esta pestaña (las de pasar de diapositiva son globales, ver clicker.ts): Enter proyecta la seleccionada desde el principio, Esc quita lo proyectado, «/» busca.
  useEffect(() => {
    const onKey = (e: KeyboardEvent): void => {
      const el = e.target instanceof Element ? (e.target as HTMLElement) : null;
      if (e.ctrlKey || e.altKey || e.metaKey) return;
      if (el && ["INPUT", "TEXTAREA", "SELECT", "BUTTON"].includes(el.tagName)) return;
      if (e.key === "Escape") { controller.clear(); }
      else if (e.key === "Enter" && !e.repeat && controller.store.getState().selectedId !== null) { e.preventDefault(); controller.open(controller.store.getState().selectedId ?? 0, null); }
      else if (e.key === "/") { e.preventDefault(); searchRef.current?.focus(); }
    };
    window.addEventListener("keydown", onKey);
    return () => { window.removeEventListener("keydown", onKey); };
  }, [controller]);

  return (
    <div className="flex flex-col gap-4" data-testid="presentations-tab">
      <section aria-label="Importar" className="flex flex-col gap-2 rounded-md border p-3" data-testid="import-box">
        <div className="flex flex-wrap items-center gap-2">
          <h2 className="text-sm font-semibold">Importar una presentación (.pptx, .ppt o .pdf)</h2>
          <span className="flex-1" />
          <span className="text-xs text-neutral-600" data-testid="capabilities">{ppt}</span>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Button disabled={!connected || importing} onClick={() => { controller.pickFile(); }}>Elegir archivo…</Button>
          <input
            className="h-10 min-w-64 flex-1 rounded-md border-2 px-2" aria-label="Ruta completa del archivo" placeholder="…o pega la ruta completa, por ejemplo D:\Cultos\domingo.pptx" value={path} disabled={importing}
            onChange={(e) => { setPath(e.target.value); }}
            onKeyDown={(e) => { e.stopPropagation(); if (e.key === "Enter" && controller.importFile({ path })) setPath(""); }}
          />
          <Button variant="outline" disabled={!connected || importing || path.trim() === ""} onClick={() => { if (controller.importFile({ path })) setPath(""); }}>Importar</Button>
        </div>
        <p className="text-xs text-neutral-500">Arrastrar el archivo al panel no funciona (la página no recibe su ruta): usa «Elegir archivo…». La conversión se hace al importar; en vivo solo se muestran imágenes.</p>
        {importing && (
          <div className="flex flex-col gap-1" role="status" data-testid="import-progress">
            <div className="flex items-center gap-3">
              <span className="text-sm font-semibold">{PHASE_TEXT[s.import.phase] ?? s.import.phase}</span>
              {s.import.phase === "convirtiendo" && s.import.total > 0 && <span className="text-sm" data-testid="slide-progress">Diapositiva {s.import.done} de {s.import.total}</span>}
              <span className="flex-1" />
              <Button size="sm" variant="outline" disabled={!connected} onClick={() => { controller.cancelImport(); }}>Cancelar</Button>
            </div>
            <progress className="h-3 w-full" max={1} value={fraction ?? undefined} aria-label="Avance de la importación" />
          </div>
        )}
        {s.outcome && (
          <div role="status" data-testid="import-outcome" data-kind={s.outcome.kind} className={`flex items-start justify-between gap-3 rounded-md border-2 p-3 text-sm ${OUTCOME_CLASS[s.outcome.kind]}`}>
            <div>
              <p className="font-semibold">{s.outcome.text}</p>
              {s.outcome.warnings.length > 0 && <ul className="mt-1 list-disc pl-5">{s.outcome.warnings.map((w) => <li key={w}>{w}</li>)}</ul>}
            </div>
            <button type="button" className="shrink-0 underline" onClick={() => { controller.dismissOutcome(); }}>Cerrar</button>
          </div>
        )}
        {s.decision && (
          <div role="alert" data-testid="import-decision" className="flex flex-col gap-2 rounded-md border-2 border-amber-600 bg-amber-100 p-3 text-amber-950">
            <p className="font-semibold">{s.decision.text}</p>
            <p className="text-sm">«Actualizar» sustituye las diapositivas de esa presentación y la mantiene en las listas donde ya está. «Crear nueva» la deja aparte.</p>
            <div className="flex gap-2">
              <Button disabled={!connected} onClick={() => { controller.decide("update"); }}>Actualizar</Button>
              <Button variant="outline" disabled={!connected} onClick={() => { controller.decide("new"); }}>Crear nueva</Button>
              <Button variant="outline" onClick={() => { controller.decide("cancel"); }}>Cancelar</Button>
            </div>
          </div>
        )}
      </section>

      {s.notice && (
        <div role="alert" data-testid="notice" className="flex items-start justify-between gap-3 rounded-md border border-amber-600 bg-amber-100 p-3 text-sm text-amber-950">
          <span>{s.notice}</span>
          <button type="button" className="shrink-0 underline" onClick={() => { controller.dismissNotice(); }}>Cerrar</button>
        </div>
      )}

      {s.confirmDelete && (
        <div role="alertdialog" data-testid="delete-confirm" className="flex flex-col gap-2 rounded-md border-2 border-red-700 bg-red-50 p-3 text-red-950">
          <p className="font-semibold">¿Borrar «{s.confirmDelete.title}»?</p>
          {s.confirmDelete.warning ? <p className="text-sm font-semibold" data-testid="delete-lists">{s.confirmDelete.warning}</p> : <p className="text-sm">No está en ninguna lista.</p>}
          <div className="flex gap-2">
            <Button variant="destructive" disabled={!connected} onClick={() => { controller.confirmDelete(); }}>Sí, borrar</Button>
            <Button variant="outline" onClick={() => { controller.cancelDelete(); }}>No</Button>
          </div>
        </div>
      )}

      <div className="flex flex-wrap items-center gap-3">
        <input ref={searchRef} className="h-10 w-72 rounded-md border-2 px-2" aria-label="Buscar presentación" placeholder="Buscar por título (/)" value={s.query} onChange={(e) => { controller.setQuery(e.target.value); }} onKeyDown={(e) => { e.stopPropagation(); }} />
        <span className="text-sm text-neutral-600">{s.total} presentaci{s.total === 1 ? "ón" : "ones"}{s.truncated ? " (se muestran las primeras 500)" : ""}</span>
        <span className="flex-1" />
        {status && live && (
          <span data-testid="live-badge" data-status={status.kind} className={`rounded px-3 py-1 text-sm font-bold ${status.kind === "live" ? "bg-red-600 text-white" : "bg-amber-500 text-black"}`}>
            {status.kind === "live" ? "EN VIVO" : `OCULTO · ${status.kind === "hidden" ? status.why : ""}`}
          </span>
        )}
        <Button variant="outline" disabled={!connected} onClick={() => { controller.clear(); }}>Quitar de la pantalla (Esc)</Button>
      </div>

      {s.listError && <p role="alert" className="text-sm text-red-700">{s.listError}</p>}
      {s.loaded && s.items.length === 0 && <p className="text-sm text-neutral-600">{s.query.trim() === "" ? "Todavía no hay presentaciones. Importa una con «Elegir archivo…»." : "Ninguna presentación coincide con la búsqueda."}</p>}

      <ul aria-label="Presentaciones" className="flex flex-col gap-1">
        {s.items.map((item) => (
          <Row key={item.id} item={item} selected={item.id === s.selectedId} live={live?.presentationId === item.id} controller={controller} connected={connected} canRerender={s.capabilities?.pdf !== false} />
        ))}
      </ul>

      {selected && (
        <section aria-label="Diapositivas" className="flex flex-col gap-2" data-testid="grid">
          <h2 className="text-sm font-semibold">{selected.title} · {selected.slideCount} diapositiva{selected.slideCount === 1 ? "" : "s"}</h2>
          {detail?.mixedAspect === true && <p className="text-xs text-amber-800" data-testid="mixed-aspect">Las diapositivas no tienen todas la misma proporción: se muestran enteras, con franjas negras.</p>}
          {!detail && <p className="text-sm text-neutral-500">Cargando las diapositivas…</p>}
          {detail && (
            <ol className="grid grid-cols-2 gap-3 md:grid-cols-4 xl:grid-cols-5" aria-label="Miniaturas">
              {detail.slides.map((slide) => {
                const here = liveIndex === slide.index;
                const next = nextIndex === slide.index;
                return (
                  <li
                    key={slide.index}
                    data-slide-index={slide.index} data-live={here ? "true" : undefined} data-next={next ? "true" : undefined} data-missing={slide.missing ? "true" : undefined}
                    style={{ contentVisibility: "auto", containIntrinsicSize: "auto 130px" }}
                    className={`flex flex-col gap-1 rounded p-1 ${here ? "ring-4 ring-red-600" : next ? "ring-2 ring-blue-600" : "ring-1 ring-neutral-200"} ${slide.missing ? "opacity-60" : "cursor-pointer"}`}
                    onClick={() => { if (!slide.missing) controller.showSlide(selected.id, slide.index, null, true); }}
                  >
                    <span className="text-xs font-semibold">{slide.index + 1}{here ? " · EN PANTALLA" : next ? " · SIGUIENTE" : ""}</span>
                    <span className="flex aspect-video items-center justify-center overflow-hidden bg-black text-xs text-neutral-300">
                      {slide.missing ? "Falta la imagen" : slide.thumbnailUrl ? <img src={slide.thumbnailUrl} alt={`Diapositiva ${String(slide.index + 1)}`} className="h-full w-full object-contain" loading="lazy" /> : "Sin miniatura"}
                    </span>
                  </li>
                );
              })}
            </ol>
          )}
          <p className="text-xs text-neutral-500">Clic en una miniatura la proyecta. → / Av Pág siguiente · ← / Re Pág anterior · Inicio / Fin primera y última (también con un control remoto, desde cualquier pestaña mientras se vea la presentación) · Esc la quita.</p>
        </section>
      )}
    </div>
  );
}