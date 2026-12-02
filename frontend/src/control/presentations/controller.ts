import { createStore, type StoreApi } from "zustand/vanilla";
import type { IpcClient } from "@/ipc/client";
import type {
  OutputStateChangedPayload, PresentationCapabilitiesPayload, PresentationDetailPayload, PresentationImportFinishedPayload, PresentationItemDto, SlideOrigin,
} from "@/ipc/protocol";
import { createLatestSender, realClock, type Clock } from "../bible/latest";
import { describeFinished, edgeAvailable, isShowing, liveFromOutput, nextAvailable, deleteWarning, type ClickerAction, type ImportOutcome, type LivePresentation } from "./model";

export type PresentationsApi = Pick<IpcClient, "send" | "request" | "subscribe">;

export interface ImportRequest {
  path: string;
  title?: string | null;
  longSidePx?: number | null;
  replaceId?: number | null;
  expectedRevision?: number | null;
  asNew?: boolean;
}

export interface ImportProgress {
  running: boolean;
  importId: string | null;
  phase: string;
  done: number;
  total: number;
}

/** «Ya hay una versión de esta presentación»: el operador elige «Actualizar» (conserva el id y las listas donde está) o «Crear nueva». */
export interface PendingDecision {
  request: ImportRequest;
  existingId: number;
  text: string;
}

export interface DeleteConfirmation {
  id: number;
  title: string;
  /** Las listas donde está (nombre y fecha): se avisa ANTES de borrar. Vacío = en ninguna. */
  warning: string | null;
}

export interface PresentationsState {
  items: PresentationItemDto[];
  truncated: boolean;
  total: number;
  loaded: boolean;
  query: string;
  listError: string | null;
  selectedId: number | null;
  details: Record<number, PresentationDetailPayload>;
  capabilities: PresentationCapabilitiesPayload | null;
  import: ImportProgress;
  outcome: ImportOutcome | null;
  decision: PendingDecision | null;
  confirmDelete: DeleteConfirmation | null;
  notice: string | null;
}

export type StepResult = "moved" | "end" | "start" | "none";

export interface PresentationsController {
  store: StoreApi<PresentationsState>;
  init(): void;
  refresh(): void;
  setQuery(query: string): void;
  select(id: number | null): void;
  /** Abre el diálogo nativo de archivos; la ruta elegida se importa sola (la página no obtiene rutas reales de un selector HTML ni de un archivo arrastrado). */
  pickFile(): void;
  importFile(request: ImportRequest): boolean;
  cancelImport(): void;
  decide(choice: "update" | "new" | "cancel"): void;
  rerender(item: PresentationItemDto): void;
  rename(item: PresentationItemDto, title: string): void;
  requestDelete(item: PresentationItemDto): void;
  confirmDelete(): void;
  cancelDelete(): void;
  dismissNotice(): void;
  dismissOutcome(): void;
  /** El detalle (diapositivas) de una presentación: el memorizado o uno nuevo (`presentation.get`, lectura corta del carril en vivo). Null si no existe. */
  ensureDetail(id: number): Promise<PresentationDetailPayload | null>;
  /** Proyecta la diapositiva `index` de una presentación (la sesión se abre sola con `presentation.show` la primera vez; después solo `goto`, memoria). `immediate` = clic/Enter; si no, una ráfaga se reduce a la última. */
  showSlide(presentationId: number, index: number, origin: SlideOrigin | null, immediate?: boolean): void;
  /** Abre la presentación desde su primera diapositiva con imagen. */
  open(presentationId: number, origin: SlideOrigin | null): void;
  /** Pasa a la siguiente/anterior diapositiva de la que hay EN VIVO (o de la última pedida, en una ráfaga). Devuelve qué pasó (al final de la presentación: `end`). */
  step(direction: 1 | -1): Promise<StepResult>;
  /** Una acción del control remoto o del teclado (siguiente, anterior, primera, última). Nulo si no hay una presentación en vivo. */
  clicker(action: ClickerAction): Promise<StepResult | null>;
  /** Lo que se está viendo en vivo (derivado del estado confirmado), o nulo. */
  live(): LivePresentation | null;
  /** Lo mismo, pero solo si la diapositiva SE VE (ventana abierta, sin pausa, modo Live): es lo que decide si el control remoto se queda con las flechas. Con Texto limpio, Negro o Logo las flechas vuelven a ser de cada pestaña. */
  visible(): LivePresentation | null;
  /** Esc: quita la diapositiva de la pantalla (`output.clearContent`) y olvida lo pendiente: nada que estuviera por enviarse debe volver a proyectarla. */
  clear(): void;
  /** Se quitó lo proyectado por otra vía (Esc en otra pestaña): se descarta lo pendiente de una ráfaga para que no reaparezca. No manda nada. */
  noteCleared(): void;
  /** Un archivo arrastrado al panel: la página no recibe su ruta real, así que se explica qué hacer en su lugar (y se evita que el navegador lo abra y reemplace el panel). */
  droppedFile(name: string): void;
  /** Quién atiende «se acabó la presentación» cuando viene de una lista (la lista decide: quedarse, seguir con el siguiente o quitar). */
  setEndHandler(handler: ((live: LivePresentation) => void) | null): void;
  dispose(): void;
}

