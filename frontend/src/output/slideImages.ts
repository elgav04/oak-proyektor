import type { ContentFailureReason } from "@/ipc/protocol";

/**
 * Imágenes de las diapositivas (v20; docs/DISENO_PRESENTACIONES.md §5.1). La salida mantiene DECODIFICADAS la imagen actual, la que sale y las vecinas de `preload`, dentro de un PRESUPUESTO de memoria, y libera de
 * verdad las demás (`src` vacío): pasar cientos de diapositivas no hace crecer la memoria (S5: 300 cambios sin crecer).
 *
 * `load` resuelve cuando la imagen está DECODIFICADA (el fundido solo empieza entonces: sin hueco, sin negro, sin destello) y rechaza con un `ContentLoadError` (código, nunca nombres) si no decodifica o tarda más de
 * `decodeTimeoutMs`. Una petición cuyo resultado ya no interesa (llegó otra diapositiva) puede terminar sin dejar nada: lo que no está en `retain` se libera al terminar.
 */
export class ContentLoadError extends Error {
  constructor(readonly reason: ContentFailureReason) {
    super(reason);
  }
}

/** Lo mínimo que se usa de un <img>/Image: así las pruebas inyectan uno de mentira (happy-dom no decodifica). */
export interface DecodableImage {
  src: string;
  naturalWidth: number;
  naturalHeight: number;
  decode(): Promise<void>;
}

export interface SlideImagesOptions {
  create?: () => DecodableImage;
  /** Memoria máxima de las imágenes retenidas (RGBA decodificado: ancho × alto × 4). */
  budgetBytes?: number;
  decodeTimeoutMs?: number;
}

export const DEFAULT_BUDGET_BYTES = 96 * 1024 * 1024;
export const DEFAULT_DECODE_TIMEOUT_MS = 3000;

interface Entry {
  image: DecodableImage;
  ready: Promise<void>;
  bytes: number;
  decoded: boolean;
}

const bytesOf = (image: DecodableImage): number => Math.max(0, image.naturalWidth) * Math.max(0, image.naturalHeight) * 4;

export class SlideImages {
  private readonly entries = new Map<string, Entry>();
  private keep = new Set<string>();
  private order: string[] = [];
  private readonly create: () => DecodableImage;
  private readonly budget: number;
  private readonly timeoutMs: number;

  constructor(options: SlideImagesOptions = {}) {
    this.create = options.create ?? (() => new Image());
    this.budget = options.budgetBytes ?? DEFAULT_BUDGET_BYTES;
    this.timeoutMs = options.decodeTimeoutMs ?? DEFAULT_DECODE_TIMEOUT_MS;
  }

  /** Cuántas imágenes se están reteniendo (decodificadas o en curso). */
  get count(): number {
    return this.entries.size;
  }

  /** Memoria estimada de lo decodificado y retenido. */
  get bytes(): number {
    let total = 0;
    for (const e of this.entries.values()) total += e.bytes;
    return total;
  }

  /** Resuelve cuando la imagen está decodificada; rechaza con `ContentLoadError`. Reutiliza la que ya está retenida. */
  load(url: string): Promise<void> {
    this.keep.add(url);   // lo que se pide ahora no se libera al terminar
    const existing = this.entries.get(url);
    if (existing) return existing.ready;
    const image = this.create();
    const entry: Entry = { image, ready: Promise.resolve(), bytes: 0, decoded: false };
    entry.ready = this.decode(url, entry);
    this.entries.set(url, entry);
    return entry.ready;
  }

  /** Empieza a decodificar las vecinas sin esperarlas (un fallo de una precarga se ignora: si luego se pide, se vuelve a intentar). */
  preload(urls: readonly string[]): void {
    for (const url of urls) {
      if (this.entries.has(url)) continue;
      this.load(url).catch(() => undefined);
    }
  }

  /**
   * Fija lo que debe seguir retenido, en ORDEN DE PRIORIDAD (la actual primero): se conservan mientras quepan en el presupuesto (la primera siempre) y se libera el resto de verdad. Lo que termine de
   * decodificarse después y no esté aquí también se libera.
   */
  retain(urls: readonly string[]): void {
    const wanted = new Set<string>();
    let used = 0;
    for (const url of urls) {
      const entry = this.entries.get(url);
      const cost = entry?.bytes ?? 0;
      if (wanted.size > 0 && used + cost > this.budget) continue;
      wanted.add(url);
      used += cost;
    }
    this.keep = wanted;
    this.order = [...urls];
    for (const url of [...this.entries.keys()]) if (!wanted.has(url)) this.release(url);
  }

  /** Libera todo (al desmontar). */
  dispose(): void {
    this.keep = new Set();
    this.order = [];
    for (const url of [...this.entries.keys()]) this.release(url);
  }

  private release(url: string): void {
    const entry = this.entries.get(url);
    if (!entry) return;
    this.entries.delete(url);
    entry.image.src = "";   // libera la decodificación de verdad
  }

  private async decode(url: string, entry: Entry): Promise<void> {
    const { image } = entry;
    image.src = url;
    let timer: ReturnType<typeof setTimeout> | undefined;
    try {
      await Promise.race([
        image.decode(),
        new Promise<never>((_, reject) => {
          timer = setTimeout(() => {
            reject(new ContentLoadError("loadTimeout"));
          }, this.timeoutMs);
        }),
      ]);
    } catch (error) {
      this.release(url);   // una imagen que no decodificó no se queda retenida
      throw error instanceof ContentLoadError ? error : new ContentLoadError("decodeFailed");
    } finally {
      if (timer !== undefined) clearTimeout(timer);
    }
    entry.decoded = true;
    entry.bytes = bytesOf(image);
    // Si mientras tanto dejó de interesar (otra diapositiva ganó, o ya no cabe), se libera al terminar.
    if (!this.keep.has(url) && this.entries.get(url) === entry) this.release(url);
    else if (this.order.includes(url)) this.retain(this.order);   // ahora se conoce su tamaño real: se vuelve a aplicar el presupuesto
  }
}

let shared: SlideImages | null = null;

/** La instancia de la salida real (una sola: el presupuesto es de toda la página). */
export function sharedSlideImages(): SlideImages {
  return (shared ??= new SlideImages());
}
