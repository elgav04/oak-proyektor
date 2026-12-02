import assert from "node:assert/strict";
import test, { after } from "node:test";
import { createListBackend, fakeFit, songOf } from "./list-fixtures.mjs";
import { tick, until } from "./song-fixtures.mjs";
import { setupDom, sleep } from "./dom.mjs";
import { closeServer, loadTs } from "./helper.mjs";

// Elementos PRESENTATION (v20) en las listas, y la pestaña «Presentaciones», con DOM simulado: activar, navegar, saltar las diapositivas sin imagen, el final del elemento según el ajuste de la lista,
// miniaturas con la diapositiva EN PANTALLA y la SIGUIENTE marcadas, el control remoto desde la lista y las carreras. Controlador real + cliente IPC real + backend falso. Todo sintético.
const win = setupDom();
for (const name of ["KeyboardEvent", "MouseEvent", "InputEvent", "HTMLInputElement", "HTMLSelectElement", "HTMLTextAreaElement", "HTMLButtonElement", "HTMLLIElement", "HTMLOListElement", "DragEvent"]) {
  if (win[name]) globalThis[name] = win[name];
}
globalThis.requestAnimationFrame = (cb) => setTimeout(cb, 0);
globalThis.cancelAnimationFrame = (id) => clearTimeout(id);
const { act, createElement } = await import("react");
const { createRoot } = await import("react-dom/client");
const { createListController } = await loadTs("/src/control/lists/controller.ts");
const { createListEditor } = await loadTs("/src/control/lists/editor.ts");
const { createPresentationsController } = await loadTs("/src/control/presentations/controller.ts");
const { activeFromOutput, stepItem, whyNotProjectable } = await loadTs("/src/control/lists/active.ts");
const { ListTab } = await loadTs("/src/control/lists/ListTab.tsx");
const { PresentationsTab } = await loadTs("/src/control/presentations/PresentationsTab.tsx");
const { usePresentationClicker } = await loadTs("/src/control/presentations/clicker.ts");
after(closeServer);

/** Lista: canción A, presentación «Culto» (6 diapositivas, la de índice 2 sin imagen), presentación «Rota» (todas sin imagen), canción B, presentación «Cena» (3). Ids de elemento 1..5. */
function scenario(options = {}) {
  const b = createListBackend(options);
  const A = b.addSong(songOf("Canción A", 2));
  const B = b.addSong(songOf("Canción B", 2));
  b.addPresentation(5, "Culto sintético", [false, false, true, false, false, false]);
  b.addPresentation(6, "Rota sintética", [true, true]);
  b.addPresentation(7, "Cena sintética", [false, false, false]);
  const list = b.addList({ name: "Domingo", date: "2026-11-29", items: [{ song: A.id }, { presentation: 5 }, { presentation: 6 }, { song: B.id }, { presentation: 7 }] });
  return { b, A, B, list };
}

function build(options = {}) {
  const s = scenario(options);
  const presentations = createPresentationsController({ api: s.b.client, getOutput: () => s.b.output(), sendIntervalMs: 20, showEchoMs: 300, inflightMs: 600, refreshDelayMs: 5 });
  const controller = createListController({ api: s.b.client, getOutput: () => s.b.output(), createFit: fakeFit, sendIntervalMs: 20, prefetchDelayMs: 10, today: () => "2026-11-29", storage: null, inflightMs: 600, presentations });
  return { ...s, presentations, controller };
}

async function make(options) {
  const m = build(options);
  await m.controller.init();
  m.presentations.init();
  await until(() => m.presentations.store.getState().loaded);
  return m;
}
const liveIndex = (b) => b.output()?.state.content.slide?.image?.index ?? null;
const go = (m, index) => { m.controller.setCursor(index); m.controller.activate(); };

