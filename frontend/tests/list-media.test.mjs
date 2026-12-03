import assert from "node:assert/strict";
import test, { after } from "node:test";
import { createListBackend, fakeFit, songOf } from "./list-fixtures.mjs";
import { tick, until } from "./song-fixtures.mjs";
import { closeServer, loadTs } from "./helper.mjs";

// Elementos de MEDIO (v19) en la lista de culto: controlador real + cliente IPC real + backend falso que confirma como el real (foreground con origin, audio.stateChanged, media.ended).
// Nada de medios reales: solo ids y nombres inventados.
const { createListController } = await loadTs("/src/control/lists/controller.ts");
const { activeFromOutput, listLiveStatus, stepItem } = await loadTs("/src/control/lists/active.ts");
after(closeServer);

/** Lista: canción A, video «Testimonio» (arranca solo, vuelve), audio «Pista» (listo), video «Anuncio» (arranca, SIGUE), canción B. Ids de elemento 1..5. */
function scenario(items) {
  const b = createListBackend();
  const A = b.addSong(songOf("Canción A", 2));
  const B = b.addSong(songOf("Canción B", 2));
  b.addMedia(10, "video", "Testimonio sintético");
  b.addMedia(11, "audio", "Pista sintética");
  b.addMedia(12, "video", "Anuncio sintético");
  const list = b.addList({ name: "Domingo", date: "2026-11-29", items: items?.(A, B) ?? [{ song: A.id }, { media: 10 }, { media: 11 }, { media: 12, onEnd: "NEXT" }, { song: B.id }] });
  return { b, A, B, list };
}

async function make(items) {
  const s = scenario(items);
  const controller = createListController({ api: s.b.client, getOutput: () => s.b.output(), createFit: fakeFit, sendIntervalMs: 30, prefetchDelayMs: 10, inflightMs: 400, today: () => "2026-11-29", storage: null, sliceBudgetMs: 12 });
  await controller.init();
  const get = controller.store.getState;
  const plays = () => s.b.sent("media.play");
  const shows = () => s.b.shows();
  return { ...s, controller, get, plays, shows };
}

const go = (m, index) => { m.controller.setCursor(index); m.controller.activate(); };

test("activar un video manda UN media.play con las opciones del elemento y el origen (solo ids); nada de escribir en la BD", async () => {
  const m = await make();
  go(m, 1);
  await until(() => m.plays().length === 1);
  const p = m.plays()[0].payload;
  assert.deepEqual([p.mediaId, p.startPlaying, p.loop, p.onEnd, p.backdrop], [10, true, false, "back", "black"]);
  assert.deepEqual(p.origin, { playlistId: m.list.id, itemId: 2, itemType: "media", position: 0 });
  assert.deepEqual(Object.keys(p.origin).sort(), ["itemId", "itemType", "playlistId", "position"], "solo ids y números, nunca el nombre ni la ruta");
  assert.ok(m.b.commands.every((c) => c.type.startsWith("media.") || c.type.startsWith("output.")), "ningún comando de escritura de listas");
  m.controller.dispose();
});

test("un audio se carga LISTO en pausa (no suena solo) salvo que el elemento pida arrancar", async () => {
  const m = await make();
  go(m, 2);
  await until(() => m.plays().length === 1);
  assert.equal(m.plays()[0].payload.startPlaying, false);
  await until(() => m.get().track !== null);
  assert.equal(m.b.state.track.phase, "paused");
  m.controller.dispose();
  const m2 = await make((A) => [{ song: A.id }, { media: 11, startMode: "PLAY" }]);
  go(m2, 1);
  await until(() => m2.plays().length === 1);
  assert.equal(m2.plays()[0].payload.startPlaying, true);
  m2.controller.dispose();
});

test("el elemento activo se DERIVA del estado confirmado: el video por su origen, la pista por el suyo, y tras recargar el panel se recupera sola", async () => {
  const m = await make();
  go(m, 1);
  await until(() => m.b.output()?.state.foreground);
  assert.equal(activeFromOutput(m.b.output(), m.get().list, m.get().track)?.itemId, 2);
  assert.equal(activeFromOutput(m.b.output(), m.get().list, m.get().track)?.media?.target, "foreground");
  assert.equal(listLiveStatus(m.b.output(), activeFromOutput(m.b.output(), m.get().list, m.get().track)).kind, "live");

  go(m, 2);   // activar un audio quita el video de la lista que seguía en pantalla: ahora la pista es la activa
  await until(() => m.get().track !== null && m.b.state.foreground === null);
  assert.equal(activeFromOutput(m.b.output(), m.get().list, m.get().track)?.media?.target, "track");
  m.controller.dispose();

  // Panel recargado: un controlador nuevo recupera el activo del backend (aquí la pista).
  const again = createListController({ api: m.b.client, getOutput: () => m.b.output(), createFit: fakeFit, today: () => "2026-11-29", storage: null });
  await again.init();
  assert.equal(activeFromOutput(m.b.output(), again.store.getState().list, again.store.getState().track)?.itemId, 3, "tras recargar el panel, la pista sigue siendo el elemento activo");
  again.dispose();
});

