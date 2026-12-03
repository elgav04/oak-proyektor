import { useEffect, useLayoutEffect, useReducer, useRef, useState, type CSSProperties } from "react";
import type { ContentFailureReason, ContentLayer as ContentState, Slide } from "@/ipc/protocol";
import { CANVAS_HEIGHT, CANVAS_WIDTH } from "../canvas";
import { assertRenderableSlide, fadeReducer, initFade } from "../crossfade";
import { fitFontSize } from "../fit";
import { ContentLoadError, sharedSlideImages, type SlideImages } from "../slideImages";
import { inkBleed, themeBoxStyle, themeTextStyle } from "../theme";

/** La imagen de una diapositiva no se pudo cargar ni decodificar: la salida conserva lo que había y solo avisa (código y id del slide; el backend dice al panel cuál fue). */
export interface ContentFailure {
  slideId: string;
  reason: ContentFailureReason;
}

/**
 * Qué slide se PINTA. Un slide de texto (o ninguno) se pinta en el acto. Uno con IMAGEN solo cuando su imagen está DECODIFICADA: hasta entonces sigue lo que había (sin hueco, sin negro, sin destello); si
 * no decodifica, se queda lo que había y se avisa (no se pinta una imagen rota). Si llega otro slide mientras tanto, gana el último pedido (el resultado de la espera anterior se descarta). Mantiene en
 * `images` solo lo que hace falta (la actual, la que sale y sus vecinas, dentro del presupuesto de memoria).
 */
function useReadySlide(slide: Slide | null, images: SlideImages, onFailure?: (failure: ContentFailure) => void): Slide | null {
  const [held, setHeld] = useState<Slide | null>(slide?.image ? null : slide);
  const [decodedId, setDecodedId] = useState<string | null>(null);
  const effective = !slide?.image ? slide : decodedId === slide.id ? slide : held;
  if (effective !== held) setHeld(effective);

  const slideId = slide?.id ?? null;
  const image = slide?.image ?? null;
  const heldImage = held?.image ?? null;
  const onFailureRef = useRef(onFailure);
  useEffect(() => {
    onFailureRef.current = onFailure;
  }, [onFailure]);

  useEffect(() => {
    // Qué debe seguir decodificado, por prioridad: la que se pide, la que está en pantalla (sale con el fundido) y las vecinas de ambas.
    images.retain([...(image ? [image.url] : []), ...(heldImage ? [heldImage.url] : []), ...(image?.preload ?? []), ...(heldImage?.preload ?? [])]);
    if (!image || slideId === null) return;
    let cancelled = false;
    images.load(image.url).then(
      () => {
        if (!cancelled) setDecodedId(slideId);
      },
      (error: unknown) => {
        if (!cancelled) onFailureRef.current?.({ slideId, reason: error instanceof ContentLoadError ? error.reason : "decodeFailed" });
      },
    );
    images.preload(image.preload);
    return () => {
      cancelled = true;
    };
  }, [images, slideId, image, heldImage]);

  return effective;
}

/** Un búfer del crossfade: pinta un slide con su tema y ajusta el tamaño del texto al área (ajuste automático, sobre el lienzo de 1920×1080). */
function ContentSlot({ slide, active, ms }: { slide: Slide | null; active: boolean; ms: number }) {
  const boxRef = useRef<HTMLDivElement>(null);
  const textRef = useRef<HTMLDivElement>(null);
  const theme = slide?.image ? undefined : slide?.theme;
  const autoFit = theme?.autoFit === true;

  // Antes de pintar: el slide nuevo entra ya con su tamaño final (nunca se ve «saltar»). Una búsqueda binaria de ≤ 9 mediciones.
  useLayoutEffect(() => {
    const box = boxRef.current;
    const text = textRef.current;
    if (!slide || slide.image || !box || !text) return;
    const { theme: t } = slide;
    if (!t.autoFit) {
      text.style.fontSize = `${String(t.fontSize)}px`;
      return;
    }
    // El mismo criterio que la paginación del panel: el texto deja libre el sangrado de la tinta (contorno + sombra), que la caja recorta.
    const bleed = inkBleed(t);
    const size = fitFontSize(t.minFontSize, t.fontSize, (candidate) => {
      text.style.fontSize = `${String(candidate)}px`;
      return text.offsetHeight + bleed <= box.clientHeight;
    });
    text.style.fontSize = `${String(size)}px`;
  }, [slide, autoFit]);

  return (
    <div
      ref={boxRef}
      className="content-slot"
      data-slot-active={active ? "true" : "false"}
      style={{
        ...(theme ? themeBoxStyle(theme, CANVAS_WIDTH, CANVAS_HEIGHT) : { position: "absolute", inset: 0 }),
        ...(slide?.image ? { background: "#000" } : {}),
        opacity: active && slide ? 1 : 0,
        transition: `opacity ${String(ms)}ms linear`,
      }}
    >
      {slide?.image && <img className="content-image" src={slide.image.url} alt="" draggable={false} style={{ position: "absolute", inset: 0, width: "100%", height: "100%", objectFit: "contain", background: "#000" }} />}
      {slide && theme && (
        <div ref={textRef} className="content-text" style={themeTextStyle(theme, theme.fontSize)}>
          {slide.blocks.map((block, index) => (
            <div key={index} className="content-block" style={{ marginTop: index === 0 ? 0 : "0.5em" }}>
              {block.text}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}

/**
 * Capa 2: crossfade con dos búferes (ver `crossfade.ts`). `visible` lo decide el control maestro (Clear/Black/Logo la ocultan al instante, sin fundido;
 * el slide se conserva y reaparece al volver a Live).
 */
export function ContentLayer({ content, visible, modeStyle, images, onContentFailure }: { content: ContentState; visible: boolean; modeStyle?: CSSProperties; images?: SlideImages; onContentFailure?: (failure: ContentFailure) => void }) {
  // Un slide defectuoso falla AQUÍ, en el render del snapshot que lo trae (ver assertRenderableSlide), no en un render posterior.
  assertRenderableSlide(content.slide);
  const ready = useReadySlide(content.slide, images ?? sharedSlideImages(), onContentFailure);
  const [fade, dispatch] = useReducer(fadeReducer, ready, initFade);
  const slideId = ready?.id ?? null;
  // El pedido se despacha DURANTE el render (patrón «estado derivado de props»): el búfer recibe el slide en el mismo commit, sin un render de retraso.
  const [requestedId, setRequestedId] = useState(slideId);
  if (requestedId !== slideId) {
    setRequestedId(slideId);
    dispatch({ type: "request", slide: ready, ms: content.transitionMs });
  }

  useEffect(() => {
    if (!fade.fading) return;
    const timer = setTimeout(() => {
      dispatch({ type: "done", fadeId: fade.fadeId });
    }, fade.ms + 60);
    return () => {
      clearTimeout(timer);
    };
  }, [fade.fading, fade.fadeId, fade.ms]);

  return (
    <div className="layer layer-content" data-layer="content" style={modeStyle ?? { visibility: visible ? "visible" : "hidden" }}>
      <ContentSlot slide={fade.slots[0]} active={fade.active === 0} ms={fade.ms} />
      <ContentSlot slide={fade.slots[1]} active={fade.active === 1} ms={fade.ms} />
    </div>
  );
}
