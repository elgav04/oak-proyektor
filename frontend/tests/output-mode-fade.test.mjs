import assert from "node:assert/strict";
import test, { after } from "node:test";
import { setupDom, sleep, trackVideos } from "./dom.mjs";
import { closeServer, loadTs } from "./helper.mjs";

// Fundido entre modos maestros (v20): estilos puros, la salida real (cortinas y capas) y el reproductor del video en primer plano.
const win = setupDom();
trackVideos(win);
const { act, createElement } = await import("react");
const { createRoot } = await import("react-dom/client");
const { layerStyle, curtainStyle, foregroundFade } = await loadTs("/src/output/modeFade.ts");
const { EASE_IN, EASE_OUT } = await loadTs("/src/output/easing.ts");
const { createForegroundPlayer } = await loadTs("/src/output/foreground/player.ts");
const { OutputScreen } = await loadTs("/src/output/OutputScreen.tsx");
const players = [];
const roots = [];
after(async () => {
  await act(async () => { for (const r of roots) r.unmount(); });
  for (const p of players) p.dispose();
});
after(closeServer);

const T = (prev, next, ms) => ({ prev, next, ms });

// ───────────── estilos puros ─────────────

test("sin fundido (0 ms) todo es el corte de siempre: sin transiciones, cada capa y cortina en su estado final", () => {
  for (const [prev, next] of [["live", "black"], ["black", "live"], ["live", "clearText"], ["clearText", "live"], ["logo", "black"], ["live", "logo"]]) {
    for (const s of [layerStyle(T(prev, next, 0)), curtainStyle("black", T(prev, next, 0)), curtainStyle("logo", T(prev, next, 0))]) assert.equal(s.transition, "none", `${prev}→${next}`);
  }
  assert.deepEqual(foregroundFade(T("live", "black", 0)), { ms: 0, image: false });
  assert.equal(curtainStyle("black", T("live", "black", 0)).visibility, "visible");
  assert.equal(curtainStyle("black", T("black", "live", 0)).visibility, "hidden");
});

test("Live → Negro: la cortina SUBE su opacidad con ease-out; el contenido NO funde (lo cubre la cortina) y se oculta al terminar", () => {
  const black = curtainStyle("black", T("live", "black", 300));
  assert.deepEqual([black.visibility, black.opacity, black.zIndex], ["visible", 1, 5]);
  assert.equal(black.transition, `opacity 300ms ${EASE_OUT}`);
  const content = layerStyle(T("live", "black", 300));
  assert.equal(content.opacity, 1);                                   // sigue opaco bajo la cortina: nada de «dip» a oscuro
  assert.equal(content.visibility, "hidden");
  assert.match(String(content.transition), /visibility 0s linear 300ms/);   // y se oculta cuando la cortina ya cubre
  assert.deepEqual(foregroundFade(T("live", "black", 300)), { ms: 300, image: false });
});

test("Negro → Live: la cortina BAJA con ease-in y el contenido ya está visible debajo, sin fundido propio", () => {
  const black = curtainStyle("black", T("black", "live", 300));
  assert.deepEqual([black.visibility, black.opacity], ["hidden", 0]);
  assert.equal(black.transition, `opacity 300ms ${EASE_IN}, visibility 0s linear 300ms`);
  assert.equal(black.zIndex, 5);                                      // mientras baja sigue por encima de todo
  const content = layerStyle(T("black", "live", 300));
  assert.deepEqual([content.visibility, content.opacity, content.transition], ["visible", 1, "none"]);
  assert.deepEqual(foregroundFade(T("black", "live", 300)), { ms: 300, image: false });
});