test("la pista activa no depende de la pantalla: Negro no cambia su insignia, y una pausa la marca en pausa", async () => {
  const m = await make();
  go(m, 2);
  await until(() => m.get().track !== null);
  const status = () => listLiveStatus(m.b.output() ?? { window: { isOpen: true, isPaused: false }, state: { master: "live" } }, activeFromOutput(m.b.output(), m.get().list, m.get().track));
  assert.deepEqual(status(), { kind: "hidden", why: "En pausa" }, "cargada en pausa");
  m.b.setMaster("black");
  assert.deepEqual(status(), { kind: "hidden", why: "En pausa" });
  m.b.state.track = { ...m.b.state.track, phase: "playing" };
  m.b.event("audio.stateChanged", { seq: 99, route: { usesWindowsDefault: true, churchDeviceId: null, churchDeviceName: null, churchConnected: true, defaultDeviceId: null, defaultDeviceName: null, mismatch: false }, devices: [], track: m.b.state.track, settings: {}, defaultChange: null });
  await until(() => m.get().track?.phase === "playing");
  assert.equal(status().kind, "live", "una pista que suena es EN VIVO aunque la salida esté en Negro");
  m.controller.dispose();
});

test("«seguir con el siguiente»: al terminar el video el PANEL activa el siguiente elemento proyectable (aquí la canción B) y quita el video que quedó", async () => {
  const m = await make();
  go(m, 3);
  await until(() => m.b.state.foreground);
  assert.equal(m.plays()[0].payload.onEnd, "next");
  m.b.endMedia("foreground");
  await until(() => m.shows().length === 1);
  assert.equal(m.shows()[0].payload.origin.itemId, 5, "proyectó la canción B");
  assert.ok(m.b.sent("media.stop").some((c) => c.payload.target === "foreground"), "y quitó el video terminado para que no tape el texto");
  assert.equal(m.b.state.foreground, null);
  m.controller.dispose();
});

test("BUCLE manda sobre «seguir»: con Repetir el video no termina ni encadena; al quitar el bucle desde el reproductor «seguir» vuelve a valer, y la lista guardada NO cambia", async () => {
  const m = await make((A, B) => [{ song: A.id }, { media: 12, onEnd: "NEXT", loop: true }, { song: B.id }]);
  go(m, 1);
  await until(() => m.b.state.foreground);
  const p = m.plays()[0].payload;
  assert.deepEqual([p.loop, p.onEnd], [true, "next"], "se reproduce con el bucle del elemento y conserva «seguir»");

  m.b.endMedia("foreground");   // en bucle nunca termina
  await new Promise((r) => setTimeout(r, 100));
  assert.equal(m.shows().length, 0, "con bucle no se encadenó");

  m.controller.dispose();
  // El operador quita el bucle en el reproductor (media.setLoop): solo cambia lo que suena ahora.
  const m2 = await make((A, B) => [{ song: A.id }, { media: 12, onEnd: "NEXT", loop: true }, { song: B.id }]);
  go(m2, 1);
  await until(() => m2.b.state.foreground);
  m2.b.client.send("media.setLoop", { target: "foreground", loop: false });
  await until(() => m2.b.state.foreground?.loop === false);
  m2.b.endMedia("foreground");
  await until(() => m2.shows().length === 1);
  assert.equal(m2.shows()[0].payload.origin.itemId, 3, "sin bucle, «seguir» pasó a la canción B");
  assert.equal(m2.b.sent("playlist.updateItem").length, 0, "cambiar el bucle en el reproductor no escribe en la lista");
  assert.equal(m2.b.writes.length, 0);
  const item = m2.b.lists.get(m2.list.id).items.find((i) => i.mediaId === 12);
  assert.equal(item.loop, true, "el valor guardado del elemento sigue siendo «repetir»");
  m2.controller.dispose();
});

test("«seguir» con una CANCION en pantalla debajo (el caso real: el texto anterior sigue bajo el video): el panel igual encadena, porque el video sigue siendo lo que se ve", async () => {
  const m = await make();
  go(m, 0);   // canción A en pantalla
  await until(() => m.shows().length === 1);
  go(m, 3);   // video «seguir»: su origen está en el primer plano, el texto de A sigue debajo
  await until(() => m.b.state.foreground);
  assert.equal(activeFromOutput(m.b.output(), m.get().list, m.get().track)?.itemId, 4, "el video activo manda mientras no termina");
  m.b.endMedia("foreground");
  await until(() => m.shows().length === 2);
  assert.equal(m.shows()[1].payload.origin.itemId, 5, "pasó a la canción B");
  m.controller.dispose();
});

