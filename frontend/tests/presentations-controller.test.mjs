import assert from "node:assert/strict";
import test, { after } from "node:test";
import { createListBackend } from "./list-fixtures.mjs";
import { tick, until } from "./song-fixtures.mjs";
import { closeServer, loadTs } from "./helper.mjs";

// Presentaciones en el PANEL (v20): controlador real + cliente IPC real + backend falso que confirma como el real (show abre la sesión, goto sin sesión falla con notLoaded, el estado confirmado
// trae el slide con `image.presentationId/index`). Todo sintético: ninguna presentación ni imagen reales.
const { createPresentationsController } = await loadTs("/src/control/presentations/controller.ts");
const model = await loadTs("/src/control/presentations/model.ts");
after(closeServer);

const FAST = { sendIntervalMs: 20, showEchoMs: 250, inflightMs: 600, refreshDelayMs: 5 };

function make(backendOptions = {}, extra = {}) {
  const b = createListBackend(backendOptions);
  b.addPresentation(5, "Culto de domingo", [false, false, true, false, false, false]);      // la diapositiva 3 (índice 2) no tiene imagen
  b.addPresentation(6, "Santa Cena", [false, false, false]);
  const c = createPresentationsController({ api: b.client, getOutput: () => b.output(), ...FAST, ...extra });
  return { b, c };
}
const liveIndex = (b) => b.output()?.state.content.slide?.image?.index ?? null;
const livePresentation = (b) => b.output()?.state.content.slide?.image?.presentationId ?? null;

// ───────────── importar ─────────────

test("Elegir archivo: abre el diálogo, la ruta elegida se importa sola y el avance por diapositiva llega a la barra", async () => {
  const { b, c } = make();
  c.pickFile();
  await until(() => b.sent("presentation.pickFile").length === 1);
  b.event("presentation.filePicked", { commandId: b.sent("presentation.pickFile")[0].id, path: "D:\\Cultos\\domingo.pptx" });
  await until(() => b.sent("presentation.import").length === 1);
  const p = b.sent("presentation.import")[0].payload;
  assert.deepEqual(p, { path: "D:\\Cultos\\domingo.pptx", title: null, longSidePx: null, replaceId: null, expectedRevision: null, asNew: false });
  const importId = b.sent("presentation.import")[0].id;
  assert.equal(c.store.getState().import.running, true);

  b.event("presentation.importProgress", { importId, phase: "convirtiendo", done: 3, total: 12 });
  await until(() => c.store.getState().import.done === 3);
  assert.deepEqual([c.store.getState().import.phase, c.store.getState().import.total], ["convirtiendo", 12]);
  assert.equal(model.progressFraction(3, 12), 0.25);
  b.event("presentation.importProgress", { importId: "otra", phase: "convirtiendo", done: 9, total: 12 });   // de otra importación: se ignora
  await tick(30);
  assert.equal(c.store.getState().import.done, 3);

  b.event("presentation.importFinished", { importId, ok: true, errorCode: null, errorMessage: null, presentationId: 5, slideCount: 14, warnings: [{ code: "hiddenSkipped", count: 1 }, { code: "pagesReplaced", count: 2 }], decision: null, alreadyImported: false });
  await until(() => !c.store.getState().import.running);
  const o = c.store.getState().outcome;
  assert.equal(o.kind, "ok");
  assert.equal(o.text, "Importada: 14 diapositivas.");
  assert.deepEqual(o.warnings, ["Se omitió 1 diapositiva oculta.", "2 páginas no se pudieron convertir y salieron en gris: revísalas."]);
  c.dispose();
});

