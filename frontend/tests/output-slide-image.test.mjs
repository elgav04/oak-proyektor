// Diapositivas de presentación en la SALIDA (v20): la imagen se decodifica ANTES del fundido; si falla se queda lo anterior y se avisa; ráfagas, presupuesto de memoria y convivencia con los controles maestros y la alerta.
// Las imágenes son DE MENTIRA (happy-dom no decodifica): cada una se resuelve o falla cuando el test lo decide. Nada de imágenes de terceros.
import assert from "node:assert/strict";
import test, { after } from "node:test";
import { setupDom, sleep } from "./dom.mjs";
import { closeServer, loadTs } from "./helper.mjs";

const win = setupDom();
const { act, createElement } = await import("react");
const { createRoot } = await import("react-dom/client");
const { OutputScreen } = await loadTs("/src/output/OutputScreen.tsx");
const { SlideImages, ContentLoadError } = await loadTs("/src/output/slideImages.ts");
const { nextView } = await loadTs("/src/output/freeze.ts");
const roots = [];
after(async () => { await act(async () => { for (const r of roots) r.unmount(); }); });
after(closeServer);

const THEME = { fontFamily: "Arial", fontSize: 72, color: "#FFFFFF", outlineWidth: 0, outlineColor: "#000000", shadowBlur: 0, shadowOffset: 0, shadowColor: "#000000", align: "center", verticalAlign: "middle", lineHeight: 1.2, marginTop: 50, marginRight: 50, marginBottom: 50, marginLeft: 50, autoFit: false, minFontSize: 24 };
const NO_BG = { kind: "none", color: "#000000", mediaUrl: null, fileName: null, muted: true, transitionMs: 0, warning: null, retry: 0 };
const ATHEME = { fontFamily: "Arial, sans-serif", fontSize: 52, color: "#FFFFFF", outlineWidth: 0, outlineColor: "#000000", bandColor: "#000000D9", align: "center", position: "bottom", paddingY: 22, maxLines: 2, autoFit: false, minFontSize: 31, tickerSpeed: 180 };
const alertOf = (text) => ({ id: "a1", text, mode: "band", theme: ATHEME, sticky: true, expiresAt: "2099-01-01T00:00:00.000Z" });
const textSlide = (id, text = id) => ({ id, blocks: [{ text }], theme: THEME, origin: null, image: null });
const imageSlide = (id, n, preload = []) => ({ id, blocks: [], theme: THEME, origin: { playlistId: 1, itemId: 2, itemType: "presentation", position: n }, image: { url: `file:///c/media/${n}.png`, preload } });
const state = (master, slide, alert = null, ms = 0) => ({ schemaVersion: 5, revision: 0, master, background: NO_BG, content: { slide, transitionMs: ms }, overlays: { alert } });

/** Imágenes DE MENTIRA controlables: `decode()` queda pendiente hasta que el test la resuelve o la rechaza; `src = ""` cuenta como liberada. */
function fakeImages(options = {}) {
  const made = [];
  const byUrl = new Map();
  const create = () => {
    let resolve, reject;
    const decode = new Promise((res, rej) => { resolve = res; reject = rej; });
    decode.catch(() => undefined);
    const img = { src: "", naturalWidth: 1920, naturalHeight: 1080, released: false, decode: () => decode, ok: () => resolve(), fail: () => reject(new Error("rota")) };
    Object.defineProperty(img, "src", { get: () => img._src ?? "", set: (v) => { img._src = v; if (v === "") img.released = true; else { img.released = false; byUrl.set(v, img); } } });
    made.push(img);
    return img;
  };
  const images = new SlideImages({ create, ...options });
  return { images, made, byUrl, live: () => made.filter((i) => !i.released) };
}

function mount(images) {
  const container = win.document.createElement("div");
  win.document.body.appendChild(container);
  const root = createRoot(container, { onCaughtError: () => undefined });
  roots.push(root);
  const failures = [];
  const render = async (st, seq) => { await act(async () => { root.render(createElement(OutputScreen, { state: st, seq, images, onContentFailure: (f) => failures.push(f) })); }); };
  return {
    container, render, failures,
    imgs: () => [...container.querySelectorAll("img.content-image")].map((n) => n.getAttribute("src")),
    texts: () => [...container.querySelectorAll(".content-text")].map((n) => n.textContent),
    contentVisible: () => container.querySelector('[data-layer="content"]').style.visibility,
  };
}
const flush = async (ms = 60) => { await act(async () => { await sleep(ms); }); };