test("activar una presentación de la lista manda UN presentation.show con el origen de la lista (solo ids) y el elemento activo se deriva del estado confirmado", async () => {
  const m = await make();
  go(m, 1);
  await until(() => m.b.presentationShows().length === 1);
  const p = m.b.presentationShows()[0].payload;
  assert.deepEqual([p.presentationId, p.index], [5, 0]);
  assert.deepEqual(p.origin, { playlistId: m.list.id, itemId: 2, itemType: "presentation", position: 0 });
  assert.deepEqual(Object.keys(p.origin).sort(), ["itemId", "itemType", "playlistId", "position"]);
  await until(() => liveIndex(m.b) === 0);
  const active = activeFromOutput(m.b.output(), m.controller.store.getState().list);
  assert.deepEqual([active.itemId, active.position], [2, 0]);
  assert.ok(m.b.commands.every((c) => !c.type.startsWith("playlist.")), "proyectar nunca escribe en la BD");
  m.controller.dispose(); m.presentations.dispose();
});

test("→ y ← dentro de la presentación: goto, saltando las diapositivas sin imagen; al final el ajuste de la lista («FIN» por defecto)", async () => {
  const m = await make();
  go(m, 1);
  await until(() => liveIndex(m.b) === 0);
  m.controller.nextSlide(); await until(() => liveIndex(m.b) === 1);
  m.controller.nextSlide(); await until(() => liveIndex(m.b) === 3, 1500);           // salta la de índice 2
  m.controller.prevSlide(); await until(() => liveIndex(m.b) === 1, 1500);
  for (let i = 0; i < 8; i++) { m.controller.nextSlide(); await tick(40); }
  await until(() => liveIndex(m.b) === 5, 1500);
  m.controller.nextSlide();
  await until(() => m.controller.store.getState().atEnd === true);
  assert.equal(liveIndex(m.b), 5, "se queda en la última (no pasa a otro elemento)");
  assert.equal(m.b.presentationShows().length, 1, "una sola sesión: todo lo demás fue goto");
  m.controller.dispose(); m.presentations.dispose();
});

test("al terminar la última diapositiva con «seguir» pasa al siguiente elemento proyectable (salta la presentación sin imágenes) y con «quitar» limpia la pantalla", async () => {
  const m = await make({ onItemEnd: "next" });
  m.b.state.playlistSettings = { onItemEnd: "next" };
  await m.controller.reload();
  go(m, 1);
  await until(() => liveIndex(m.b) === 0);
  m.presentations.showSlide(5, 5, { playlistId: m.list.id, itemId: 2, itemType: "presentation", position: 5 }, true);
  await until(() => liveIndex(m.b) === 5);
  m.controller.nextSlide();
  await until(() => m.b.shows().length === 1);                                         // la canción B (la presentación «Rota» no se puede proyectar)
  assert.equal(m.b.output().state.content.slide.origin.itemId, 4);
  m.controller.dispose(); m.presentations.dispose();

  const c = await make({ onItemEnd: "clear" });
  c.b.state.playlistSettings = { onItemEnd: "clear" };
  await c.controller.reload();
  go(c, 4);
  await until(() => liveIndex(c.b) === 0);
  c.presentations.showSlide(7, 2, { playlistId: c.list.id, itemId: 5, itemType: "presentation", position: 2 }, true);
  await until(() => liveIndex(c.b) === 2);
  c.controller.nextSlide();
  await until(() => c.b.sent("output.clearContent").length === 1);
  assert.equal(c.b.output().state.content.slide, null);
  c.controller.dispose(); c.presentations.dispose();
});

test("el control remoto (clicker) llega al final de una presentación de la lista y manda el mismo ajuste de la lista: «FIN» o siguiente elemento", async () => {
  const m = await make();
  go(m, 4);
  await until(() => liveIndex(m.b) === 0);
  assert.equal(await m.presentations.clicker("next"), "moved"); await until(() => liveIndex(m.b) === 1);
  assert.equal(await m.presentations.clicker("next"), "moved"); await until(() => liveIndex(m.b) === 2);
  assert.equal(await m.presentations.clicker("next"), "end");
  await until(() => m.controller.store.getState().atEnd === true);
  assert.equal(liveIndex(m.b), 2);
  m.controller.dispose(); m.presentations.dispose();
});

// ───────────── Origen de una diapositiva dentro de una LISTA (bug de la prueba de escritorio, 2026-12-02) ─────────────
// El backend rechaza un show/goto cuyo origen no sea «presentation» con la MISMA posición que la diapositiva pedida (`PresentationHandlers.ValidateTarget`); el backend falso aplica la misma regla.
// Antes, el control remoto (clicker) mandaba el origen del ancla CON LA POSICIÓN DE LA DIAPOSITIVA ANTERIOR.

