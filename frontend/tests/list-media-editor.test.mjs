import assert from "node:assert/strict";
import test, { after } from "node:test";
import { createListBackend, fakeFit, songOf } from "./list-fixtures.mjs";
import { until } from "./song-fixtures.mjs";
import { closeServer, loadTs } from "./helper.mjs";

// Modo EDITAR con medios (v19): editor real + controlador real + cliente IPC real + backend falso con la misma semántica de revisión. Datos SINTÉTICOS.
const { createListController } = await loadTs("/src/control/lists/controller.ts");
const { createListEditor } = await loadTs("/src/control/lists/editor.ts");
const { itemAsNew } = await loadTs("/src/control/lists/editModel.ts");
const { sendSongBackground } = await loadTs("/src/control/songBackground.ts");
const { saveBlocker } = await loadTs("/src/control/songs/controller.ts");
after(closeServer);

async function make() {
  const b = createListBackend();
  const A = b.addSong(songOf("Canción A", 2));
  b.addMedia(10, "video", "Testimonio sintético");
  b.addMedia(11, "audio", "Pista sintética");
  const list = b.addList({ name: "Domingo", date: "2026-11-29", items: [{ song: A.id }] });
  const ctl = createListController({ api: b.client, getOutput: () => b.output(), createFit: fakeFit, prefetchDelayMs: 5, sendIntervalMs: 20, today: () => "2026-11-29", storage: null });
  await ctl.init();
  const editor = createListEditor({ api: b.client, list: ctl, today: () => "2026-11-29", searchDebounceMs: 5, confirmTimeoutMs: 600 });
  ctl.setMode("edit");
  await editor.enter();
  const items = () => ctl.store.getState().list?.items ?? [];
  const idle = async () => {
    await until(() => editor.store.getState().busy === 0);
    await until(() => editor.store.getState().localOrder === null && ctl.store.getState().list?.revision === b.lists.get(list.id).revision, 3000);
  };
  return { b, A, list, ctl, editor, items, idle, dispose: () => { editor.dispose(); ctl.dispose(); } };
}

test("añadir un video y un audio: UN playlist.addItem cada uno, con sus opciones (nulo = el valor por defecto del tipo), y la lista los muestra", async () => {
  const m = await make();
  m.editor.addMedia(10, { startMode: null, onEnd: "NEXT", loop: false }, "end");
  m.editor.addMedia(11, { startMode: "PLAY", onEnd: "BACK", loop: true }, "end");
  await m.idle();
  const adds = m.b.sent("playlist.addItem");
  assert.equal(adds.length, 2);
  assert.deepEqual([adds[0].payload.item.itemType, adds[0].payload.item.mediaId, adds[0].payload.item.startMode, adds[0].payload.item.onEnd], ["media", 10, null, "NEXT"]);
  assert.deepEqual([adds[1].payload.item.startMode, adds[1].payload.item.loop], ["PLAY", true]);
  assert.deepEqual(m.items().map((i) => i.itemType), ["song", "media", "media"]);
  assert.deepEqual(m.items().slice(1).map((i) => [i.mediaKind, i.startMode, i.onEnd, i.loop]), [["video", "PLAY", "NEXT", false], ["audio", "PLAY", "BACK", true]]);
  assert.ok([...new Set(m.b.commands.map((c) => c.type))].every((t) => t.startsWith("playlist.")), "el editor no toca la salida ni reproduce nada");
  m.dispose();
});

test("cambiar las opciones de un medio: UN playlist.updateItem con la revisión vigente y SOLO lo que cambió; sin cambios no manda nada", async () => {
  const m = await make();
  m.editor.addMedia(10, { startMode: null, onEnd: null, loop: false }, "end");
  await m.idle();
  const id = m.items()[1].id;
  m.editor.setMediaOptions(id, { onEnd: "STAY" });
  await m.idle();
  const upd = m.b.sent("playlist.updateItem");
  assert.equal(upd.length, 1);
  assert.deepEqual([upd[0].payload.startMode, upd[0].payload.onEnd, upd[0].payload.loop, upd[0].payload.title], [null, "STAY", null, null]);
  assert.equal(m.items()[1].onEnd, "STAY");
  m.editor.setMediaOptions(id, { onEnd: "STAY", startMode: "PLAY", loop: false });   // idéntico a lo guardado: el backend no contestaría con un evento
  await new Promise((r) => setTimeout(r, 50));
  assert.equal(m.b.sent("playlist.updateItem").length, 1);
  m.editor.setMediaOptions(id, { loop: true });
  await m.idle();
  assert.equal(m.items()[1].loop, true);
  m.dispose();
});