test("la imagen NO se muestra hasta decodificar: mientras tanto sigue el texto anterior, sin hueco; al decodificar entra con objeto contain sobre negro", async () => {
  const f = fakeImages(); const m = mount(f.images);
  await m.render(state("live", textSlide("t1", "Anterior")), 1);
  await m.render(state("live", imageSlide("s1", 1)), 2);
  await flush();
  assert.deepEqual(m.texts(), ["Anterior"], "sigue lo anterior mientras la imagen decodifica");
  assert.deepEqual(m.imgs(), []);
  f.byUrl.get("file:///c/media/1.png").ok();
  await flush(120);
  assert.deepEqual(m.imgs(), ["file:///c/media/1.png"]);
  const img = m.container.querySelector("img.content-image");
  assert.equal(img.style.objectFit, "contain");
  assert.match(img.style.background, /#000|rgb\(0, 0, 0\)/);
});

test("PROTECCIÓN: si la imagen no se puede decodificar, se queda lo que había (ni imagen rota ni negro) y se avisa con el slide que falló", async () => {
  const f = fakeImages(); const m = mount(f.images);
  await m.render(state("live", imageSlide("s1", 1)), 1);
  f.byUrl.get("file:///c/media/1.png").ok(); await flush(120);
  await m.render(state("live", imageSlide("s2", 2)), 2);
  f.byUrl.get("file:///c/media/2.png").fail(); await flush(120);

  assert.deepEqual(m.imgs(), ["file:///c/media/1.png"], "la anterior sigue en pantalla");
  assert.equal(m.contentVisible(), "visible");
  assert.deepEqual(m.failures, [{ slideId: "s2", reason: "decodeFailed" }]);
  // y la siguiente diapositiva buena se muestra normal
  await m.render(state("live", imageSlide("s3", 3)), 3);
  f.byUrl.get("file:///c/media/3.png").ok(); await flush(120);
  assert.deepEqual(m.imgs(), ["file:///c/media/3.png"]);
  assert.equal(m.failures.length, 1);
});

test("PROTECCIÓN: una imagen que no llega a tiempo se informa como loadTimeout y no cambia la pantalla; la imagen fallida no queda retenida", async () => {
  const f = fakeImages({ decodeTimeoutMs: 40 }); const m = mount(f.images);
  await m.render(state("live", textSlide("t1", "Texto")), 1);
  await m.render(state("live", imageSlide("s1", 1)), 2);
  await flush(200);
  assert.deepEqual(m.failures, [{ slideId: "s1", reason: "loadTimeout" }]);
  assert.deepEqual(m.texts(), ["Texto"]);
  assert.equal(f.images.count, 0, "no se retiene lo que no cargó");
});

test("sin la protección el test lo notaría: el slide con imagen que falla NO reemplaza al anterior (el estado del backend ya dice «s2», la pantalla sigue en «s1»)", async () => {
  const f = fakeImages(); const m = mount(f.images);
  await m.render(state("live", imageSlide("s1", 1)), 1); f.byUrl.get("file:///c/media/1.png").ok(); await flush(120);
  await m.render(state("live", imageSlide("s2", 2)), 2); f.byUrl.get("file:///c/media/2.png").fail(); await flush(120);
  assert.equal(m.container.querySelectorAll("img.content-image").length, 1);
  assert.equal(m.container.querySelector("img.content-image").getAttribute("src"), "file:///c/media/1.png");
});

test("ráfaga: una respuesta lenta de una diapositiva vieja NO pisa a la última pedida (queda en pantalla la última)", async () => {
  const f = fakeImages(); const m = mount(f.images);
  await m.render(state("live", imageSlide("a", 1)), 1);
  await m.render(state("live", imageSlide("b", 2)), 2);
  f.byUrl.get("file:///c/media/2.png").ok(); await flush(120);
  assert.deepEqual(m.imgs(), ["file:///c/media/2.png"]);
  f.byUrl.get("file:///c/media/1.png").ok(); await flush(120);       // la vieja termina TARDE
  assert.deepEqual(m.imgs(), ["file:///c/media/2.png"], "la tardía no se muestra");
  assert.equal(m.failures.length, 0);
});

test("Esc mientras una imagen decodifica: la pantalla queda limpia aunque la imagen termine después", async () => {
  const f = fakeImages(); const m = mount(f.images);
  await m.render(state("live", imageSlide("a", 1)), 1);
  await m.render(state("live", null), 2);
  f.byUrl.get("file:///c/media/1.png").ok(); await flush(120);
  assert.deepEqual(m.imgs(), []);
});

test("mantener pulsada la flecha: 300 diapositivas seguidas no acumulan memoria ni imágenes retenidas y queda la última, aunque decodifiquen en desorden", async () => {
  const f = fakeImages({ budgetBytes: 4 * 1920 * 1080 * 4 }); const m = mount(f.images);
  const N = 300;
  let maxLive = 0;
  for (let i = 1; i <= N; i++) {
    await m.render(state("live", imageSlide(`s${i}`, i, [`file:///c/media/${i + 1}.png`, `file:///c/media/${i + 2}.png`])), i);
    // decodifican en desorden: las pares enseguida, las impares después
    if (i % 2 === 0) f.byUrl.get(`file:///c/media/${i}.png`)?.ok();
    maxLive = Math.max(maxLive, f.live().length);
  }
  for (let i = N; i >= 1; i--) f.byUrl.get(`file:///c/media/${i}.png`)?.ok();   // las rezagadas terminan al revés
  await flush(250);
  assert.deepEqual(m.imgs(), [`file:///c/media/${N}.png`], "queda en pantalla la última pedida");
  assert.ok(maxLive <= 12, `imágenes vivas como mucho ${maxLive}: no crece con las 300 diapositivas`);
  assert.ok(f.live().length <= 8, `al final quedan ${f.live().length} imágenes retenidas`);
  assert.ok(f.images.bytes <= 4 * 1920 * 1080 * 4 + 1920 * 1080 * 4, "dentro del presupuesto");
  assert.equal(m.failures.length, 0);
});

for (const master of ["black", "clearText", "logo"]) {
  test(`convivencia: con «${master}» la diapositiva se oculta al instante, se conserva y reaparece al volver a Live; la alerta no cambia la diapositiva`, async () => {
    const f = fakeImages(); const m = mount(f.images);
    await m.render(state("live", imageSlide("s1", 1)), 1); f.byUrl.get("file:///c/media/1.png").ok(); await flush(120);
    await m.render(state(master, imageSlide("s1", 1)), 2);
    assert.equal(m.contentVisible(), "hidden");
    assert.deepEqual(m.imgs(), ["file:///c/media/1.png"], "sigue montada (se conserva)");
    await m.render(state("live", imageSlide("s1", 1), alertOf("AVISO DE PRUEBA")), 3);
    assert.equal(m.contentVisible(), "visible");
    assert.deepEqual(m.imgs(), ["file:///c/media/1.png"]);
    assert.ok(m.container.textContent.includes("AVISO DE PRUEBA"), "la alerta se dibuja encima");
  });
}

test("Freeze: lo pintado se queda, la alerta sigue al snapshot más reciente y al descongelar se aplica la última diapositiva", () => {
  const snap = (seq, master, slide, alert = null) => ({ seq, state: state(master, slide, alert), window: { panelUnresponsive: false, panelAlertOnOutput: false } });
  let v = nextView(null, snap(1, "live", imageSlide("s1", 1)));
  v = nextView(v, snap(2, "freeze", imageSlide("s1", 1)));
  v = nextView(v, snap(3, "freeze", imageSlide("s2", 2), alertOf("AVISO")));
  v = nextView(v, snap(4, "freeze", imageSlide("s3", 3)));
  assert.equal(v.shown.content.slide.id, "s1", "congelada: sigue la diapositiva que estaba");
  assert.equal(v.latest.content.slide.id, "s3");
  v = nextView(v, snap(5, "live", imageSlide("s3", 3)));
  assert.equal(v.shown.content.slide.id, "s3", "al descongelar, la última");
});

test("SlideImages: respeta el presupuesto (la primera siempre), libera DE VERDAD con src vacío y no retiene lo que falla", async () => {
  const f = fakeImages({ budgetBytes: 2 * 1920 * 1080 * 4 });
  const urls = [1, 2, 3, 4].map((n) => `file:///c/media/${n}.png`);
  const loads = urls.map((u) => f.images.load(u));
  for (const u of urls) f.byUrl.get(u).ok();
  await Promise.all(loads);
  f.images.retain(urls);                                         // caben 2 (por prioridad: las dos primeras)
  assert.equal(f.images.count, 2);
  assert.ok(f.byUrl.get(urls[2]).released && f.byUrl.get(urls[3]).released, "las que no caben quedan liberadas (src vacío)");
  assert.ok(!f.byUrl.get(urls[0]).released);

  const bad = f.images.load("file:///c/media/9.png");
  f.byUrl.get("file:///c/media/9.png").fail();
  await assert.rejects(bad, (e) => e instanceof ContentLoadError && e.reason === "decodeFailed");
  assert.equal(f.images.count, 2);
  f.images.dispose();
  assert.equal(f.images.count, 0);
  assert.equal(f.live().length, 0);
});

test("una imagen que termina de decodificar cuando ya no interesa se libera sola (no se queda reteniendo memoria)", async () => {
  const f = fakeImages();
  const slow = f.images.load("file:///c/media/1.png");
  f.images.retain(["file:///c/media/2.png"]);                    // otra ganó: la 1 ya no se quiere
  f.byUrl.get("file:///c/media/1.png").ok();
  await slow;
  assert.equal(f.images.count, 0);
  assert.ok(f.byUrl.get("file:///c/media/1.png").released);
});

test("el fallo de una diapositiva que ya fue reemplazada por otra no se informa (no asusta al panel con una que ya no está pedida)", async () => {
  const f = fakeImages(); const m = mount(f.images);
  await m.render(state("live", imageSlide("a", 1)), 1);
  await m.render(state("live", imageSlide("b", 2)), 2);
  f.byUrl.get("file:///c/media/2.png").ok(); await flush(120);
  f.byUrl.get("file:///c/media/1.png").fail(); await flush(120);
  assert.deepEqual(m.failures, []);
  assert.deepEqual(m.imgs(), ["file:///c/media/2.png"]);
});