const validOrigins = (b) => b.presentationGotos().concat(b.presentationShows()).every((c) => !c.payload.origin || (c.payload.origin.itemType === "presentation" && c.payload.origin.position === c.payload.index));

test("clicker sobre un elemento de la lista: siguiente, anterior, Inicio y Fin mandan un origen de ESA diapositiva (nunca rechazado) y el activo sigue derivándose del estado confirmado", async () => {
  const m = await make();
  go(m, 1);
  await until(() => liveIndex(m.b) === 0);
  assert.equal(await m.presentations.clicker("next"), "moved"); await until(() => liveIndex(m.b) === 1);
  assert.equal(await m.presentations.clicker("next"), "moved"); await until(() => liveIndex(m.b) === 3, 1500);   // salta la 2 (sin imagen)
  assert.equal(await m.presentations.clicker("prev"), "moved"); await until(() => liveIndex(m.b) === 1, 1500);
  assert.equal(await m.presentations.clicker("last"), "moved"); await until(() => liveIndex(m.b) === 5);
  assert.equal(await m.presentations.clicker("first"), "moved"); await until(() => liveIndex(m.b) === 0);
  assert.deepEqual(m.b.rejectedOrigins(), [], "ningún goto con un origen que el backend rechazaría");
  assert.ok(validOrigins(m.b));
  const slide = m.b.output().state.content.slide;
  assert.deepEqual(slide.origin, { playlistId: m.list.id, itemId: 2, itemType: "presentation", position: 0 }, "el origen que confirma el backend es el de la diapositiva en pantalla");
  const active = activeFromOutput(m.b.output(), m.controller.store.getState().list);
  assert.deepEqual([active.itemId, active.position], [2, 0]);
  m.controller.dispose(); m.presentations.dispose();
});

test("una ráfaga del clicker sobre un elemento de la lista (varias pulsaciones sin esperar el eco) tampoco manda orígenes con la posición vieja", async () => {
  const m = await make();
  go(m, 4);
  await until(() => liveIndex(m.b) === 0);
  void m.presentations.clicker("next"); void m.presentations.clicker("next");
  await until(() => liveIndex(m.b) === 2, 1500);
  assert.deepEqual(m.b.rejectedOrigins(), []);
  assert.equal(m.b.output().state.content.slide.origin.position, 2);
  m.controller.dispose(); m.presentations.dispose();
});

test("flechas de la lista y tira de miniaturas de la fila activa: orígenes válidos en cada diapositiva", async () => {
  const m = await make();
  go(m, 1);
  await until(() => liveIndex(m.b) === 0);
  m.controller.nextSlide(); await until(() => liveIndex(m.b) === 1);
  m.controller.nextSlide(); await until(() => liveIndex(m.b) === 3, 1500);
  m.controller.prevSlide(); await until(() => liveIndex(m.b) === 1, 1500);
  m.controller.projectSlide(2, 4);                                                       // clic en una miniatura de la tira (elemento 2)
  await until(() => liveIndex(m.b) === 4);
  assert.deepEqual(m.b.rejectedOrigins(), []);
  assert.deepEqual(m.b.output().state.content.slide.origin, { playlistId: m.list.id, itemId: 2, itemType: "presentation", position: 4 });
  m.controller.dispose(); m.presentations.dispose();
});

test("«Seguir al terminar» en la última diapositiva: con el clicker y con la flecha de la lista, FIN y siguiente elemento siguen funcionando (y sin orígenes rechazados)", async () => {
  const m = await make({ onItemEnd: "next" });
  m.b.state.playlistSettings = { onItemEnd: "next" };
  await m.controller.reload();
  go(m, 1);
  await until(() => liveIndex(m.b) === 0);
  assert.equal(await m.presentations.clicker("last"), "moved"); await until(() => liveIndex(m.b) === 5);
  assert.equal(await m.presentations.clicker("next"), "end");                            // el clicker llega al final del elemento
  await until(() => m.b.shows().length === 1);                                           // y pasa a la canción B (la presentación «Rota» no se proyecta)
  assert.equal(m.b.output().state.content.slide.origin.itemId, 4);
  assert.deepEqual(m.b.rejectedOrigins(), []);
  m.controller.dispose(); m.presentations.dispose();

  const c = await make();                                                                // por omisión: FIN con la flecha de la lista
  go(c, 4);
  await until(() => liveIndex(c.b) === 0);
  assert.equal(await c.presentations.clicker("last"), "moved"); await until(() => liveIndex(c.b) === 2);
  c.controller.nextSlide();
  await until(() => c.controller.store.getState().atEnd === true);
  assert.equal(liveIndex(c.b), 2);
  assert.deepEqual(c.b.rejectedOrigins(), []);
  c.controller.dispose(); c.presentations.dispose();
});