test("una elección cancelada del diálogo no importa nada; solo .pptx, .ppt y .pdf; y no se arranca una segunda importación a la vez", async () => {
  const { b, c } = make();
  c.pickFile();
  await until(() => b.sent("presentation.pickFile").length === 1);
  b.event("presentation.filePicked", { commandId: b.sent("presentation.pickFile")[0].id, path: null });
  await tick(40);
  assert.equal(b.sent("presentation.import").length, 0);

  assert.equal(c.importFile({ path: "D:\\x\\nota.docx" }), false);
  assert.match(c.store.getState().outcome.text, /Solo se pueden importar archivos \.pptx, \.ppt o \.pdf/);
  assert.equal(c.importFile({ path: "   " }), false);
  assert.match(c.store.getState().outcome.text, /Elige un archivo/);
  assert.equal(b.sent("presentation.import").length, 0);

  assert.equal(c.importFile({ path: "D:\\x\\a.PDF" }), true);                       // la extensión no distingue mayúsculas
  assert.equal(c.importFile({ path: "D:\\x\\b.pptx" }), false);                     // ya hay una en curso
  c.pickFile();                                                                      // tampoco se abre otro diálogo
  await tick(40);
  assert.equal(b.sent("presentation.import").length, 1);
  assert.equal(b.sent("presentation.pickFile").length, 1);
  c.cancelImport();
  await until(() => b.sent("presentation.cancelImport").length === 1);
  c.dispose();
});

const FINISH = (importId, code, message, extra = {}) => ({ importId, ok: false, errorCode: code, errorMessage: message, presentationId: null, slideCount: 0, warnings: [], decision: null, alreadyImported: false, ...extra });

for (const [name, code, message, expected] of [
  ["PowerPoint abierto (el texto acordado)", "presentation.powerPointBusy", "PowerPoint está abierto. Cierra PowerPoint (guarda tus cambios) y vuelve a importar.", "PowerPoint está abierto. Cierra PowerPoint (guarda tus cambios) y vuelve a importar."],
  ["archivo con contraseña", "presentation.passwordProtected", "Esta presentación está protegida con contraseña. Quita la protección o exporta la presentación a PDF sin contraseña e impórtala.", /contraseña/],
  ["archivo dañado", "presentation.corrupt", "La presentación está dañada o incompleta. Exporta la presentación a PDF desde PowerPoint (Archivo → Exportar → PDF) e impórtala.", /dañada o incompleta/],
  ["demasiado grande", "presentation.tooLarge", "El archivo es demasiado grande (máximo 100 MiB).", /demasiado grande \(máximo 100 MiB\)/],
  ["conversor no disponible (pide PDF)", "presentation.workerUnavailable", null, /Exporta la presentación a PDF desde PowerPoint/],
  ["sin mensaje del backend: texto de respaldo para el PowerPoint abierto", "presentation.powerPointBusy", null, "PowerPoint está abierto. Cierra PowerPoint (guarda tus cambios) y vuelve a importar."],
  ["cancelada", "media.cancelled", null, /Importación cancelada/],
]) {
  test(`mensaje claro en español: ${name}`, async () => {
    const { b, c } = make();
    c.importFile({ path: "D:\\x\\c.pptx" });
    await until(() => b.sent("presentation.import").length === 1);
    b.event("presentation.importFinished", FINISH(b.sent("presentation.import")[0].id, code, message));
    await until(() => c.store.getState().outcome !== null);
    const o = c.store.getState().outcome;
    assert.equal(o.kind, code === "media.cancelled" ? "cancelled" : "error");
    if (expected instanceof RegExp) assert.match(o.text, expected); else assert.equal(o.text, expected);
    assert.equal(c.store.getState().import.running, false);
    c.dispose();
  });
}