test("Live ↔ Texto limpio: el CONTENIDO funde (ease-in al salir, ease-out al entrar) y la imagen del video también", () => {
  const out = layerStyle(T("live", "clearText", 200));
  assert.deepEqual([out.visibility, out.opacity], ["hidden", 0]);
  assert.equal(out.transition, `opacity 200ms ${EASE_IN}, visibility 0s linear 200ms`);
  const back = layerStyle(T("clearText", "live", 200));
  assert.deepEqual([back.visibility, back.opacity], ["visible", 1]);
  assert.equal(back.transition, `opacity 200ms ${EASE_OUT}`);
  assert.deepEqual(foregroundFade(T("live", "clearText", 200)), { ms: 200, image: true });
  assert.deepEqual(foregroundFade(T("clearText", "live", 200)), { ms: 200, image: true });
});

test("Logo ↔ Negro: la que entra sube POR ENCIMA y la que sale se queda opaca hasta que termina (nunca se ve el fondo entre las dos)", () => {
  const logoIn = curtainStyle("logo", T("black", "logo", 200));
  const blackOut = curtainStyle("black", T("black", "logo", 200));
  assert.deepEqual([logoIn.visibility, logoIn.opacity, logoIn.zIndex], ["visible", 1, 5]);
  assert.equal(logoIn.transition, `opacity 200ms ${EASE_OUT}`);
  assert.equal(blackOut.zIndex, 4);                                   // por debajo de la que entra
  assert.equal(blackOut.transition, "opacity 0s linear 200ms, visibility 0s linear 200ms");   // se quita de golpe AL TERMINAR
  assert.deepEqual(foregroundFade(T("black", "logo", 200)), { ms: 0, image: false });         // entre cortinas el video ya estaba oculto
});

test("una cortina que no participa no se ve ni se anima", () => {
  const s = curtainStyle("logo", T("live", "black", 300));
  assert.deepEqual([s.visibility, s.opacity, s.transition], ["hidden", 0, "none"]);
});

// ───────────── la salida real ─────────────

const THEME = { fontFamily: "Arial", fontSize: 72, color: "#FFFFFF", outlineWidth: 0, outlineColor: "#000000", shadowBlur: 0, shadowOffset: 0, shadowColor: "#000000", align: "center", verticalAlign: "middle", lineHeight: 1.2, marginTop: 50, marginRight: 50, marginBottom: 50, marginLeft: 50, autoFit: true, minFontSize: 24 };
const BG = { kind: "color", color: "#102030", mediaUrl: null, fileName: null, muted: true, transitionMs: 0, warning: null, retry: 0 };
const state = (master, masterFadeMs, alert = null) => ({ schemaVersion: 5, revision: 0, master, background: BG, content: { slide: { id: "s1", blocks: [{ text: "hola" }], theme: THEME }, transitionMs: 0 }, overlays: { alert }, foreground: null, masterFadeMs });

function mount() {
  const container = win.document.createElement("div");
  win.document.body.appendChild(container);
  const root = createRoot(container, { onCaughtError: () => undefined });
  roots.push(root);
  let seq = 0;
  const render = async (st) => { await act(async () => { root.render(createElement(OutputScreen, { state: st, seq: ++seq })); }); };
  const layer = (name) => container.querySelector(`[data-layer="${name}"]`);
  return { render, layer };
}

test("en la salida real, un cambio con fundido anima las cortinas y las capas; un snapshot con otro texto NO reinicia nada", async () => {
  const m = mount();
  await m.render(state("live", 0));
  assert.equal(m.layer("black").style.visibility, "hidden");
  await m.render(state("black", 300));
  assert.equal(m.layer("black").style.visibility, "visible");
  assert.equal(m.layer("black").style.transition, `opacity 300ms ${EASE_OUT}`);
  assert.equal(m.layer("content").style.opacity, "1");
  assert.match(m.layer("content").style.transition, /visibility 0s linear 300ms/);
  const before = m.layer("black").style.cssText;
  await m.render({ ...state("black", 300), content: { slide: { id: "s2", blocks: [{ text: "otro" }], theme: THEME }, transitionMs: 0 } });
  assert.equal(m.layer("black").style.cssText, before, "un snapshot con otro texto repite el mismo par de modos: la animación en curso no se reinicia");
});