test("show desde la lista y desde la pestaña «Presentaciones» producen, en las mismas condiciones, un goto válido: con origen de la lista y con origen nulo", async () => {
  for (const origin of [null, { playlistId: 1, itemId: 2, itemType: "presentation", position: 1 }]) {
    const m = await make();
    m.presentations.showSlide(5, 1, origin, true);
    await until(() => liveIndex(m.b) === 1);
    assert.equal(await m.presentations.clicker("next"), "moved");
    await until(() => liveIndex(m.b) === 3, 1500);                                       // la 2 no tiene imagen
    assert.equal(await m.presentations.clicker("prev"), "moved");
    await until(() => liveIndex(m.b) === 1, 1500);
    assert.deepEqual(m.b.rejectedOrigins(), [], origin ? "desde la lista" : "desde la pestaña");
    const sent = m.b.presentationGotos();
    assert.ok(sent.length >= 2);
    for (const g of sent) assert.deepEqual(g.payload.origin === null ? null : g.payload.origin.position, origin === null ? null : g.payload.index);
    assert.ok(validOrigins(m.b));
    m.presentations.dispose(); m.controller.dispose();
  }
});

test("recargar el panel con la presentación en pantalla: el panel nuevo deriva todo del estado confirmado y su primer clicker manda un origen válido", async () => {
  const m = await make();
  go(m, 1);
  await until(() => liveIndex(m.b) === 0);
  m.controller.nextSlide(); await until(() => liveIndex(m.b) === 1);
  m.controller.dispose(); m.presentations.dispose();                                     // «recargar»: controladores nuevos sobre el MISMO backend (sin sesión en el panel)
  const presentations = createPresentationsController({ api: m.b.client, getOutput: () => m.b.output(), sendIntervalMs: 20, showEchoMs: 300, inflightMs: 600, refreshDelayMs: 5 });
  const controller = createListController({ api: m.b.client, getOutput: () => m.b.output(), createFit: fakeFit, sendIntervalMs: 20, prefetchDelayMs: 10, today: () => "2026-11-29", storage: null, inflightMs: 600, presentations });
  await controller.init(); presentations.init();
  await until(() => presentations.store.getState().loaded);
  assert.equal(await presentations.clicker("next"), "moved");
  await until(() => liveIndex(m.b) === 3, 1500);
  controller.nextSlide();
  await until(() => liveIndex(m.b) === 4 || liveIndex(m.b) === 5, 1500);
  assert.deepEqual(m.b.rejectedOrigins(), []);
  const origin = m.b.output().state.content.slide.origin;
  assert.deepEqual([origin.itemId, origin.position], [2, liveIndex(m.b)]);
  controller.dispose(); presentations.dispose();
});

test("la MISMA presentación dos veces en la lista: cada fila navega con SU origen (itemId propio) y el activo no se confunde", async () => {
  const b = createListBackend({});
  b.addPresentation(5, "Culto sintético", [false, false, false, false]);
  const list = b.addList({ name: "Domingo", date: "2026-11-29", items: [{ presentation: 5 }, { presentation: 5 }] });
  const presentations = createPresentationsController({ api: b.client, getOutput: () => b.output(), sendIntervalMs: 20, showEchoMs: 300, inflightMs: 600, refreshDelayMs: 5 });
  const controller = createListController({ api: b.client, getOutput: () => b.output(), createFit: fakeFit, sendIntervalMs: 20, prefetchDelayMs: 10, today: () => "2026-11-29", storage: null, inflightMs: 600, presentations });
  await controller.init(); presentations.init();
  await until(() => presentations.store.getState().loaded);
  go({ controller }, 1);
  await until(() => liveIndex(b) === 0);
  assert.equal(b.output().state.content.slide.origin.itemId, 2);
  assert.equal(await presentations.clicker("next"), "moved"); await until(() => liveIndex(b) === 1);
  controller.nextSlide(); await until(() => liveIndex(b) === 2);
  assert.deepEqual(b.rejectedOrigins(), []);
  const origin = b.output().state.content.slide.origin;
  assert.deepEqual([origin.itemId, origin.position], [2, 2], "sigue siendo la segunda fila");
  const active = activeFromOutput(b.output(), controller.store.getState().list);
  assert.deepEqual([active.itemId, active.position], [2, 2]);
  controller.dispose(); presentations.dispose();
  assert.ok(list);
});