test("reimportar una versión nueva: pregunta «Actualizar» o «Crear nueva»; Actualizar manda el id y la revisión de la existente, Crear nueva manda asNew", async () => {
  const { b, c } = make();
  c.init();
  await until(() => c.store.getState().loaded);
  c.importFile({ path: "D:\\x\\culto.pptx" });
  await until(() => b.sent("presentation.import").length === 1);
  const first = b.sent("presentation.import")[0];
  b.event("presentation.importFinished", FINISH(first.id, "presentation.needsDecision", "Ya hay una presentación parecida.", { decision: { kind: "similar", existingId: 5 } }));
  await until(() => c.store.getState().decision !== null);
  assert.equal(c.store.getState().import.running, false);
  assert.equal(c.store.getState().decision.existingId, 5);

  c.decide("update");
  await until(() => b.sent("presentation.import").length === 2);
  assert.deepEqual([b.sent("presentation.import")[1].payload.replaceId, b.sent("presentation.import")[1].payload.expectedRevision, b.sent("presentation.import")[1].payload.asNew], [5, 1, false]);
  b.event("presentation.importFinished", FINISH(b.sent("presentation.import")[1].id, "presentation.needsDecision", "Otra vez.", { decision: { kind: "similar", existingId: 5 } }));
  await until(() => c.store.getState().decision !== null);
  c.decide("new");
  await until(() => b.sent("presentation.import").length === 3);
  assert.deepEqual([b.sent("presentation.import")[2].payload.replaceId, b.sent("presentation.import")[2].payload.asNew, b.sent("presentation.import")[2].payload.path], [null, true, "D:\\x\\culto.pptx"]);
  b.event("presentation.importFinished", FINISH(b.sent("presentation.import")[2].id, "presentation.needsDecision", "Y otra.", { decision: { kind: "similar", existingId: 5 } }));
  await until(() => c.store.getState().decision !== null);
  c.decide("cancel");
  assert.equal(c.store.getState().decision, null);
  assert.equal(b.sent("presentation.import").length, 3, "cancelar no importa nada");
  assert.equal(c.store.getState().outcome.kind, "cancelled");
  c.dispose();
});

test("Actualizar se rechaza con claridad si la presentación existente ya no está (no manda una revisión inventada)", async () => {
  const { b, c } = make();
  c.init();
  await until(() => c.store.getState().loaded);
  c.importFile({ path: "D:\\x\\culto.pdf" });
  await until(() => b.sent("presentation.import").length === 1);
  b.event("presentation.importFinished", FINISH(b.sent("presentation.import")[0].id, "presentation.needsDecision", "Parecida.", { decision: { kind: "similar", existingId: 99 } }));
  await until(() => c.store.getState().decision !== null);
  c.decide("update");
  assert.match(c.store.getState().notice, /ya no está/);
  assert.equal(b.sent("presentation.import").length, 1);
  c.dispose();
});

// ───────────── borrar ─────────────

test("borrar: avisa en qué listas está ANTES de borrar y no borra hasta confirmar", async () => {
  const { b, c } = make();
  b.presentations.get(5).usedInLists = [{ id: 1, name: "Domingo", serviceDate: "2026-12-06" }, { id: 2, name: "Plantilla", serviceDate: null }];
  c.init();
  await until(() => c.store.getState().items.length === 2);
  const item = c.store.getState().items.find((i) => i.id === 5);
  c.requestDelete(item);
  await until(() => c.store.getState().confirmDelete !== null);
  const d = c.store.getState().confirmDelete;
  assert.equal(d.title, "Culto de domingo");
  assert.match(d.warning, /Está en 2 listas: «Domingo» \(2026-12-06\), «Plantilla»\. En todas quedará como «Falta»\./);
  assert.equal(b.sent("presentation.delete").length, 0, "nada se borró todavía");
  c.cancelDelete();
  assert.equal(b.sent("presentation.delete").length, 0);

  c.requestDelete(item);
  await until(() => c.store.getState().confirmDelete !== null);
  c.confirmDelete();
  await until(() => b.sent("presentation.delete").length === 1);
  assert.deepEqual(b.sent("presentation.delete")[0].payload, { id: 5, expectedRevision: 1 });

  const six = c.store.getState().items.find((i) => i.id === 6);
  c.requestDelete(six);
  await until(() => c.store.getState().confirmDelete?.id === 6);
  assert.equal(c.store.getState().confirmDelete.warning, null, "en ninguna lista: sin aviso de listas");
  c.dispose();
});

