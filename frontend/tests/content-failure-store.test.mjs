import { V } from "./protocol-version.mjs";
import assert from "node:assert/strict";
import test, { after, afterEach } from "node:test";
import { closeServer, loadTs } from "./helper.mjs";

// El aviso de una diapositiva que no se pudo mostrar (v20): llega como evento, se ve en todas las pestañas (vive en el store) y deja de valer cuando la pantalla pasa a OTRO slide.
const sent = [];
let deliver = () => {};
globalThis.window = { external: { sendMessage: (m) => sent.push(JSON.parse(m)), receiveMessage: (cb) => { deliver = cb; } } };
const { useControlStore, connectControlStore, dismissContentFailure } = await loadTs("/src/control/store.ts");
after(closeServer);

const msg = (kind, type, payload, id = "x") => ({ v: V, id, kind, type, payload });
const send = (o) => deliver(JSON.stringify(o));
const ok = (result) => ({ ok: true, result, error: null });
const tick = (ms = 20) => new Promise((r) => setTimeout(r, ms));
const outputPayload = (seq, slideId, image = true) => ({
  seq,
  state: { schemaVersion: 5, revision: seq, master: "live", background: { kind: "none", color: "#000000", mediaUrl: null, fileName: null, muted: true, transitionMs: 0, warning: null, retry: 0 }, content: { slide: slideId ? { id: slideId, blocks: [], theme: {}, origin: null, image: image ? { url: "file:///c/a.png", preload: [], presentationId: 5, index: 6 } : null } : null, transitionMs: 0 }, overlays: { alert: null } },
  window: { isOpen: true, displayId: null, isWindowed: true, isPaused: false, pauseReason: null, autoRestore: true, emergencyHotkey: null, preferredDisplayId: null, onDisplayLost: "warnAndWait" },
});
let connection = null;
afterEach(() => { connection?.dispose(); connection = null; });

test("output.contentFailed llega al store con el texto que dice qué diapositiva falló, y se limpia al cambiar de slide, no con un cambio del mismo", async () => {
  useControlStore.setState({ output: null, contentFailure: null });
  connection = connectControlStore({ retry: { baseMs: 5, maxMs: 20 }, heartbeat: { intervalMs: 100000, staleAfterMs: 100000 } });
  await tick(10);
  send(msg("event", "output.stateChanged", outputPayload(1, "s7")));
  send(msg("event", "output.contentFailed", { reason: "decodeFailed", message: "No se pudo mostrar la diapositiva 7: el archivo no está o está dañado. La salida sigue mostrando lo anterior.", slideNumber: 7 }));
  await tick(20);
  assert.match(useControlStore.getState().contentFailure.message, /diapositiva 7/);
  assert.equal(useControlStore.getState().contentFailure.slideNumber, 7);

  send(msg("event", "output.stateChanged", outputPayload(2, "s7")));       // otro cambio de estado (una alerta, el fondo…) con el MISMO slide: el aviso sigue
  await tick(20);
  assert.notEqual(useControlStore.getState().contentFailure, null);
  send(msg("event", "output.stateChanged", outputPayload(3, "s8")));       // la pantalla pasó a OTRA diapositiva: el aviso deja de valer
  await tick(20);
  assert.equal(useControlStore.getState().contentFailure, null);

  send(msg("event", "output.contentFailed", { reason: "loadTimeout", message: "No se pudo mostrar la diapositiva 9: no cargó a tiempo.", slideNumber: 9 }));
  await tick(20);
  dismissContentFailure();
  assert.equal(useControlStore.getState().contentFailure, null, "el operador puede cerrarlo");
});