test("playlist.duplicate sobre una lista con un elemento PRESENTATION: navegar en el duplicado y en el original manda orígenes válidos, cada uno con SU lista y SU itemId", async () => {
  const m = await make();
  m.b.client.send("playlist.duplicate", { id: m.list.id, name: "Copia del domingo", serviceDate: "2026-12-06" });
  await until(() => m.b.sent("playlist.duplicate").length === 1);
  await m.controller.reload();
  await until(() => m.controller.store.getState().lists.length === 2);
  const copyId = m.controller.store.getState().lists.find((l) => l.id !== m.list.id).id;

  // La copia: elementos nuevos con otros ids.
  await m.controller.openList(copyId);
  const copyItems = m.controller.store.getState().list.items;
  const copyItem = copyItems.find((i) => i.itemType === "presentation" && i.presentationId === 5);
  assert.ok(copyItem && copyItem.id !== 2, "el elemento duplicado tiene otro itemId");
  go(m, copyItems.indexOf(copyItem));
  await until(() => liveIndex(m.b) === 0);
  assert.deepEqual(m.b.output().state.content.slide.origin, { playlistId: copyId, itemId: copyItem.id, itemType: "presentation", position: 0 });
  assert.equal(await m.presentations.clicker("next"), "moved"); await until(() => liveIndex(m.b) === 1);
  m.controller.nextSlide(); await until(() => liveIndex(m.b) === 3, 1500);               // salta la 2 (sin imagen)
  m.controller.projectSlide(copyItem.id, 5); await until(() => liveIndex(m.b) === 5);
  assert.equal(await m.presentations.clicker("first"), "moved"); await until(() => liveIndex(m.b) === 0);
  assert.deepEqual(m.b.output().state.content.slide.origin, { playlistId: copyId, itemId: copyItem.id, itemType: "presentation", position: 0 });
  assert.deepEqual(activeFromOutput(m.b.output(), m.controller.store.getState().list).itemId, copyItem.id);

  // El original sigue navegando con SUS ids.
  await m.controller.openList(m.list.id);
  go(m, 1);
  await until(() => m.b.output().state.content.slide?.origin?.playlistId === m.list.id && liveIndex(m.b) === 0);
  assert.equal(await m.presentations.clicker("next"), "moved"); await until(() => liveIndex(m.b) === 1);
  m.controller.nextSlide(); await until(() => liveIndex(m.b) === 3, 1500);
  assert.equal(await m.presentations.clicker("last"), "moved"); await until(() => liveIndex(m.b) === 5);
  assert.deepEqual(m.b.output().state.content.slide.origin, { playlistId: m.list.id, itemId: 2, itemType: "presentation", position: 5 });

  assert.deepEqual(m.b.rejectedOrigins(), [], "ningún show/goto con un origen que el backend rechazaría");
  for (const c of m.b.presentationGotos().concat(m.b.presentationShows())) {
    const o = c.payload.origin;
    assert.ok(o && o.itemType === "presentation" && o.position === c.payload.index, "origen de ESA diapositiva");
    assert.ok((o.playlistId === copyId && o.itemId === copyItem.id) || (o.playlistId === m.list.id && o.itemId === 2), "cada origen lleva el par lista/elemento de una sola de las dos listas");
  }
  m.controller.dispose(); m.presentations.dispose();
});