export interface PresentationsControllerOptions {
  api: PresentationsApi;
  getOutput: () => OutputStateChangedPayload | null;
  clock?: Clock;
  sendIntervalMs?: number;
  /** Cuánto se espera el eco de un `show` antes de darlo por perdido (si la guarda de orden lo ignoró no hay eco). */
  showEchoMs?: number;
  /** Una orden pedida y aún sin confirmar vale como «dónde estamos» durante este tiempo (ráfagas del clicker). */
  inflightMs?: number;
  refreshDelayMs?: number;
}

const IDLE: ImportProgress = { running: false, importId: null, phase: "", done: 0, total: 0 };
const EXTENSIONS = [".pptx", ".ppt", ".pdf"];

interface Wanted {
  presentationId: number;
  index: number;
  origin: SlideOrigin | null;
  at: number;
}

export function createPresentationsController(options: PresentationsControllerOptions): PresentationsController {
  const { api, getOutput } = options;
  const clock = options.clock ?? realClock;
  const store = createStore<PresentationsState>(() => ({
    items: [], truncated: false, total: 0, loaded: false, query: "", listError: null, selectedId: null, details: {}, capabilities: null,
    import: IDLE, outcome: null, decision: null, confirmDelete: null, notice: null,
  }));
  const patch = (changes: Partial<PresentationsState>): void => { store.setState(changes); };
  let disposed = false;
  let token = 0;
  let refreshTimer: unknown = null;
  let pickId: string | null = null;
  let lastImport: ImportRequest | null = null;
  const detailLoads = new Map<number, Promise<PresentationDetailPayload | null>>();
  let endHandler: ((live: LivePresentation) => void) | null = null;

  // ───────── lista y detalle ─────────

  const doRefresh = async (): Promise<void> => {
    const mine = ++token;
    const query = store.getState().query.trim();
    try {
      const reply = await api.request("presentation.list", { query: query === "" ? null : query, limit: null });
      if (disposed || mine !== token) return;   // gana siempre la última lectura
      patch({ items: reply.items, truncated: reply.truncated, total: reply.totalItems, loaded: true, listError: null });
    } catch (error) {
      if (!disposed && mine === token) patch({ listError: error instanceof Error ? error.message : "No se pudo leer la lista de presentaciones." });
    }
  };
  const scheduleRefresh = (): void => {
    if (refreshTimer !== null) clock.clearTimeout(refreshTimer);
    refreshTimer = clock.setTimeout(() => { refreshTimer = null; void doRefresh(); }, options.refreshDelayMs ?? 120);
  };

  const forgetDetails = (id?: number): void => {
    detailLoads.delete(id ?? -1);
    if (id === undefined) detailLoads.clear();
    const details: Record<number, PresentationDetailPayload> = {};
    for (const [key, value] of Object.entries(store.getState().details)) if (id !== undefined && Number(key) !== id) details[Number(key)] = value;
    patch({ details });
  };

  const ensureDetail = (id: number): Promise<PresentationDetailPayload | null> => {
    const cached = store.getState().details[id];
    if (cached) return Promise.resolve(cached);
    const pending = detailLoads.get(id);
    if (pending) return pending;
    const promise = api.request("presentation.get", { id }).then(
      (detail) => {
        if (disposed) return null;
        patch({ details: { ...store.getState().details, [id]: detail } });
        return detail;
      },
      (): PresentationDetailPayload | null => null,
    ).finally(() => { detailLoads.delete(id); });
    detailLoads.set(id, promise);
    return promise;
  };

  // ───────── proyección: sesión, goto y show ─────────

  /** Lo que el operador quiere ver (lo último pedido). */
  let wanted: Wanted | null = null;
  /** La presentación cuya sesión creemos abierta en el backend (nulo = hay que mandar `show`). */
  let sessionFor: number | null = null;
  /** Un `show` en vuelo (lento): mientras tanto no se manda otro ni `goto`; al llegar su eco se vuelve a mirar lo último pedido. */
  let showInFlight: { presentationId: number; commandId: string; timer: unknown; baseSlideId: string | null } | null = null;

  const sender = createLatestSender<{ presentationId: number; index: number; origin: SlideOrigin | null }>(
    (m) => { gotoIds.add(api.send("presentation.goto", { presentationId: m.presentationId, index: m.index, origin: m.origin, transitionMs: null })); },
    options.sendIntervalMs ?? 60,
    clock,
  );
  const gotoIds = new Set<string>();

  const clearShowTimer = (): void => { if (showInFlight) clock.clearTimeout(showInFlight.timer); };

  const finishShow = (success: boolean): void => {
    if (!showInFlight) return;
    const done = showInFlight;
    clearShowTimer();
    showInFlight = null;
    sessionFor = success ? done.presentationId : null;
    // Si mientras tanto se pidió otra cosa (otra diapositiva u otra presentación), se atiende ahora: gana lo último pedido.
    if (wanted) dispatchWanted(false);
  };

  function dispatchWanted(immediate: boolean): void {
    const w = wanted;
    if (!w) return;
    if (showInFlight) {
      if (showInFlight.presentationId === w.presentationId) return;   // se espera su eco y entonces se manda lo último pedido
      return;                                                            // otra presentación pedida mientras carga la anterior: se atiende al terminar (gana la última)
    }
    if (sessionFor !== w.presentationId) {
      sender.cancel();
      const commandId = api.send("presentation.show", { presentationId: w.presentationId, index: w.index, origin: w.origin, transitionMs: null });
      showInFlight = {
        presentationId: w.presentationId, commandId, baseSlideId: getOutput()?.state.content.slide?.id ?? null,
        timer: clock.setTimeout(() => {
          if (showInFlight?.commandId !== commandId) return;
          // Sin eco: la guarda de orden pudo ignorar el `show` (el operador quitó la diapositiva después). NO se repite: podría volver a proyectar algo que se quitó a propósito. Solo se atiende lo pedido si es OTRA presentación.
          const gone = showInFlight;
          showInFlight = null;
          sessionFor = null;
          if (wanted && wanted.presentationId !== gone.presentationId) dispatchWanted(false);
        }, options.showEchoMs ?? 8000),
      };
      return;
    }
    const message = { presentationId: w.presentationId, index: w.index, origin: w.origin };
    if (immediate) sender.now(message); else sender.push(message);
  }

  const request = (presentationId: number, index: number, origin: SlideOrigin | null, immediate: boolean): void => {
    // El origen identifica ESTA diapositiva: el backend rechaza uno cuya posición no sea la pedida (protege de orígenes cruzados, no se relaja). Quien navega (clicker, Inicio/Fin) parte del origen de la diapositiva
    // ANTERIOR (el ancla): se conservan la lista y el elemento y se pone la posición del destino. Un origen de otro tipo se deja tal cual: el backend lo rechaza.
    const fixed: SlideOrigin | null = origin && origin.itemType === "presentation" ? { ...origin, position: index } : origin;
    wanted = { presentationId, index, origin: fixed, at: clock.now() };
    dispatchWanted(immediate);
  };

  /** ¿Es lo que está en pantalla (confirmado) lo que pedía el `show` en vuelo? Entonces su eco llegó. */
  const onOutput = (payload: OutputStateChangedPayload): void => {
    if (disposed || !showInFlight) return;
    const live = liveFromOutput(payload);
    // El eco de SU show: la presentación pedida está en pantalla y es un slide NUEVO (si ya estaba en pantalla antes, un cambio cualquiera del estado no cuenta).
    if (live && live.presentationId === showInFlight.presentationId && payload.state.content.slide?.id !== showInFlight.baseSlideId) finishShow(true);
  };

  const onCommandFailed = (p: { commandId: string; commandType: string; error: { code: string; message: string } }): void => {
    if (disposed) return;
    if (p.commandType === "presentation.show" && showInFlight?.commandId === p.commandId) {
      finishShowFailed(p.error);
      return;
    }
    if (p.commandType === "presentation.goto" && gotoIds.has(p.commandId)) {
      gotoIds.delete(p.commandId);
      if (p.error.code === "presentation.notLoaded") {
        // La sesión se perdió (cambió la presentación, se verificó la biblioteca…): UN `show` con lo último pedido, y sigue.
        sessionFor = null;
        if (wanted) dispatchWanted(true);
      } else if (p.error.code === "presentation.slideMissing") {
        patch({ notice: p.error.message });
      }
      return;
    }
    if (p.commandType.startsWith("presentation.") && p.commandType !== "presentation.goto" && p.commandType !== "presentation.show") patch({ notice: p.error.message });
  };

  function finishShowFailed(error: { code: string; message: string }): void {
    const failed = showInFlight;
    clearShowTimer();
    showInFlight = null;
    sessionFor = null;
    patch({ notice: error.message });
    // Una diapositiva que falta no es el fin: si lo último pedido es OTRA cosa, se atiende.
    if (failed && wanted && (wanted.presentationId !== failed.presentationId)) dispatchWanted(false);
  }

  const invalidateSession = (id?: number): void => {
    if (id === undefined || sessionFor === id) sessionFor = null;
  };

  // ───────── navegación ─────────

  const live = (): LivePresentation | null => liveFromOutput(getOutput());
  const visible = (): LivePresentation | null => (isShowing(getOutput()) ? live() : null);

  /** Dónde estamos: lo último pedido si es reciente (una ráfaga del clicker avanza una diapositiva por pulsación aunque la salida aún no confirme), si no, lo confirmado. */
  const anchor = (): { presentationId: number; index: number; origin: SlideOrigin | null } | null => {
    if (wanted && clock.now() - wanted.at < (options.inflightMs ?? 4000)) return wanted;
    const l = live();
    return l ? { presentationId: l.presentationId, index: l.index, origin: l.origin } : null;
  };

  const step = async (direction: 1 | -1): Promise<StepResult> => {
    const a = anchor();
    if (!a) return "none";
    const detail = await ensureDetail(a.presentationId);
    if (disposed) return "none";
    if (!detail) { patch({ notice: "La presentación ya no existe." }); return "none"; }
    // Otra pulsación llegó mientras se leía el detalle: cada pulsación calcula desde donde dejó la anterior (el ancla se actualiza al pedir), así que no se pierde ninguna.
    const from = (wanted && wanted.presentationId === a.presentationId && clock.now() - wanted.at < (options.inflightMs ?? 4000)) ? wanted.index : a.index;
    const target = nextAvailable(detail.slides, from, direction);
    if (target === null) {
      if (direction > 0) { const l = live() ?? { presentationId: a.presentationId, index: from, origin: a.origin }; endHandler?.(l); return "end"; }
      return "start";
    }
    request(a.presentationId, target, a.origin, false);
    return "moved";
  };

  const clicker = async (action: ClickerAction): Promise<StepResult | null> => {
    const a = anchor();
    if (!a) return null;
    if (action === "next") return step(1);
    if (action === "prev") return step(-1);
    const detail = await ensureDetail(a.presentationId);
    if (!detail || disposed) return null;
    const target = edgeAvailable(detail.slides, action);
    if (target === null) return "none";
    request(a.presentationId, target, a.origin, true);
    return "moved";
  };

  // ───────── importación ─────────

  const hasAllowedExtension = (path: string): boolean => EXTENSIONS.some((e) => path.trim().toLowerCase().endsWith(e));

  const startImport = (req: ImportRequest): boolean => {
    if (store.getState().import.running) return false;
    const path = req.path.trim();
    if (path === "") { patch({ outcome: { kind: "error", text: "Elige un archivo de presentación (.pptx, .ppt o .pdf) con «Elegir archivo…», o pega su ruta completa.", warnings: [] } }); return false; }
    if (!hasAllowedExtension(path)) { patch({ outcome: { kind: "error", text: "Solo se pueden importar archivos .pptx, .ppt o .pdf.", warnings: [] } }); return false; }
    lastImport = { ...req, path };
    const importId = api.send("presentation.import", {
      path, title: req.title && req.title.trim() !== "" ? req.title.trim() : null, longSidePx: req.longSidePx ?? null,
      replaceId: req.replaceId ?? null, expectedRevision: req.expectedRevision ?? null, asNew: req.asNew ?? false,
    });
    patch({ import: { running: true, importId, phase: "empezando", done: 0, total: 0 }, outcome: null, decision: null, notice: null });
    return true;
  };

  const onFinished = (p: PresentationImportFinishedPayload): void => {
    if (disposed || p.importId !== store.getState().import.importId) return;
    const outcome = describeFinished(p);
    invalidateSession();
    forgetDetails();
    if (outcome.kind === "decision" && p.decision && lastImport) {
      patch({ import: IDLE, outcome: null, decision: { request: lastImport, existingId: p.decision.existingId, text: outcome.text } });
    } else {
      patch({ import: IDLE, outcome, decision: null, selectedId: p.presentationId ?? store.getState().selectedId });
    }
    scheduleRefresh();
  };

  const offs = [
    api.subscribe("presentation.changed", (p) => {
      if (disposed) return;
      if (p.presentationId !== null) { forgetDetails(p.presentationId); invalidateSession(p.presentationId); }
      scheduleRefresh();
    }),
    api.subscribe("presentation.importProgress", (p) => {
      if (disposed || p.importId !== store.getState().import.importId) return;
      patch({ import: { ...store.getState().import, running: true, phase: p.phase, done: p.done, total: p.total } });
    }),
    api.subscribe("presentation.importFinished", onFinished),
    api.subscribe("presentation.filePicked", (p) => {
      if (disposed || p.commandId !== pickId) return;
      pickId = null;
      if (p.path !== null) startImport({ path: p.path });
    }),
    api.subscribe("output.stateChanged", onOutput),
    api.subscribe("command.failed", onCommandFailed),
    // «Verificar biblioteca» pudo marcar imágenes como faltantes: lo memorizado ya no es fiable.
    api.subscribe("media.changed", (c) => { if (!disposed && c.kind === "verified") { invalidateSession(); forgetDetails(); scheduleRefresh(); } }),
  ];

  const controller: PresentationsController = {
    store,
    init() {
      void doRefresh();
      void api.request("presentation.getCapabilities", {}).then((capabilities) => { if (!disposed) patch({ capabilities }); }, () => undefined);
    },
    refresh() { void doRefresh(); },
    setQuery(query) { patch({ query }); scheduleRefresh(); },
    select(id) { patch({ selectedId: id }); if (id !== null) void ensureDetail(id); },
    pickFile() {
      if (store.getState().import.running) return;
      pickId = api.send("presentation.pickFile", {});
    },
    importFile: startImport,
    cancelImport() { api.send("presentation.cancelImport", {}); },
    decide(choice) {
      const d = store.getState().decision;
      if (!d) return;
      patch({ decision: null });
      if (choice === "cancel") { patch({ outcome: { kind: "cancelled", text: "No se importó nada.", warnings: [] } }); return; }
      if (choice === "new") { startImport({ ...d.request, asNew: true, replaceId: null, expectedRevision: null }); return; }
      const existing = store.getState().items.find((i) => i.id === d.existingId);
      if (!existing) { patch({ notice: "La presentación que se iba a actualizar ya no está. Importa el archivo como nueva." }); return; }
      startImport({ ...d.request, asNew: false, replaceId: existing.id, expectedRevision: existing.revision });
    },
    rerender(item) {
      if (store.getState().import.running) return;
      const importId = api.send("presentation.rerender", { id: item.id, expectedRevision: item.revision, longSidePx: null });
      patch({ import: { running: true, importId, phase: "empezando", done: 0, total: 0 }, outcome: null, decision: null, notice: null });
    },
    rename(item, title) {
      const t = title.trim();
      if (t !== "" && t !== item.title) api.send("presentation.rename", { id: item.id, expectedRevision: item.revision, title: t });
    },
    requestDelete(item) {
      // Se pregunta ANTES de borrar en qué listas está (la consulta no cambia nada); el borrado real solo ocurre al confirmar.
      void ensureDetail(item.id).then((detail) => {
        if (disposed) return;
        patch({ confirmDelete: { id: item.id, title: item.title, warning: deleteWarning(detail?.usedInLists ?? []) } });
      });
    },
    confirmDelete() {
      const c = store.getState().confirmDelete;
      if (!c) return;
      const item = store.getState().items.find((i) => i.id === c.id);
      patch({ confirmDelete: null });
      if (item) api.send("presentation.delete", { id: item.id, expectedRevision: item.revision });
    },
    cancelDelete() { patch({ confirmDelete: null }); },
    dismissNotice() { patch({ notice: null }); },
    dismissOutcome() { patch({ outcome: null }); },
    ensureDetail,
    showSlide(presentationId, index, origin, immediate = true) { request(presentationId, index, origin, immediate); },
    open(presentationId, origin) {
      void ensureDetail(presentationId).then((detail) => {
        if (disposed) return;
        if (!detail) { patch({ notice: "La presentación ya no existe." }); return; }
        const first = edgeAvailable(detail.slides, "first");
        if (first === null) { patch({ notice: "A esta presentación no le queda ninguna diapositiva con imagen. Vuelve a convertirla o impórtala de nuevo." }); return; }
        request(presentationId, first, origin, true);
      });
    },
    step,
    clicker,
    clear() {
      controller.noteCleared();
      api.send("output.clearContent", { transitionMs: 200 });
    },
    noteCleared() {
      sender.cancel();
      wanted = null;
    },
    droppedFile(name) {
      patch({ outcome: { kind: "error", text: `No se puede importar «${name}» arrastrándolo: la página no recibe la ruta del archivo. Pulsa «Elegir archivo…» (o pega la ruta completa) y elígelo ahí.`, warnings: [] } });
    },
    live,
    visible,
    setEndHandler(handler) { endHandler = handler; },
    dispose() {
      disposed = true;
      sender.cancel();
      clearShowTimer();
      if (refreshTimer !== null) clock.clearTimeout(refreshTimer);
      for (const off of offs) off();
    },
  };
  return controller;
}