// ───────────── en vivo: show, goto y carreras ─────────────

test("la primera diapositiva abre la sesión con UN show; las siguientes son goto (solo memoria); una ráfaga se reduce a la última y queda en pantalla la última pedida", async () => {
  const { b, c } = make();
  c.showSlide(5, 0, null, true);
  await until(() => liveIndex(b) === 0);
  assert.equal(b.presentationShows().length, 1);
  for (let i = 1; i <= 5; i++) c.showSlide(5, i === 2 ? 3 : i, null, false);   // 1, 3, 3, 4, 5 (la 2 no tiene imagen)
  await until(() => liveIndex(b) === 5);
  await tick(100);
  assert.equal(liveIndex(b), 5, "la última pedida");
  assert.equal(b.presentationShows().length, 1, "la sesión no se reabre");
  assert.ok(b.presentationGotos().length <= 3, `la ráfaga no inunda el canal (${String(b.presentationGotos().length)} goto)`);
  assert.equal(b.presentationGotos().at(-1).payload.index, 5);
  c.dispose();
});

test("si la sesión se perdió (goto → presentation.notLoaded) se manda UN show con lo último pedido y sigue, sin bucles", async () => {
  const { b, c } = make();
  c.showSlide(5, 0, null, true);
  await until(() => liveIndex(b) === 0);
  b.state.presSession = null;                                    // el backend perdió la sesión (se verificó la biblioteca, se cambió la presentación…)
  c.showSlide(5, 1, null, true);
  await until(() => liveIndex(b) === 1);
  assert.equal(b.presentationShows().length, 2, "un show más, no más");
  await tick(150);
  assert.equal(b.presentationShows().length, 2);
  c.showSlide(5, 3, null, true);
  await until(() => liveIndex(b) === 3);
  assert.equal(b.presentationShows().length, 2, "con la sesión recuperada vuelve a ser goto");
  c.dispose();
});

test("cambiar de presentación mientras otra carga: no se manda nada hasta el eco de la primera y entonces gana la última pedida", async () => {
  const { b, c } = make({ autoConfirm: false });
  c.showSlide(5, 0, null, true);
  await until(() => b.presentationShows().length === 1);
  c.showSlide(6, 1, null, true);                                  // otra presentación mientras la primera aún carga
  c.showSlide(6, 2, null, true);
  await tick(60);
  assert.equal(b.presentationShows().length, 1, "no se manda otro show encima del que está en vuelo");
  assert.equal(b.presentationGotos().length, 0);

  b.confirm();                                                    // llega el eco de la primera (presentación 5, índice 0)
  await until(() => b.presentationShows().length === 2);
  assert.deepEqual([b.presentationShows()[1].payload.presentationId, b.presentationShows()[1].payload.index], [6, 2], "la última pedida, no la intermedia");
  b.confirm();
  await until(() => livePresentation(b) === 6);
  assert.equal(liveIndex(b), 2);
  c.dispose();
});

test("cambiar de diapositiva mientras el show carga: al llegar el eco se manda la última pedida", async () => {
  const { b, c } = make({ autoConfirm: false });
  c.showSlide(5, 0, null, true);
  await until(() => b.presentationShows().length === 1);
  c.showSlide(5, 1, null, false);
  c.showSlide(5, 4, null, false);
  await tick(60);
  assert.equal(b.presentationGotos().length, 0, "no hay goto mientras el show no tiene eco");
  b.confirm();
  await until(() => b.presentationGotos().length >= 1);
  assert.equal(b.presentationGotos().at(-1).payload.index, 4);
  c.dispose();
});