test("la última orden gana: Live → Negro → Live a mitad del fundido solo cambia el destino de la cortina (sin saltos), y Negro → Logo a mitad deja una sola cortina visible", async () => {
  const m = mount();
  await m.render(state("live", 0));
  await m.render(state("black", 300));
  await m.render(state("live", 300));                                  // vuelve a Live a mitad del fundido
  assert.equal(m.layer("black").style.opacity, "0");
  assert.equal(m.layer("black").style.transition, `opacity 300ms ${EASE_IN}, visibility 0s linear 300ms`);   // el navegador parte de la opacidad actual: sin salto
  assert.equal(m.layer("content").style.visibility, "visible");
  assert.equal(m.layer("content").style.opacity, "1");
  await m.render(state("black", 300));
  await m.render(state("logo", 200));
  assert.equal(m.layer("logo").style.visibility, "visible");
  assert.equal(m.layer("logo").style.zIndex, "5");
  assert.equal(m.layer("black").style.zIndex, "4");
});

test("con 0 ms (atajo global, emergencia: el backend manda masterFadeMs 0) el cambio es un corte aunque el ajuste sea de 1000 ms", async () => {
  const m = mount();
  await m.render(state("live", 0));
  await m.render(state("black", 0));
  assert.equal(m.layer("black").style.transition, "none");
  assert.equal(m.layer("black").style.visibility, "visible");
  assert.equal(m.layer("content").style.visibility, "hidden");
  assert.equal(m.layer("content").style.transition, "none");
});

test("Texto limpio con fundido: el contenido y la alerta funden; con Freeze y 0 ms no hay nada que animar", async () => {
  const m = mount();
  await m.render(state("live", 0));
  await m.render(state("clearText", 200));
  assert.equal(m.layer("content").style.transition, `opacity 200ms ${EASE_IN}, visibility 0s linear 200ms`);
  assert.equal(m.layer("overlays").style.transition, `opacity 200ms ${EASE_IN}, visibility 0s linear 200ms`);
  await m.render(state("live", 200));
  assert.equal(m.layer("content").style.transition, `opacity 200ms ${EASE_OUT}`);
});

test("sin estado todavía (primer arranque) la cortina negra cubre y no anima", async () => {
  const container = win.document.createElement("div");
  win.document.body.appendChild(container);
  const root = createRoot(container, { onCaughtError: () => undefined });
  roots.push(root);
  await act(async () => { root.render(createElement(OutputScreen, { state: null, seq: 0 })); });
  const black = container.querySelector('[data-layer="black"]');
  assert.equal(black.style.visibility, "visible");
  assert.equal(black.style.transition, "none");
});

// ───────────── solo los botones del panel piden fundido ─────────────