test("una presentación sin ninguna imagen no se proyecta: Ctrl+→ la salta con aviso, activarla explica por qué y no manda nada", async () => {
  const m = await make();
  const items = m.controller.store.getState().list.items;
  assert.equal(items[2].projectable, false);
  assert.match(whyNotProjectable(items[2]), /no le queda ninguna diapositiva con imagen/);
  assert.equal(stepItem(items, 1, 1).index, 3, "salta la presentación sin imágenes");
  assert.equal(stepItem(items, 1, 1).skipped.length, 1);
  go(m, 2);
  await tick(60);
  assert.equal(m.b.presentationShows().length, 0);
  assert.match(m.controller.store.getState().notice, /no le queda ninguna diapositiva con imagen/);
  m.controller.nextItem();                                                              // desde el cursor: salta a la canción B
  m.controller.dispose(); m.presentations.dispose();
});

test("activar una presentación cuya primera diapositiva falta abre la primera que sí tiene imagen", async () => {
  const m = await make();
  m.b.presentations.get(7).slides[0].missing = true;
  m.presentations.store.setState({ details: {} });
  go(m, 4);
  await until(() => liveIndex(m.b) === 1);
  assert.equal(m.b.presentationShows()[0].payload.index, 1);
  assert.equal(m.b.presentationShows()[0].payload.origin.position, 1, "el origen lleva la posición real");
  m.controller.dispose(); m.presentations.dispose();
});

test("carrera: activar una presentación y enseguida otro elemento: gana el último pedido; Esc descarta lo pendiente", async () => {
  const m = await make();
  go(m, 1);
  go(m, 3);                                                                            // la canción B justo después
  await until(() => m.b.shows().length >= 1);
  await tick(150);
  assert.equal(m.b.output().state.content.slide.image ?? null, null, "la presentación no pisó a la canción pedida después");
  assert.equal(m.b.output().state.content.slide.origin.itemId, 4);
  go(m, 1);
  await until(() => liveIndex(m.b) === 0);
  m.controller.nextSlide(); m.controller.nextSlide();
  m.controller.clear();
  await tick(200);
  assert.equal(m.b.output().state.content.slide, null, "Esc gana a los avances pendientes");
  m.controller.dispose(); m.presentations.dispose();
});

test("el modo EDITAR añade una presentación (playlist.addItem con su id) y el elemento nuevo aparece con su título y diapositivas", async () => {
  const m = await make();
  const editor = createListEditor({ api: m.b.client, list: m.controller, today: () => "2026-11-29", searchDebounceMs: 5, confirmTimeoutMs: 2000 });
  m.controller.setMode("edit");
  editor.addPresentation(7, "end");
  await until(() => m.b.sent("playlist.addItem").length === 1);
  const d = m.b.sent("playlist.addItem")[0].payload.item;
  assert.deepEqual([d.itemType, d.presentationId, d.songId, d.mediaId ?? null], ["presentation", 7, null, null]);
  await until(() => m.controller.store.getState().list.items.length === 6);
  const added = m.controller.store.getState().list.items[5];
  assert.deepEqual([added.itemType, added.title, added.slideCount], ["presentation", "Cena sintética", 3]);
  editor.dispose(); m.controller.dispose(); m.presentations.dispose();
});

// ───────────── DOM ─────────────

async function mountTab(Component, props) {
  const container = win.document.createElement("div");
  win.document.body.appendChild(container);
  const root = createRoot(container);
  const render = async () => { await act(async () => { root.render(createElement(Component, props())); }); };
  await render();
  const settle = async (ms = 80) => { await act(async () => { await sleep(ms); }); await render(); };
  await settle(60);
  return { container, render, settle, q: (sel) => container.querySelector(sel), qa: (sel) => [...container.querySelectorAll(sel)], unmount: async () => { await act(async () => { root.unmount(); }); } };
}