test("un show que nunca tiene eco (la guarda de orden lo ignoró por una Esc) NO se repite solo: no vuelve a proyectar lo que se quitó", async () => {
  const { b, c } = make({ autoConfirm: false });
  c.showSlide(5, 0, null, true);
  await until(() => b.presentationShows().length === 1);
  await tick(450);                                                // pasa el tiempo de espera del eco (250 ms) sin eco
  assert.equal(b.presentationShows().length, 1, "no se reenvía");
  assert.equal(b.presentationGotos().length, 0);
  c.showSlide(5, 1, null, true);                                  // el operador pide algo nuevo: ahora sí se manda
  await until(() => b.presentationShows().length === 2);
  c.dispose();
});

test("si el eco no llega y se pidió OTRA presentación, esa sí se atiende al vencer la espera", async () => {
  const { b, c } = make({ autoConfirm: false });
  c.showSlide(5, 0, null, true);
  await until(() => b.presentationShows().length === 1);
  c.showSlide(6, 0, null, true);
  await until(() => b.presentationShows().length === 2, 1500);
  assert.equal(b.presentationShows()[1].payload.presentationId, 6);
  c.dispose();
});

test("Esc (clear) descarta lo pendiente de una ráfaga: nada vuelve a aparecer después de quitar la diapositiva", async () => {
  const { b, c } = make();
  c.showSlide(5, 0, null, true);
  await until(() => liveIndex(b) === 0);
  c.showSlide(5, 1, null, false);
  c.showSlide(5, 3, null, false);                                  // queda un goto pendiente (60 ms de intervalo)
  c.clear();
  const gotos = b.presentationGotos().length;
  await tick(150);
  assert.equal(b.presentationGotos().length, gotos, "el goto pendiente no se mandó");
  assert.equal(b.sent("output.clearContent").length, 1);
  assert.equal(b.output().state.content.slide, null);
  assert.equal(c.live(), null);
  c.dispose();
});

// ───────────── control remoto ─────────────

test("el control remoto avanza y retrocede saltando las diapositivas sin imagen, con Inicio y Fin, y avisa al llegar al final", async () => {
  const { b, c } = make();
  const ends = [];
  c.setEndHandler((live) => ends.push(live));
  assert.equal(await c.clicker("next"), null, "sin presentación en vivo no hace nada");
  c.open(5, null);
  await until(() => liveIndex(b) === 0);
  assert.equal(await c.clicker("next"), "moved");
  await until(() => liveIndex(b) === 1);
  assert.equal(await c.clicker("next"), "moved");
  await until(() => liveIndex(b) === 3, 1500);                    // salta la 3.ª (índice 2), que no tiene imagen
  assert.equal(await c.clicker("prev"), "moved");
  await until(() => liveIndex(b) === 1);
  assert.equal(await c.clicker("last"), "moved");
  await until(() => liveIndex(b) === 5);
  assert.equal(await c.clicker("next"), "end");
  assert.equal(ends.length, 1);
  assert.equal(ends[0].presentationId, 5);
  assert.equal(await c.clicker("first"), "moved");
  await until(() => liveIndex(b) === 0);
  assert.equal(await c.clicker("prev"), "start");
  assert.equal(liveIndex(b), 0);
  c.dispose();
});

test("pulsar el clicker MUY rápido: cada pulsación avanza una (aunque la salida aún no confirme), no se salta ni retrocede, y queda la última", async () => {
  const b = createListBackend();
  b.addPresentation(7, "Larga", Array.from({ length: 30 }, () => false));
  const c = createPresentationsController({ api: b.client, getOutput: () => b.output(), ...FAST });
  c.open(7, null);
  await until(() => liveIndex(b) === 0);
  for (let i = 0; i < 12; i++) void c.clicker("next");            // 12 pulsaciones seguidas, sin esperar nada
  await until(() => liveIndex(b) === 12, 3000);
  await tick(150);
  assert.equal(liveIndex(b), 12, "12 pulsaciones = 12 diapositivas");
  assert.equal(b.presentationShows().length, 1);
  assert.ok(b.presentationGotos().length < 12, "la ráfaga se agrupó");
  const seen = b.presentationGotos().map((g) => g.payload.index);
  assert.deepEqual([...seen].sort((x, y) => x - y), seen, "los goto salieron en orden creciente: ninguna diapositiva fuera de orden");
  for (let i = 0; i < 40; i++) void c.clicker("next");            // más allá del final
  await until(() => liveIndex(b) === 29, 3000);
  await tick(100);
  assert.equal(liveIndex(b), 29);
  c.dispose();
});

