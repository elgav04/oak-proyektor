import { create } from "zustand";
import { ipc } from "@/ipc/instance";
import type { DatabaseStatusPayload, DisplayInfo, DisplayListPayload, OutputBackgroundFailedPayload, OutputContentFailedPayload, OutputStateChangedPayload } from "@/ipc/protocol";
import { createRetrier, type RetryOptions } from "@/ipc/retry";
import { isNewer } from "@/ipc/sequence";
import { createTicker } from "@/ipc/ticker";

/** Un comando que el backend no pudo ejecutar (evento `command.failed`). */
export interface CommandFailure {
  commandId: string;
  commandType: string;
  code: string;
  message: string;
}

/** Réplica del estado que manda C#. No contiene estado de negocio propio. */
interface ControlState {
  /**
   * true mientras llega tráfico válido del backend: cualquier mensaje válido lo marca, y vuelve a false si no llega ninguno durante
   * `staleAfterMs` (el heartbeat pide cada pocos segundos algo barato, así que el silencio significa que el backend no responde).
   */
  connected: boolean;
  /** true si en algún momento hubo tráfico válido: distingue «Conectando…» (nunca respondió) de «sin respuesta» (dejó de responder). */
  everConnected: boolean;
  displays: DisplayInfo[];
  displaysSeq: number | null;
  output: OutputStateChangedPayload | null;
  /** Estado de la base de datos (aviso si su inicialización falló). */
  database: DatabaseStatusPayload | null;
  failure: CommandFailure | null;
  /** El fondo actual no se pudo reproducir (la salida cayó al color de reserva). Se limpia al cambiar de archivo de fondo o al cerrarlo el operador. */
  backgroundFailure: OutputBackgroundFailedPayload | null;
  /** v20: la imagen de una diapositiva no se pudo mostrar (la salida conservó lo anterior); el texto dice cuál (su posición). Se limpia al cambiar de diapositiva o al cerrarlo el operador. */
  contentFailure: OutputContentFailedPayload | null;
  /** Avisos de la carga de settings.json (bloques inválidos vueltos a su valor por defecto, archivo dañado). El operador los cierra; no vuelven hasta reiniciar. */
  settingsWarnings: string[];
}

export const useControlStore = create<ControlState>(() => ({
  connected: false,
  everConnected: false,
  displays: [],
  displaysSeq: null,
  output: null,
  database: null,
  failure: null,
  backgroundFailure: null,
  contentFailure: null,
  settingsWarnings: [],
}));

/** Cada cuánto el panel pide algo barato al backend para comprobar que sigue vivo. */
export const HEARTBEAT_INTERVAL_MS = 4000;
/** Sin ningún mensaje válido durante este tiempo el panel deja de considerarse conectado (≈ 3 heartbeats perdidos). */
export const STALE_AFTER_MS = 12000;

export interface HeartbeatOptions {
  intervalMs?: number;
  staleAfterMs?: number;
}

/** Aplica solo si la secuencia es estrictamente mayor que la última (un snapshot viejo o repetido nunca pisa a uno nuevo). */
function applyDisplays(payload: DisplayListPayload): void {
  if (!isNewer(useControlStore.getState().displaysSeq, payload.seq)) return;
  useControlStore.setState({ displays: payload.displays, displaysSeq: payload.seq });
}

function applyOutput(payload: OutputStateChangedPayload): void {
  const state = useControlStore.getState();
  if (!isNewer(state.output?.seq ?? null, payload.seq)) return;
  // Otro fondo (u ninguno) ya no es el que falló: el aviso deja de valer.
  // También deja de valer si se pidió un reintento del mismo medio (sube `retry`): la salida lo vuelve a intentar y, si falla otra vez, manda un aviso nuevo.
  const retried = payload.state.background.retry > (state.output?.state.background.retry ?? 0);
  const stale = state.backgroundFailure !== null && (payload.state.background.fileName !== state.backgroundFailure.fileName || retried);
  // El aviso de una diapositiva deja de valer cuando la pantalla pasa a OTRO slide (otra diapositiva, texto, o se quitó).
  const contentStale = state.contentFailure !== null && payload.state.content.slide?.id !== state.output?.state.content.slide?.id;
  useControlStore.setState({ output: payload, ...(stale ? { backgroundFailure: null } : {}), ...(contentStale ? { contentFailure: null } : {}) });
}

function applyDatabase(payload: DatabaseStatusPayload): void {
  if (!isNewer(useControlStore.getState().database?.seq ?? null, payload.seq)) return;
  useControlStore.setState({ database: payload });
}

export function dismissFailure(): void {
  useControlStore.setState({ failure: null });
}

export function dismissSettingsWarnings(): void {
  settingsWarningsDismissed = true;
  useControlStore.setState({ settingsWarnings: [] });
}

export function dismissContentFailure(): void {
  useControlStore.setState({ contentFailure: null });
}

export function dismissBackgroundFailure(): void {
  useControlStore.setState({ backgroundFailure: null });
}