test("duplicar un medio copia sus opciones; uno faltante (medio borrado) no se duplica y se avisa", async () => {
  const m = await make();
  m.editor.addMedia(10, { startMode: "READY", onEnd: "NEXT", loop: true }, "end");
  await m.idle();
  const media = m.items()[1];
  assert.deepEqual(itemAsNew(media), { itemType: "media", songId: null, bookNumber: null, chapter: null, verseStart: null, verseEnd: null, bibleAbbreviation: null, title: null, note: null, clearOnActivate: false, mediaId: 10, startMode: "READY", onEnd: "NEXT", loop: true });
  assert.equal(itemAsNew({ ...media, isMissing: true }), null);
  assert.equal(itemAsNew({ ...media, mediaId: null }), null);
  m.dispose();
});

test("un medio que ya no existe: el backend rechaza añadirlo y el editor lo avisa sin romper la lista", async () => {
  const m = await make();
  m.editor.addMedia(999, { startMode: null, onEnd: null, loop: false }, "end");
  await until(() => m.editor.store.getState().message !== null);
  assert.equal(m.items().length, 1);
  m.dispose();
});

test("fondo de canción: uno de la BIBLIOTECA va por media.setBackground (nunca una ruta); uno heredado por ruta sigue yendo por output.setBackground", () => {
  const sent = [];
  const api = { send: (type, payload) => { sent.push([type, payload]); return `c${sent.length}`; } };
  assert.equal(sendSongBackground(api, { kind: "media", path: null, color: null, muted: true, mediaId: 10, loop: true }, 600), "c1");
  assert.deepEqual(sent[0], ["media.setBackground", { mediaId: 10, muted: true, transitionMs: 600, loop: true }]);
  sendSongBackground(api, { kind: "video", path: "C:\\fondos\\a.mp4", color: null, muted: true, mediaId: null, loop: true }, 600);
  assert.equal(sent[1][0], "output.setBackground");
  assert.equal(sent[1][1].path, "C:\\fondos\\a.mp4");
  sendSongBackground(api, { kind: "color", path: null, color: "#112233", muted: true, mediaId: null, loop: true }, 600);
  assert.deepEqual([sent[2][1].kind, sent[2][1].path], ["color", null]);
});

test("fondo de canción SIN bucle: el valor guardado de la canción viaja en media.setBackground y en output.setBackground", () => {
  const sent = [];
  const api = { send: (type, payload) => { sent.push([type, payload]); return "c"; } };
  sendSongBackground(api, { kind: "media", path: null, color: null, muted: true, mediaId: 10, loop: false }, 600);
  sendSongBackground(api, { kind: "video", path: "C:\\fondos\\a.mp4", color: null, muted: true, mediaId: null, loop: false }, 600);
  assert.equal(sent[0][1].loop, false);
  assert.equal(sent[1][1].loop, false);
});

test("no se guarda una canción con «medio de la biblioteca» sin elegir el medio", () => {
  const editor = (background) => ({ title: "Canción", parse: { errors: [] }, order: [{ uid: "a" }], sections: [{ uid: "a", label: "Verso 1", text: "x", serverId: null, kind: "verse" }], background });
  assert.match(saveBlocker(editor({ kind: "media", path: null, color: null, muted: true, mediaId: null })) ?? "", /medio de la biblioteca/);
  assert.equal(saveBlocker(editor({ kind: "media", path: null, color: null, muted: true, mediaId: 10 })), null);
  assert.equal(saveBlocker(editor(null)), null);
});