test("clicker en ráfaga con una presentación cuya sesión se perdió: se recupera con un show y sigue en orden", async () => {
  const { b, c } = make();
  c.open(6, null);
  await until(() => liveIndex(b) === 0);
  b.state.presSession = null;
  void c.clicker("next"); void c.clicker("next");
  await until(() => liveIndex(b) === 2, 2000);
  assert.equal(b.presentationShows().length, 2);
  c.dispose();
});

test("model: las teclas del clicker y qué se considera en vivo", () => {
  const k = (key, extra = {}) => ({ key, ctrlKey: false, altKey: false, metaKey: false, shiftKey: false, ...extra });
  assert.equal(model.matchClickerKey(k("PageDown"), null), "next");
  assert.equal(model.matchClickerKey(k("ArrowRight"), null), "next");
  assert.equal(model.matchClickerKey(k("PageUp"), null), "prev");
  assert.equal(model.matchClickerKey(k("ArrowLeft"), null), "prev");
  assert.equal(model.matchClickerKey(k("Home"), null), "first");
  assert.equal(model.matchClickerKey(k("End"), null), "last");
  assert.equal(model.matchClickerKey(k("ArrowRight", { ctrlKey: true }), null), null, "Ctrl+→ es «elemento siguiente» de la lista");
  assert.equal(model.matchClickerKey(k("PageDown", { shiftKey: true }), null), null);
  assert.equal(model.matchClickerKey(k("ArrowRight", { ctrlKey: true, altKey: true, shiftKey: true }), null), null, "nunca los globales");
  assert.equal(model.matchClickerKey(k("ArrowRight"), { tagName: "INPUT", type: "text" }), null, "escribiendo no se interpreta");
  assert.equal(model.matchClickerKey(k("ArrowRight"), { tagName: "BUTTON" }), "next");
  assert.equal(model.matchClickerKey(k("Enter"), null), null);
  assert.equal(model.nextAvailable([{ missing: false }, { missing: true }, { missing: true }, { missing: false }], 0, 1), 3);
  assert.equal(model.nextAvailable([{ missing: false }, { missing: true }], 0, 1), null);
  assert.equal(model.edgeAvailable([{ missing: true }, { missing: false }, { missing: true }], "last"), 1);
  assert.equal(model.edgeAvailable([{ missing: true }], "first"), null);
});

test("el eco de un show es un slide NUEVO: un cambio cualquiera del estado con la misma diapositiva en pantalla no lo da por llegado (no se manda un goto antes de tiempo)", async () => {
  const { b, c } = make({ autoConfirm: false });
  c.showSlide(5, 0, null, true);
  await until(() => b.presentationShows().length === 1);
  b.confirm();                                                    // eco del primero: 5 @ 0 en pantalla, con sesión
  await until(() => livePresentation(b) === 5);
  const before = b.output();
  b.state.presSession = null;                                     // el backend perdió la sesión
  c.showSlide(5, 3, null, true);                                  // goto → notLoaded → show en vuelo
  await until(() => b.presentationShows().length === 2);
  c.showSlide(5, 4, null, false);
  b.event("output.stateChanged", before);                         // una alerta, el fondo… cualquier cambio con el MISMO slide en pantalla
  await tick(80);
  assert.equal(b.presentationGotos().filter((g) => g.payload.index === 4).length, 0, "todavía no: el show no tiene su eco");
  b.confirm();                                                    // ahora sí: el slide nuevo
  await until(() => b.presentationGotos().some((g) => g.payload.index === 4));
  c.dispose();
});