import { useEffect } from "react";
import { useStore } from "zustand";
import type { PlaylistItemDto } from "@/ipc/protocol";
import type { PresentationsController } from "./controller";
import { nextAvailable } from "./model";

/**
 * Las miniaturas de la presentación de un elemento de la lista: la diapositiva EN PANTALLA marcada y la SIGUIENTE visible; clic en una la proyecta. Todo sale de `presentation.get` (miniaturas locales) y del `origin`
 * que confirma el backend (`livePosition`): ninguna marca propia.
 */
export function PresentationStrip({ controller, item, livePosition, onProject }: { controller: PresentationsController; item: PlaylistItemDto; livePosition: number | null; onProject: (position: number) => void }) {
  const details = useStore(controller.store, (s) => s.details);
  const presentationId = item.presentationId;
  useEffect(() => { if (presentationId !== null) void controller.ensureDetail(presentationId); }, [controller, presentationId]);
  const detail = presentationId === null ? undefined : details[presentationId];
  const next = detail && livePosition !== null ? nextAvailable(detail.slides, livePosition, 1) : null;
  return (
    <section aria-label="Diapositivas del elemento" className="flex flex-col gap-2" data-testid="presentation-strip">
      <h2 className="text-sm font-semibold">{item.title} · {item.slideCount ?? 0} diapositiva(s)</h2>
      {!detail && <p className="text-sm text-neutral-500">{item.projectable ? "Cargando las miniaturas…" : "No se puede proyectar."}</p>}
      {detail && (
        <ol className="grid grid-cols-3 gap-3 xl:grid-cols-6" aria-label="Diapositivas">
          {detail.slides.map((slide) => {
            const here = livePosition === slide.index;
            const isNext = next === slide.index;
            return (
              <li
                key={slide.index} data-live={here ? "true" : undefined} data-next={isNext ? "true" : undefined} data-missing={slide.missing ? "true" : undefined}
                style={{ contentVisibility: "auto", containIntrinsicSize: "auto 110px" }}
                className={`flex flex-col gap-1 rounded p-1 ${here ? "ring-4 ring-red-600" : isNext ? "ring-2 ring-blue-600" : "ring-1 ring-neutral-200"} ${slide.missing ? "opacity-60" : "cursor-pointer"}`}
                onClick={() => { if (!slide.missing) onProject(slide.index); }}
              >
                <span className="text-xs font-semibold">{slide.index + 1}{here ? " · EN PANTALLA" : isNext ? " · SIGUIENTE" : ""}</span>
                <span className="flex aspect-video items-center justify-center overflow-hidden bg-black text-xs text-neutral-300">
                  {slide.missing ? "Falta la imagen" : slide.thumbnailUrl ? <img src={slide.thumbnailUrl} alt={`Diapositiva ${String(slide.index + 1)}`} className="h-full w-full object-contain" loading="lazy" /> : "Sin miniatura"}
                </span>
              </li>
            );
          })}
        </ol>
      )}
    </section>
  );
}