test("«seguir» de una PISTA solo encadena si sigue siendo lo activo: si el operador ya proyectó otra cosa, no salta", async () => {
  const m = await make((A, B) => [{ media: 11, startMode: "PLAY", onEnd: "NEXT" }, { song: A.id }, { song: B.id }]);
  go(m, 0);
  await until(() => m.get().track !== null);
  go(m, 1);   // el operador proyecta la canción A mientras suena la pista
  await until(() => m.shows().length === 1);
  m.b.endMedia("track");
  await new Promise((r) => setTimeout(r, 120));
  assert.equal(m.shows().length, 1, "no se encadenó: ya había pasado a otra cosa");
  m.controller.dispose();
});

test("«seguir» con otro medio: el siguiente video se reproduce con su propio origen", async () => {
  const m = await make((A) => [{ media: 10, onEnd: "NEXT" }, { media: 12 }, { song: A.id }]);
  go(m, 0);
  await until(() => m.b.state.foreground);
  m.b.endMedia("foreground");
  await until(() => m.plays().length === 2);
  assert.equal(m.plays()[1].payload.mediaId, 12);
  assert.equal(m.plays()[1].payload.origin.itemId, 2);
  m.controller.dispose();
});

test("«seguir» salta lo que no se puede reproducir (medio borrado, archivo que falta) y avisa", async () => {
  const m = await make((A) => [{ media: 10, onEnd: "NEXT" }, { media: 12, problem: "fileMissing" }, { song: A.id }]);
  go(m, 0);
  await until(() => m.b.state.foreground);
  m.b.endMedia("foreground");
  await until(() => m.shows().length === 1);
  assert.equal(m.shows()[0].payload.origin.itemType, "song");
  assert.match(m.get().notice ?? "", /ya no está en la biblioteca/);
  m.controller.dispose();
});

test("CON EL PANEL CONGELADO no se encadena nada: sin el aviso procesado el video se queda en su último fotograma (el backend falso no recibe ninguna orden más)", async () => {
  const m = await make();
  go(m, 3);
  await until(() => m.b.state.foreground);
  m.controller.dispose();               // panel «muerto»: no procesa nada más
  const before = m.b.commands.length;
  m.b.endMedia("foreground");
  await tick(80);
  assert.equal(m.b.commands.length, before, "no salió ninguna orden");
  assert.equal(m.b.state.foreground.phase, "ended", "el video se queda en su último fotograma");
});

test("si el operador ya pasó a otro elemento, el aviso de fin NO encadena (no se salta nada por duplicado)", async () => {
  const m = await make();
  go(m, 3);
  await until(() => m.b.state.foreground);
  go(m, 0);   // el operador proyecta la canción A mientras tanto
  await until(() => m.shows().length === 1);
  const shows = m.shows().length;
  m.b.event("media.ended", { target: "foreground", mediaId: 12, origin: { playlistId: m.list.id, itemId: 4, itemType: "media", position: 0 } });
  await tick(80);
  assert.equal(m.shows().length, shows);
  m.controller.dispose();
});

test("CARRERA: el operador elige otra canción con Enter justo cuando el video «seguir» termina: gana lo que ELIGIÓ y el aviso de fin no proyecta nada más", async () => {
  const m = await make();
  go(m, 3);   // video «seguir» (elemento 4); el siguiente proyectable sería la canción B (elemento 5)
  await until(() => m.b.state.foreground);
  go(m, 0);   // Enter sobre la canción A (elemento 1)…
  m.b.event("media.ended", { target: "foreground", mediaId: 12, origin: { playlistId: m.list.id, itemId: 4, itemType: "media", position: 0 } });   // …y el fin del video llega ANTES de que el backend confirme nada: el estado aún muestra el video
  await until(() => m.shows().length >= 1);
  await tick(150);
  assert.deepEqual(m.shows().map((s) => s.payload.origin.itemId), [1], "solo se proyectó lo que eligió el operador (la canción A), nunca la B");
  assert.equal(m.plays().length, 1, "tampoco se activó ningún otro medio");
  m.controller.dispose();
});

test("CARRERA: Esc justo antes del fin del video «seguir» tampoco vuelve a proyectar el siguiente", async () => {
  const m = await make();
  go(m, 3);
  await until(() => m.b.state.foreground);
  m.controller.clear();
  m.b.event("media.ended", { target: "foreground", mediaId: 12, origin: { playlistId: m.list.id, itemId: 4, itemType: "media", position: 0 } });
  await tick(150);
  assert.equal(m.shows().length, 0, "no se proyectó nada: el operador quitó el texto");
  m.controller.dispose();
});