test("el ÚNICO sitio del frontend que manda output.setMaster es el botón del panel y pide fundido; la página de salida nunca manda un cambio de modo (la emergencia es output.recover)", async () => {
  const { readdirSync, readFileSync, statSync } = await import("node:fs");
  const { join } = await import("node:path");
  const root = join(process.cwd(), "src");
  const files = [];
  const walk = (dir) => { for (const name of readdirSync(dir)) { const p = join(dir, name); if (statSync(p).isDirectory()) walk(p); else if (/\.(ts|tsx)$/.test(name)) files.push(p); } };
  walk(root);
  const hits = files.flatMap((f) => readFileSync(f, "utf8").split(/\r?\n/).map((line, i) => ({ f, line, i })).filter((x) => /["']output\.setMaster["']/.test(x.line) && !/type: "output\.setMaster"|"output\.setMaster": /.test(x.line)));
  assert.equal(hits.length, 1, "hay más de un sitio que manda output.setMaster: revisa que NINGUNO sea un atajo o la emergencia: " + hits.map((h) => h.f).join(", "));
  assert.match(hits[0].f.replaceAll("\\", "/"), /src\/control\/App\.tsx$/);
  assert.match(hits[0].line, /fade: true/);
});

// ───────────── el video en primer plano: audio e imagen a la vez, pausa al final ─────────────

const URL_A = "file:///C:/datos/media/files/ab/aaa.mp4";
const spec = (over = {}) => ({ id: "f1", url: URL_A, phase: "playing", volumePct: 80, muted: false, loop: false, seekMs: 0, seekSeq: 0, fadeInMs: 0, fadeOutMs: 0, backdrop: "black", ...over });
const fire = (el, type) => el.dispatchEvent(new win.Event(type));

function playing() {
  const container = win.document.createElement("div");
  win.document.body.appendChild(container);
  const player = createForegroundPlayer(container, { progressMs: 20, quietMs: 20, stallMs: 5000, loadTimeoutMs: 5000 });
  players.push(player);
  player.apply(spec(), true);
  const video = container.querySelector("video");
  const box = container.querySelector("[data-foreground]");
  fire(video, "loadeddata");
  return { player, video, box };
}

test("ocultar con Texto limpio y 400 ms: el audio BAJA durante todo el fundido a la vez que la imagen, y la pausa llega AL TERMINAR (no antes)", async () => {
  const { player, video, box } = playing();
  await sleep(150);                                                   // termina la rampa de entrada
  assert.equal(video.paused, false);
  const full = video.volume;
  assert.ok(full > 0.5, `volumen inicial ${String(full)}`);

  player.apply(spec(), false, { ms: 400, image: true });
  assert.equal(box.style.opacity, "0");
  assert.equal(box.style.transition, `opacity 400ms ${EASE_IN}`);       // la imagen funde durante los 400 ms

  await sleep(200);                                                   // MITAD del fundido
  assert.equal(video.paused, false, "el audio NO se corta antes de que termine el fundido de la imagen");
  assert.ok(video.volume > 0 && video.volume < full, `a mitad del fundido el volumen va bajando (${String(video.volume)} de ${String(full)})`);

  await sleep(350);                                                   // pasado el fundido
  assert.equal(video.paused, true, "la pausa se aplica al terminar el fundido");
  assert.equal(video.volume, 0);
});

test("ocultar con Negro y 400 ms: la imagen se queda opaca bajo la cortina hasta el final (opacidad con retardo) y el audio baja igual", async () => {
  const { player, video, box } = playing();
  await sleep(150);
  player.apply(spec(), false, { ms: 400, image: false });
  assert.equal(box.style.transition, "opacity 0s linear 400ms");       // se oculta cuando la cortina ya cubre
  await sleep(200);
  assert.equal(video.paused, false);
  assert.ok(video.volume > 0, "a mitad del fundido todavía suena");
  await sleep(350);
  assert.equal(video.paused, true);
});

test("volver a mostrarlo a mitad del fundido CANCELA la pausa: el video sigue sonando y el audio vuelve a subir", async () => {
  const { player, video, box } = playing();
  await sleep(150);
  player.apply(spec(), false, { ms: 400, image: true });
  await sleep(150);
  const low = video.volume;
  player.apply(spec(), true, { ms: 400, image: true });               // Live otra vez
  assert.equal(box.style.opacity, "1");
  await sleep(700);                                                   // más que lo que faltaba del fundido original
  assert.equal(video.paused, false, "la pausa pendiente se canceló");
  assert.ok(video.volume > low, `el audio sube de nuevo (${String(low)} → ${String(video.volume)})`);
});

test("un corte (0 ms) a mitad de un fundido ACORTA la bajada: el atajo global de Negro silencia en ≈ quietMs, no al final del fundido largo", async () => {
  const { player, video } = playing();
  await sleep(150);
  player.apply(spec(), false, { ms: 1000, image: true });
  await sleep(100);
  player.apply(spec({ phase: "paused" }), false, { ms: 0, image: false });   // el backend pausó de golpe (atajo global)
  await sleep(200);
  assert.equal(video.paused, true);
  assert.equal(video.volume, 0);
});

test("sin fundido el comportamiento de siempre: oculto y callado en ≈ quietMs, sin transición", async () => {
  const { player, video, box } = playing();
  await sleep(150);
  player.apply(spec(), false);
  assert.equal(box.style.transition, "none");
  await sleep(200);
  assert.equal(video.paused, true);
});