test("pestaña Presentaciones: la lista, la cuadrícula con la diapositiva EN PANTALLA marcada y la SIGUIENTE visible, clic en una miniatura la proyecta", async () => {
  const m = await make();
  m.b.presentations.get(5).slides[3].missing = true;                                   // la que sigue a la 2.ª también falta: la «siguiente» salta
  m.presentations.select(5);
  await until(() => m.presentations.store.getState().details[5]);
  m.presentations.showSlide(5, 1, null, true);
  await until(() => liveIndex(m.b) === 1);
  const t = await mountTab(PresentationsTab, () => ({ controller: m.presentations, connected: true, output: m.b.output() }));
  assert.equal(t.qa('[data-testid="presentation-row"]').length, 3);
  const live = t.qa('[data-slide-index][data-live="true"]');
  assert.deepEqual(live.map((n) => n.dataset.slideIndex), ["1"]);
  assert.match(live[0].textContent, /EN PANTALLA/);
  const next = t.qa('[data-slide-index][data-next="true"]');
  assert.deepEqual(next.map((n) => n.dataset.slideIndex), ["4"], "la siguiente que SÍ tiene imagen (se saltan la 3.ª y la 4.ª)");
  assert.match(next[0].textContent, /SIGUIENTE/);
  assert.equal(t.q('[data-testid="live-badge"]').dataset.status, "live");
  assert.equal(t.qa('[data-slide-index][data-missing="true"]').length, 2);

  await act(async () => { t.q('[data-slide-index="4"]').dispatchEvent(new win.MouseEvent("click", { bubbles: true })); });
  await until(() => liveIndex(m.b) === 4);
  m.b.setMaster("black");
  await t.render();
  assert.match(t.q('[data-testid="live-badge"]').textContent, /OCULTO · Negro/);
  await t.unmount(); m.controller.dispose(); m.presentations.dispose();
});

test("pestaña Presentaciones: barra de progreso por diapositiva, Cancelar, la decisión «Actualizar»/«Crear nueva» y los mensajes", async () => {
  const m = await make();
  const t = await mountTab(PresentationsTab, () => ({ controller: m.presentations, connected: true, output: m.b.output() }));
  m.presentations.importFile({ path: "D:\\Cultos\\domingo.pptx" });
  await until(() => m.b.sent("presentation.import").length === 1);
  const id = m.b.sent("presentation.import")[0].id;
  m.b.event("presentation.importProgress", { importId: id, phase: "convirtiendo", done: 3, total: 12 });
  await until(() => m.presentations.store.getState().import.done === 3);
  await t.settle(40);
  assert.match(t.q('[data-testid="slide-progress"]').textContent, /Diapositiva 3 de 12/);
  assert.equal(t.q("progress").value, 0.25);
  const cancel = t.qa("button").find((b) => b.textContent === "Cancelar");
  await act(async () => { cancel.dispatchEvent(new win.MouseEvent("click", { bubbles: true })); });
  await until(() => m.b.sent("presentation.cancelImport").length === 1);

  m.b.event("presentation.importFinished", { importId: id, ok: false, errorCode: "presentation.needsDecision", errorMessage: "Ya hay una presentación parecida.", presentationId: null, slideCount: 0, warnings: [], decision: { kind: "similar", existingId: 5 }, alreadyImported: false });
  await until(() => m.presentations.store.getState().decision !== null);
  await t.settle(40);
  const buttons = t.qa('[data-testid="import-decision"] button').map((b) => b.textContent);
  assert.deepEqual(buttons, ["Actualizar", "Crear nueva", "Cancelar"]);
  await t.unmount(); m.controller.dispose(); m.presentations.dispose();
});

test("arrastrar un archivo al panel NO lo abre ni reemplaza la página: se impide y se explica cómo importarlo", async () => {
  const m = await make();
  const CLICKER = ({ controller }) => { usePresentationClicker(controller); return null; };
  const t = await mountTab(CLICKER, () => ({ controller: m.presentations }));
  const over = new win.Event("dragover", { bubbles: true, cancelable: true });
  Object.defineProperty(over, "dataTransfer", { value: { types: ["Files"], files: [] } });
  win.dispatchEvent(over);
  assert.equal(over.defaultPrevented, true, "sin esto el navegador abriría el archivo y reemplazaría el panel");
  const drop = new win.Event("drop", { bubbles: true, cancelable: true });
  Object.defineProperty(drop, "dataTransfer", { value: { types: ["Files"], files: [{ name: "domingo.pptx" }] } });
  win.dispatchEvent(drop);
  assert.equal(drop.defaultPrevented, true);
  assert.match(m.presentations.store.getState().outcome.text, /No se puede importar «domingo\.pptx» arrastrándolo.*Elegir archivo/);
  assert.equal(m.b.sent("presentation.import").length, 0);
  await t.unmount(); m.controller.dispose(); m.presentations.dispose();
});