export interface ControlConnection {
  /** «Reconectar»: reintenta ya y reinicia la espera creciente. */
  reconnect(): void;
  dispose(): void;
}

let current: ControlConnection | null = null;

/** Botón «Reconectar» del panel. */
export function reconnectControl(): void {
  current?.reconnect();
}

async function load(requestTimeoutMs: number): Promise<void> {
  const [displays, output, database] = await Promise.all([
    ipc.request("display.list", {}, requestTimeoutMs),
    ipc.request("output.getState", {}, requestTimeoutMs),
    ipc.request("database.getStatus", {}, requestTimeoutMs),
  ]);
  applyDisplays(displays);
  applyOutput(output);
  applyDatabase(database);
  // Los avisos de settings.json van aparte: no condicionan la conexión (si esta consulta falla, el panel funciona igual) y, tras un cierre del operador, no reaparecen.
  refreshSettingsStatus(requestTimeoutMs, false);
}

/** Pide los avisos de arranque (settings.json, respaldos, biblioteca de medios). `force` = el operador acaba de pedir «Verificar biblioteca»: se muestra aunque antes hubiera cerrado el aviso. */
function refreshSettingsStatus(requestTimeoutMs: number, force: boolean): void {
  void ipc
    .request("settings.getStatus", {}, requestTimeoutMs)
    .then((status) => {
      if (force) settingsWarningsDismissed = false;
      if (!settingsWarningsDismissed) useControlStore.setState({ settingsWarnings: status.warnings });
    })
    .catch(() => undefined);
}

let settingsWarningsDismissed = false;

/**
 * Se suscribe a los eventos y pide el estado inicial. Si el backend no responde, REINTENTA INDEFINIDAMENTE con espera creciente
 * (500 ms… hasta 8 s). Se considera conectado con cualquier mensaje válido, aunque la carga inicial aún no haya terminado.
 */
export function connectControlStore(options?: { retry?: RetryOptions; requestTimeoutMs?: number; heartbeat?: HeartbeatOptions }): ControlConnection {
  const intervalMs = options?.heartbeat?.intervalMs ?? HEARTBEAT_INTERVAL_MS;
  const staleAfterMs = options?.heartbeat?.staleAfterMs ?? STALE_AFTER_MS;
  const retrier = createRetrier(() => load(options?.requestTimeoutMs ?? 5000), options?.retry);
  let lastActivity = Date.now();
  let heartbeatInFlight = false;

  const offs = [
    ipc.subscribe("display.changed", applyDisplays),
    ipc.subscribe("output.stateChanged", applyOutput),
    ipc.subscribe("database.statusChanged", applyDatabase),
    // «Verificar biblioteca» puede haber movido archivos sin registro a la cuarentena: el aviso sale de settings.getStatus (sin mensajes nuevos).
    ipc.subscribe("media.changed", (change) => {
      if (change.kind === "verified") refreshSettingsStatus(options?.requestTimeoutMs ?? 5000, true);
    }),
    ipc.subscribe("output.backgroundFailed", (failure) => {
      useControlStore.setState({ backgroundFailure: failure });
    }),
    ipc.subscribe("output.contentFailed", (failure) => {
      useControlStore.setState({ contentFailure: failure });
    }),
    ipc.subscribe("command.failed", ({ commandId, commandType, error }) => {
      useControlStore.setState({ failure: { commandId, commandType, code: error.code, message: error.message } });
    }),
    ipc.onActivity(() => {
      lastActivity = Date.now();
      const { connected, everConnected } = useControlStore.getState();
      if (connected) return;
      useControlStore.setState({ connected: true, everConnected: true });
      // Volvió tras un silencio: se pudo perder algún evento mientras tanto, así que se vuelve a pedir el estado completo.
      if (everConnected) retrier.kick();
    }),
  ];

  retrier.start();

  // Heartbeat: sin él, el silencio es normal (el backend solo escribe cuando algo cambia) y `connected` no podría volver a false.
  // La consulta es barata y su respuesta cuenta como tráfico válido. Una sola en vuelo: si el backend no responde no se acumulan.
  // El reloj lo marca un worker (createTicker): así el throttling de páginas ocultas no retrasa el latido, y un hilo principal atascado NO lo envía.
  const stopHeartbeat = createTicker(intervalMs, () => {
    if (useControlStore.getState().connected && Date.now() - lastActivity > staleAfterMs) useControlStore.setState({ connected: false });
    if (heartbeatInFlight) return;
    heartbeatInFlight = true;
    ipc
      .request("database.getStatus", {}, staleAfterMs)
      .then(applyDatabase)
      .catch(() => undefined)   // sin respuesta: lo decide el cronómetro de arriba, no este catch
      .finally(() => {
        heartbeatInFlight = false;
      });
  });

  const connection: ControlConnection = {
    reconnect: () => {
      retrier.kick();
    },
    dispose: () => {
      stopHeartbeat();
      retrier.stop();
      offs.forEach((off) => {
        off();
      });
      if (current === connection) current = null;
    },
  };
  current = connection;
  return connection;
}