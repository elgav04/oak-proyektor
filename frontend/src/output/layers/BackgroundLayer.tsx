import { useEffect, useRef } from "react";
import type { BackgroundLayer as BackgroundState } from "@/ipc/protocol";
import { createSingleVideoEngine } from "../background/engine";
import type { BackgroundEngine, BackgroundFailure, EngineOptions } from "../background/engine";

interface Props {
  background: BackgroundState;
  onFailure?: (failure: BackgroundFailure) => void;
  /** v19: un video en primer plano lo cubre por completo y pidió pausarlo (ajuste apagado por defecto). Pausa en su sitio y reanuda sin reiniciar. */
  suspended?: boolean;
  /** Punto de sustitución del motor de video (ver `BackgroundEngine`). */
  createEngine?: (container: HTMLElement, options: EngineOptions) => BackgroundEngine;
}

/**
 * Capa 1. React solo monta UN contenedor estable; el motor administra el DOM del fondo por su cuenta. Así el elemento `<video>` no depende del
 * ciclo de render: cambiar el texto (o cualquier otra capa) no puede remontarlo ni reiniciarlo. El efecto depende de PRIMITIVOS, no del objeto
 * `background` (que llega nuevo con cada snapshot).
 */
export function BackgroundLayer({ background, onFailure, suspended = false, createEngine = createSingleVideoEngine }: Props) {
  const containerRef = useRef<HTMLDivElement>(null);
  const engineRef = useRef<BackgroundEngine | null>(null);
  const failureRef = useRef(onFailure);

  useEffect(() => {
    failureRef.current = onFailure;
  }, [onFailure]);

  useEffect(() => {
    const container = containerRef.current;
    if (!container) return;
    const engine = createEngine(container, {
      onFailure: (failure) => {
        failureRef.current?.(failure);
      },
    });
    engineRef.current = engine;
    return () => {
      engine.dispose();
      engineRef.current = null;
    };
  }, [createEngine]);

  const { kind, color, mediaUrl, muted, transitionMs, retry } = background;
  const loop = (background.loop as boolean | undefined) !== false;   // un snapshot sin el campo (otra versión) se repite como siempre
  useEffect(() => {
    engineRef.current?.apply({ kind, color, mediaUrl, muted, loop, transitionMs, retry });
  }, [kind, color, mediaUrl, muted, loop, transitionMs, retry]);

  // Después de `apply`: un motor recién creado o un medio nuevo nacen ya suspendidos si el video sigue cubriendo.
  useEffect(() => {
    engineRef.current?.setSuspended?.(suspended);
  }, [suspended, kind, mediaUrl, retry]);

  return <div ref={containerRef} className="layer layer-background" data-layer="background" />;
}