test("las teclas del clicker valen desde CUALQUIER pestaña mientras la presentación se VE, y la pestaña no las atiende a la vez; con Texto limpio o sin presentación vuelven a ser de la pestaña", async () => {
  const m = await make();
  const seen = [];
  const TAB = ({ controller }) => { usePresentationClicker(controller); return createElement("div", { "data-testid": "otra-pestana" }); };
  const t = await mountTab(TAB, () => ({ controller: m.presentations }));
  win.addEventListener("keydown", (e) => { seen.push(e.key); });                          // lo que haría «la pestaña abierta» (Biblia, Canciones…)
  const press = async (key, opts = {}, target = win.document.body) => {
    let event;
    await act(async () => { event = new win.KeyboardEvent("keydown", { key, bubbles: true, cancelable: true, ...opts }); target.dispatchEvent(event); await sleep(0); });
    return event;
  };
  let e = await press("PageDown");
  assert.equal(e.defaultPrevented, false, "sin presentación en vivo la tecla es de la pestaña");
  assert.deepEqual(seen, ["PageDown"]);

  m.presentations.open(5, null);
  await until(() => liveIndex(m.b) === 0);
  await t.render();
  seen.length = 0;
  e = await press("PageDown");
  await until(() => liveIndex(m.b) === 1);
  assert.equal(e.defaultPrevented, true);
  assert.deepEqual(seen, [], "la pestaña abierta NO recibe la tecla (captura + stopImmediatePropagation)");
  await press("ArrowLeft"); await until(() => liveIndex(m.b) === 0);
  await press("End"); await until(() => liveIndex(m.b) === 5);
  await press("Home"); await until(() => liveIndex(m.b) === 0);
  e = await press("ArrowRight", { ctrlKey: true });
  assert.equal(e.defaultPrevented, false, "Ctrl+→ no es del clicker");
  const input = win.document.createElement("input"); win.document.body.appendChild(input);
  e = await press("ArrowRight", {}, input);
  assert.equal(e.defaultPrevented, false, "escribiendo, las flechas son del cuadro de texto");

  m.b.setMaster("clearText");
  seen.length = 0;
  e = await press("PageDown");
  assert.equal(e.defaultPrevented, false, "con Texto limpio la presentación no se ve: las teclas vuelven a la pestaña");
  assert.deepEqual(seen, ["PageDown"]);
  await t.unmount(); m.controller.dispose(); m.presentations.dispose();
});

test("la lista en vivo muestra la tira de miniaturas de la presentación con la diapositiva EN PANTALLA y la SIGUIENTE marcadas, y la fila dice cuántas diapositivas tiene o por qué no se puede proyectar", async () => {
  const m = await make();
  const editor = createListEditor({ api: m.b.client, list: m.controller, today: () => "2026-11-29", searchDebounceMs: 5, confirmTimeoutMs: 2000 });
  go(m, 1);
  await until(() => liveIndex(m.b) === 1 || liveIndex(m.b) === 0);
  m.presentations.showSlide(5, 1, { playlistId: m.list.id, itemId: 2, itemType: "presentation", position: 1 }, true);
  await until(() => liveIndex(m.b) === 1);
  const t = await mountTab(ListTab, () => ({ controller: m.controller, editor, connected: true, output: m.b.output(), presentations: m.presentations }));
  await t.settle(100);
  const strip = t.q('[data-testid="presentation-strip"]');
  assert.ok(strip, "hay tira de miniaturas");
  assert.deepEqual([...strip.querySelectorAll('[data-live="true"]')].map((n) => n.dataset.slideIndex ?? n.textContent.split(" ")[0]).length, 1);
  assert.equal(strip.querySelectorAll('[data-next="true"]').length, 1);
  assert.match(strip.textContent, /EN PANTALLA/);
  assert.match(t.q('[data-item-id="2"]').textContent, /6 diapositivas/);
  assert.match(t.q('[data-item-id="3"]').textContent, /no le queda ninguna diapositiva con imagen/);
  await t.unmount(); editor.dispose(); m.controller.dispose(); m.presentations.dispose();
});