test("SIN carrera (el operador no tocó nada o volvió a elegir ese mismo video): «seguir» sigue funcionando", async () => {
  const m = await make();
  go(m, 3);
  await until(() => m.b.state.foreground);
  go(m, 3);   // vuelve a activar el MISMO video: sigue siendo lo último que eligió
  await until(() => m.plays().length === 2);
  m.b.endMedia("foreground");
  await until(() => m.shows().length === 1);
  assert.equal(m.shows()[0].payload.origin.itemId, 5);
  m.controller.dispose();
});
test("al terminar el último elemento proyectable de la lista no hace nada más y lo dice", async () => {
  const m = await make((A) => [{ song: A.id }, { media: 12, onEnd: "NEXT" }]);
  go(m, 1);
  await until(() => m.b.state.foreground);
  m.b.endMedia("foreground");
  await until(() => m.get().notice !== null);
  assert.match(m.get().notice, /último elemento/);
  assert.equal(m.shows().length, 0);
  m.controller.dispose();
});

test("un medio faltante o con problema NO se activa, avisa con su motivo y no rompe la lista; «siguiente» lo salta", async () => {
  const m = await make((A, B) => [{ song: A.id }, { media: 10, problem: "fileMissing" }, { media: 999 }, { media: 12, problem: "unsupported" }, { song: B.id }]);
  const items = m.get().list.items;
  assert.equal(items.filter((i) => i.isMissing).length, 3, "los tres se marcan como faltantes");
  go(m, 1);
  await tick(40);
  assert.equal(m.plays().length, 0);
  assert.match(m.get().notice ?? "", /ya no está en la biblioteca/);
  go(m, 2);
  assert.match(m.get().notice ?? "", /se borró de la biblioteca/);
  go(m, 3);
  assert.match(m.get().notice ?? "", /no puede reproducir/);
  const r = stepItem(items, 0, 1);
  assert.equal(r.index, 4, "salta los tres hasta la canción B");
  assert.equal(r.skipped.length, 3);
  m.controller.dispose();
});

test("el fallo del media.play (p. ej. el medio ya no está) se avisa en la pestaña y no deja la lista pegada", async () => {
  const m = await make();
  m.b.state.library.delete(10);   // el backend ya no tiene el medio aunque la lista leída aún lo traía
  go(m, 1);
  await until(() => m.get().notice !== null);
  assert.match(m.get().notice, /No se pudo reproducir/);
  assert.equal(m.get().requested?.inflight, false);
  m.controller.dispose();
});

test("activar una canción o un pasaje quita el video de ESTA lista que quedó en pantalla; un video suelto de la biblioteca no se toca", async () => {
  const m = await make();
  go(m, 3);
  await until(() => m.b.state.foreground);
  m.b.endMedia("foreground");
  go(m, 4);
  await until(() => m.shows().length === 1);
  assert.ok(m.b.sent("media.stop").some((c) => c.payload.target === "foreground"));

  const stops = m.b.sent("media.stop").length;
  m.b.state.foreground = { ...m.b.state.foreground ?? { id: "x", mediaId: 77, url: "file:///x.mp4", fileName: "x", phase: "playing", clipVolumePct: 100, volumePct: 50, muted: false, loop: false, seekMs: 0, seekSeq: 0, fadeInMs: 0, fadeOutMs: 0, backdrop: "black", onEnd: "back", pauseBackground: false }, origin: null };
  m.b.confirm();
  go(m, 0);
  await until(() => m.shows().length === 2);
  assert.equal(m.b.sent("media.stop").length, stops, "un video sin origen (suelto) no se quita");
  m.controller.dispose();
});

test("Esc (quitar) también quita el video de la lista que sigue en pantalla", async () => {
  const m = await make();
  go(m, 3);
  await until(() => m.b.state.foreground);
  m.controller.clear();
  await until(() => m.b.state.foreground === null);
  m.controller.dispose();
});

test("«siguiente diapositiva» sobre un medio aplica el ajuste de fin de elemento (por defecto se queda, sin tocar el video) y «anterior» no hace nada", async () => {
  const m = await make();
  go(m, 1);
  await until(() => m.b.state.foreground);
  const before = m.b.commands.length;
  m.controller.nextSlide();
  assert.equal(m.get().atEnd, true);
  m.controller.prevSlide();
  assert.equal(m.b.commands.length, before, "no se mandó ninguna orden: el video no se paró ni se saltó");
  m.controller.dispose();
});

test("la precarga no pide contenido de un medio (no tiene diapositivas) y la lista se abre sin comandos", async () => {
  const m = await make();
  m.controller.setCursor(1);
  await tick(80);
  assert.equal(m.b.commands.length, 0);
  assert.ok(m.b.queries.every((q) => q.type !== "song.get" || q.payload.id !== 10));
  m.controller.dispose();
});
