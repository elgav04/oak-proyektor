// «Backend» SINTÉTICO de las listas de culto para los tests del panel: habla el protocolo REAL (sobres v13) con el cliente IPC real. TODA la letra y el texto bíblico
// están inventados aquí (palabras sueltas): nada real. Responde las lecturas que usa la pestaña «Lista» (playlist.*, song.get/getSettings, bible.chapter/getSettings) y
// REGISTRA los comandos; cada `output.showContent` se «confirma» como lo haría el backend real (evento `output.stateChanged` con el `origin` en el slide).
import { V } from "./protocol-version.mjs";
import { loadTs } from "./helper.mjs";
import { body } from "./song-fixtures.mjs";

const { IpcClient } = await loadTs("/src/ipc/client.ts");

const THEME = { fontFamily: "Arial, sans-serif", fontSize: 60, color: "#FFFFFF", outlineWidth: 2, outlineColor: "#000000", shadowBlur: 8, shadowOffset: 3, shadowColor: "#000000CC", align: "center", verticalAlign: "middle", lineHeight: 1.25, marginTop: 70, marginRight: 120, marginBottom: 70, marginLeft: 120, autoFit: true, minFontSize: 36 };
const BIBLE_THEME = { ...THEME, fontSize: 64, lineHeight: 1.3, minFontSize: 40 };

/** Una canción de n secciones de 1 línea cada una (cada sección cabe en una diapositiva y el orden natural da n diapositivas). */
export const songOf = (title, n = 3, extra = {}) => ({
  title,
  sections: Array.from({ length: n }, (_, i) => ({ label: i === 0 ? "Verso 1" : `Verso ${i + 1}`, text: body(i + 1, 1) })),
  ...extra,
});

export function createListBackend(options = {}) {
  const songs = new Map();
  const lists = new Map();
  const chapters = new Map();
  let nextSongId = 1;
  let nextListId = 1;
  let nextItemId = 1;
  const commands = [];
  /** Los show/goto de presentación que el backend real habría rechazado por su origen (tipo o posición que no es la de la diapositiva pedida). */
  const rejectedOrigins = [];
  const queries = [];
  let deliver = () => {};
  let seq = 1;
  let failure = null;
  const state = {
    playlistSettings: { onItemEnd: options.onItemEnd ?? "stay" },
    songSettings: { theme: THEME, transitionMs: 400, atEnd: "stay" },
    installedBibles: options.installedBibles ?? ["TST"],
    bibleSettings: { defaultBible: "TST", projectOnNavigate: false, superscriptNumbers: true, showAttribution: true, transitionMs: 280, theme: BIBLE_THEME, shortNames: [] },
    output: null,
    master: "live",
    window: { isOpen: true, isPaused: false },
    /** v19: la biblioteca (id → { kind, name }), el video en primer plano y la pista de audio que confirmaría el backend. */
    library: new Map(),
    foreground: null,
    track: null,
  };

  const envelope = (kind, type, payload, id = crypto.randomUUID()) => JSON.stringify({ v: V, id, kind, type, payload });
  const reply = (req, result, error = null) => deliver(envelope("reply", req.type, error ? { ok: false, result: null, error } : { ok: true, result, error: null }, req.id));
  const fail = (req, code, message) => deliver(envelope("reply", req.type, { ok: false, result: null, error: { code, message } }, req.id));
  const event = (type, payload) => deliver(envelope("event", type, payload));

  const addSong = ({ title, sections, arrangement, background = null }) => {
    const s = {
      id: nextSongId++, title, author: null, copyright: null, ccliNumber: null, notes: null, revision: 1, createdAt: "2026-11-25T10:00:00.000Z", updatedAt: "2026-11-25T10:00:00.000Z", background,
      sections: sections.map((x, i) => ({ id: i + 1, kind: "verse", label: x.label, text: x.text })),
      arrangement: arrangement ?? sections.map((_, i) => i), text: "", usedInServices: 0, usedInLists: [],
    };
    songs.set(s.id, s);
    return s;
  };
  const addChapter = (bible, bookNumber, chapter, verseTexts, attribution = "") => {
    chapters.set(`${bible}:${bookNumber}:${chapter}`, {
      bible, attribution, reference: `Libro ${bookNumber} ${chapter}`,
      verses: verseTexts.map((text, i) => ({ bookNumber, bookName: "Libro sintético", chapter, verseNumber: i + 1, text })),
    });
  };

  /** Un medio de la biblioteca (video o audio). */
  // Presentaciones (v20): `slides` = una lista de booleanos «falta la imagen».
  const presentations = new Map();
  const addPresentation = (id, title, slides) => { presentations.set(id, { title, slides: slides.map((missing) => ({ missing })), revision: 1 }); return id; };
  const addMedia = (id, kind, name) => { state.library.set(id, { kind, name }); return id; };

  /** Una lista con elementos: `{ song: id }`, `{ passage: [book, chapter, start, end?, bible] }`, `{ note: "título", text?, clear? }` o `{ media: id, startMode?, onEnd?, loop?, problem? }` (v19). */
  const addList = ({ name, date = null, items = [] }) => {
    const list = { id: nextListId++, name, serviceDate: date, notes: "", revision: 1, createdAt: "2026-11-25T10:00:00.000Z", updatedAt: "2026-11-25T10:00:00.000Z", items: [] };
    lists.set(list.id, list);
    for (const spec of items) addItem(list.id, spec);
    return list;
  };
  const addItem = (listId, spec) => {
    const list = lists.get(listId);
    const base = { id: nextItemId++, position: list.items.length, songId: null, bookNumber: null, chapter: null, verseStart: null, verseEnd: null, bibleAbbreviation: null, note: null, clearOnActivate: false, resolution: null, offeredBible: null, isMissing: false, mediaId: null, mediaKind: null, startMode: null, onEnd: null, loop: false, mediaProblem: null, durationMs: null, presentationId: null, slideCount: null, presentationProblem: null };
    let item;
    if (spec.song !== undefined) item = { ...base, itemType: "song", songId: spec.song, title: spec.title ?? songs.get(spec.song)?.title ?? "Canción" };
    else if (spec.passage) { const [b, c, s, e, bible] = spec.passage; item = { ...base, itemType: "passage", title: spec.title ?? `Libro ${b} ${c}:${s}${e ? `-${e}` : ""}`, bookNumber: b, chapter: c, verseStart: s, verseEnd: e ?? null, bibleAbbreviation: bible, forcedResolution: spec.resolution ?? null }; }
    else if (spec.media !== undefined) {
      const m = state.library.get(spec.media);
      item = { ...base, itemType: "media", mediaId: spec.media, title: spec.title ?? m?.name ?? "Medio", mediaKind: m?.kind ?? "video", startMode: spec.startMode ?? (m?.kind === "audio" ? "READY" : "PLAY"), onEnd: spec.onEnd ?? "BACK", loop: spec.loop ?? false, mediaProblem: spec.problem ?? null, durationMs: 5000 };
    }
    else if (spec.presentation !== undefined) {
      const p = presentations.get(spec.presentation);
      item = { ...base, itemType: "presentation", presentationId: spec.presentation, title: spec.title ?? p?.title ?? "Presentación", slideCount: p?.slides.length ?? 0 };
    }
    else item = { ...base, itemType: "note", title: spec.note, note: spec.text ?? null, clearOnActivate: spec.clear ?? false };
    list.items.push(item);
    return item;
  };
  const view = (list) => {
    const items = list.items.map((it, i) => {
      const pres = it.itemType === "presentation" ? presentations.get(it.presentationId) : null;
      const available = pres ? pres.slides.filter((s) => !s.missing).length : 0;
      const missing = (it.itemType === "song" && !songs.has(it.songId)) || (it.itemType === "media" && (!state.library.has(it.mediaId) || it.mediaProblem !== null)) || (it.itemType === "presentation" && !pres);
      const installed = state.installedBibles.includes(it.bibleAbbreviation);
      const resolution = it.itemType !== "passage" ? null : (it.forcedResolution ?? (installed ? "resolved" : "bibleNotInstalled"));
      const offeredBible = resolution === "bibleNotInstalled" && state.installedBibles.includes(state.bibleSettings.defaultBible) ? state.bibleSettings.defaultBible : null;
      const projectable = it.itemType === "song" || it.itemType === "media" ? !missing : it.itemType === "passage" ? resolution === "resolved" : it.itemType === "presentation" ? !missing && available > 0 : false;
      const { forcedResolution, ...rest } = it;
      void forcedResolution;
      const presentationProblem = it.itemType !== "presentation" ? null : !pres ? "missingPresentation" : available < pres.slides.length ? "missingSlides" : null;
      return { ...rest, position: i, title: it.itemType === "song" && !missing ? songs.get(it.songId).title : pres ? pres.title : it.title, isMissing: missing, resolution, offeredBible, projectable, slideCount: pres ? pres.slides.length : it.slideCount, presentationProblem };
    });
    return { id: list.id, name: list.name, serviceDate: list.serviceDate, notes: list.notes, revision: list.revision, createdAt: list.createdAt, updatedAt: list.updatedAt, missingCount: items.filter((i) => i.isMissing).length, items };
  };

  const outputPayload = () => ({
    seq: seq++,
    state: {
      schemaVersion: 4, revision: 0, master: state.master,
      background: { kind: "color", color: "#102030", mediaUrl: null, fileName: null, muted: true, transitionMs: 0, warning: null, retry: 0 },
      content: state.slide ? { slide: state.slide, transitionMs: state.transitionMs ?? 0 } : { slide: null, transitionMs: 0 },
      overlays: { alert: null },
      foreground: state.foreground,
    },
    window: state.window,
  });
  /** Publica el estado de la salida (lo que el backend confirmaría). */
  const confirm = () => { state.output = outputPayload(); event("output.stateChanged", state.output); return state.output; };

  let audioSeq = 1;
  const audioPayload = () => ({
    seq: audioSeq++,
    route: { usesWindowsDefault: true, churchDeviceId: null, churchDeviceName: null, churchConnected: true, defaultDeviceId: null, defaultDeviceName: null, mismatch: false },
    devices: [], track: state.track, defaultChange: null,
    settings: { churchDeviceId: null, churchDeviceName: null, masterVolumePct: 50, trackFadeInMs: 500, trackFadeOutMs: 800, videoFadeInMs: 400, videoFadeOutMs: 400, resumeOnDeviceReturn: false, pauseBackgroundUnderVideo: false },
  });
  const confirmAudio = () => { event("audio.stateChanged", audioPayload()); };
  let fgCounter = 0;

  const handleQuery = (req) => {
    queries.push(req);
    switch (req.type) {
      case "playlist.getSettings": return reply(req, state.playlistSettings);
      case "presentation.list": {
        const items = [...presentations.entries()].map(([id, p]) => ({ id, title: p.title, sourceType: "pptx", originalFileName: null, sourceBytes: 1000, slideCount: p.slides.length, skippedHidden: 0, missingSlides: p.slides.filter((s) => s.missing).length, originalMissing: false, longSidePx: 1920, imagesBytes: 1000, revision: p.revision, thumbnailUrl: null, createdAt: "t", updatedAt: "t" }));
        return reply(req, { items, truncated: false, totalItems: items.length });
      }
      case "presentation.getCapabilities": return reply(req, { pdf: true, powerPoint: { state: "available", version: "16.0" }, longSidePx: 1920, maxSourceMiB: 100, maxSlides: 100 });
      case "presentation.get": {
        const p = presentations.get(req.payload.id);
        if (!p) return reply(req, null, { code: "presentation.notFound", message: "La presentación ya no existe." });
        return reply(req, { item: { id: req.payload.id, title: p.title, slideCount: p.slides.length, revision: p.revision }, slides: p.slides.map((s, index) => ({ index, mediaId: 1000 + index, thumbnailUrl: s.missing ? null : `file:///c/thumbs/${index}.jpg`, width: 1920, height: 1080, missing: s.missing })), mixedAspect: false, usedInLists: p.usedInLists ?? [] });
      }
      case "audio.getState": return reply(req, audioPayload());
      case "song.getSettings": return reply(req, state.songSettings);
      case "bible.getSettings": return reply(req, state.bibleSettings);
      case "playlist.list": return reply(req, { truncated: false, playlists: [...lists.values()].map((l) => { const v = view(l); return { id: l.id, name: l.name, serviceDate: l.serviceDate, itemCount: v.items.length, missingCount: v.missingCount, revision: l.revision }; }) });
      case "playlist.get": { const l = lists.get(req.payload.id); return l ? reply(req, view(l)) : fail(req, "playlist.notFound", "La lista no existe (puede que se haya borrado)."); }
      case "song.list": return reply(req, { truncated: false, songs: [...songs.values()].map((s) => ({ id: s.id, title: s.title, author: null, updatedAt: s.updatedAt, fragment: null })) });
      case "song.search": {
        const q = req.payload.query.toLowerCase();
        return reply(req, { query: req.payload.query, truncated: false, songs: [...songs.values()].filter((s) => s.title.toLowerCase().includes(q)).map((s) => ({ id: s.id, title: s.title, author: null, updatedAt: s.updatedAt, fragment: null })) });
      }
      case "bible.list": return reply(req, { bibles: state.installedBibles.map((a, i) => ({ id: i + 1, abbreviation: a, name: `Biblia sintética ${a}`, language: "es", attribution: "", numberingProfile: null, books: 1, verses: 3 })) });
      case "song.get": { const s = songs.get(req.payload.id); return s ? reply(req, s) : fail(req, "song.notFound", "La canción no existe (puede que se haya borrado)."); }
      case "bible.chapter": {
        const c = chapters.get(`${req.payload.bible}:${req.payload.bookNumber}:${req.payload.chapter}`);
        return c ? reply(req, c) : fail(req, "bible.notFound", "Esa Biblia no está instalada.");
      }
      default: return fail(req, "unknown_message", req.type);
    }
  };

  // ───── escrituras de listas (con la misma semántica de revisión que el backend real) ─────
  const changed = (cmd, listId, revision, kind, extra = {}) => event("playlist.changed", { commandId: cmd.id, playlistId: listId, revision, kind, itemId: extra.itemId ?? null, sourceId: extra.sourceId ?? null, copied: extra.copied ?? 0, skipped: extra.skipped ?? 0 });
  const failed = (cmd, code, message) => event("command.failed", { commandId: cmd.id, commandType: cmd.type, error: { code, message } });
  const holdWrites = []; let holdAll = false;
  const handleWrite = (cmd) => {
    const p = cmd.payload;
    if (holdAll) { holdWrites.push(cmd); return; }
    writes.push(cmd.type);
    if (cmd.type === "playlist.create") {
      if (!p.name || p.name.trim() === "") return failed(cmd, "playlist.invalidRequest", "La lista necesita un nombre.");
      const l = addList({ name: p.name.trim(), date: p.serviceDate ?? null });
      return changed(cmd, l.id, 1, "created");
    }
    if (cmd.type === "playlist.duplicate") {
      const src = lists.get(p.id); if (!src) return failed(cmd, "playlist.notFound", "La lista no existe.");
      const v = view(src); const keep = v.items.filter((i) => !i.isMissing);
      const copy = addList({ name: p.name.trim(), date: p.serviceDate ?? null });
      for (const i of keep) copy.items.push({ ...i, id: nextItemId++ });
      return changed(cmd, copy.id, 1, "duplicated", { sourceId: src.id, copied: keep.length, skipped: v.items.length - keep.length });
    }
    const listId = p.playlistId ?? p.id;
    const list = lists.get(listId);
    if (!list) return failed(cmd, "playlist.notFound", "La lista no existe (puede que se haya borrado).");
    // v14: borrar también exige la revisión (como mover, quitar, editar y cambiar los datos de la lista). Añadir no la exige.
    if (cmd.type !== "playlist.addItem" && p.expectedRevision !== list.revision) return failed(cmd, "playlist.conflict", "La lista cambió desde que la abriste.");
    if (cmd.type === "playlist.delete") { lists.delete(listId); return changed(cmd, listId, 0, "deleted"); }
    if (cmd.type === "playlist.update") { list.name = p.name.trim(); list.serviceDate = p.serviceDate ?? null; list.notes = p.notes ?? ""; list.revision++; return changed(cmd, listId, list.revision, "updated"); }
    if (cmd.type === "playlist.addItem") {
      const d = p.item; if (list.items.length >= 100) return failed(cmd, "playlist.full", "La lista ya tiene 100 elementos.");
      if (d.itemType === "song" && !songs.has(d.songId)) return failed(cmd, "playlist.invalidRequest", "La canción que se quiere añadir no existe.");
      if (d.itemType === "media" && !state.library.has(d.mediaId)) return failed(cmd, "playlist.invalidRequest", "El medio que se quiere añadir no existe en la biblioteca.");
      const spec = d.itemType === "media" ? { media: d.mediaId, startMode: d.startMode ?? undefined, onEnd: d.onEnd ?? undefined, loop: d.loop } : d.itemType === "song" ? { song: d.songId } : d.itemType === "presentation" ? { presentation: d.presentationId } : d.itemType === "passage" ? { passage: [d.bookNumber, d.chapter, d.verseStart, d.verseEnd, d.bibleAbbreviation], title: d.title ?? undefined } : { note: d.title, text: d.note, clear: d.clearOnActivate };
      const item = addItem(listId, spec);
      list.items.pop();
      const at = p.position ?? list.items.length;
      list.items.splice(Math.max(0, Math.min(list.items.length, at)), 0, item);
      list.revision++;
      return changed(cmd, listId, list.revision, "itemAdded", { itemId: item.id });
    }
    const at = list.items.findIndex((i) => i.id === p.itemId);
    if (at < 0) return failed(cmd, "playlist.itemNotFound", "El elemento ya no está en la lista.");
    if (cmd.type === "playlist.moveItem") { const [it] = list.items.splice(at, 1); list.items.splice(p.toIndex, 0, it); list.revision++; return changed(cmd, listId, list.revision, "itemMoved", { itemId: p.itemId }); }
    if (cmd.type === "playlist.removeItem") { list.items.splice(at, 1); list.revision++; return changed(cmd, listId, list.revision, "itemRemoved", { itemId: p.itemId }); }
    if (cmd.type === "playlist.updateItem") {
      const it = list.items[at];
      // Como el backend real: se normaliza (recortar; nota vacía = sin nota) y, si nada cambia, no hay revisión nueva NI evento.
      let changes = 0;
      const set = (field, value) => { if ((it[field] ?? null) !== value) { it[field] = value; changes++; } };
      if (it.itemType === "note") {
        if (p.bibleAbbreviation != null) return failed(cmd, "playlist.invalidRequest", "Una nota no tiene Biblia.");
        if (p.title != null) set("title", p.title.trim());
        if (p.note != null) set("note", p.note.trim() === "" ? null : p.note.trim());
        if (p.clearOnActivate != null) set("clearOnActivate", p.clearOnActivate);
      } else if (it.itemType === "passage") {
        if (p.title != null || p.note != null || p.clearOnActivate != null) return failed(cmd, "playlist.invalidRequest", "Un pasaje solo permite cambiar su Biblia preferida.");
        if (p.bibleAbbreviation != null) set("bibleAbbreviation", p.bibleAbbreviation.trim());
      } else if (it.itemType === "media") {
        if (p.title != null || p.note != null || p.clearOnActivate != null || p.bibleAbbreviation != null) return failed(cmd, "playlist.invalidRequest", "Un medio solo permite cambiar cómo arranca, qué hace al terminar y si se repite.");
        if (p.startMode != null) set("startMode", p.startMode);
        if (p.onEnd != null) set("onEnd", p.onEnd);
        if (p.loop != null) set("loop", p.loop);
      } else return failed(cmd, "playlist.invalidRequest", "Este tipo de elemento no tiene campos editables.");
      if (changes === 0) return;
      list.revision++; return changed(cmd, listId, list.revision, "itemUpdated", { itemId: p.itemId });
    }
  };
  const writes = [];

  let slideCounter = 0;
  const handleCommand = (cmd) => {
    commands.push(cmd);
    if (failure && failure.type === cmd.type) {
      const f = failure; failure = null;
      return event("command.failed", { commandId: cmd.id, commandType: cmd.type, error: { code: f.code, message: f.message } });
    }
    switch (cmd.type) {
      case "output.showContent":
        state.slide = { id: `s${++slideCounter}`, blocks: cmd.payload.blocks.map((text) => ({ text })), theme: cmd.payload.theme, origin: cmd.payload.origin ?? null };
        state.transitionMs = cmd.payload.transitionMs;
        if (options.autoConfirm !== false) confirm();
        return;
      case "output.clearContent": state.slide = null; if (options.autoConfirm !== false) confirm(); return;
      case "playlist.setSettings": state.playlistSettings = { ...cmd.payload }; return;
      case "presentation.show": case "presentation.goto": {
        const p = cmd.payload;
        const pres = presentations.get(p.presentationId);
        // La MISMA regla que `PresentationHandlers.ValidateTarget` del backend real: un origen debe ser de tipo «presentation» y con la posición de la diapositiva pedida.
        if (p.origin && (p.origin.itemType !== "presentation" || p.origin.position !== p.index)) rejectedOrigins.push({ type: cmd.type, index: p.index, origin: p.origin });
        if (p.origin && (p.origin.itemType !== "presentation" || p.origin.position !== p.index)) return event("command.failed", { commandId: cmd.id, commandType: cmd.type, error: { code: "presentation.invalidRequest", message: "El origen de una diapositiva debe ser de tipo «presentation» y con su misma posición." } });
        if (cmd.type === "presentation.goto" && state.presSession !== p.presentationId) return event("command.failed", { commandId: cmd.id, commandType: cmd.type, error: { code: "presentation.notLoaded", message: "La presentación no está abierta en la salida: ábrela de nuevo." } });
        if (!pres) return event("command.failed", { commandId: cmd.id, commandType: cmd.type, error: { code: "presentation.notFound", message: "La presentación ya no existe." } });
        if (cmd.type === "presentation.show") state.presSession = p.presentationId;
        if (pres.slides[p.index]?.missing) return event("command.failed", { commandId: cmd.id, commandType: cmd.type, error: { code: "presentation.slideMissing", message: `La diapositiva ${p.index + 1} no está disponible (falta el archivo).` } });
        state.slide = { id: `p${++slideCounter}`, blocks: [], theme: THEME, origin: p.origin ?? null, image: { url: `file:///c/media/${p.presentationId}-${p.index}.png`, preload: [], presentationId: p.presentationId, index: p.index } };
        state.transitionMs = p.transitionMs ?? 200;
        if (options.autoConfirm !== false) confirm();
        return;
      }
      case "media.play": {
        const p = cmd.payload; const m = state.library.get(p.mediaId);
        if (!m) return event("command.failed", { commandId: cmd.id, commandType: cmd.type, error: { code: "media.notFound", message: "Ese medio ya no está en la biblioteca." } });
        if (m.kind === "video") {
          state.foreground = { id: `f${++fgCounter}`, mediaId: p.mediaId, url: `file:///C:/datos/media/${p.mediaId}.mp4`, fileName: m.name, phase: p.startPlaying === false ? "paused" : "playing", clipVolumePct: 100, volumePct: 50, muted: p.muted, loop: p.loop, seekMs: 0, seekSeq: 0, fadeInMs: 400, fadeOutMs: 400, backdrop: p.backdrop, onEnd: p.onEnd, pauseBackground: false, origin: p.origin ?? null };
          confirm();
        } else {
          state.track = { mediaId: p.mediaId, phase: p.startPlaying === true ? "playing" : "paused", positionMs: 0, durationMs: 5000, loop: p.loop, volumePct: 100, errorCode: null, errorMessage: null, origin: p.origin ?? null, onEnd: p.onEnd };
          confirmAudio();
        }
        return;
      }
      case "media.stop":
        if (cmd.payload.target === "foreground") { state.foreground = null; confirm(); } else { state.track = null; confirmAudio(); }
        return;
      case "media.setLoop":   // solo la reproducción ACTUAL: nunca toca la lista guardada
        if (cmd.payload.target === "foreground") { if (state.foreground) { state.foreground = { ...state.foreground, loop: cmd.payload.loop }; confirm(); } }
        else if (state.track) { state.track = { ...state.track, loop: cmd.payload.loop }; confirmAudio(); }
        return;
      case "playlist.create": case "playlist.update": case "playlist.addItem": case "playlist.moveItem": case "playlist.removeItem": case "playlist.updateItem": case "playlist.duplicate": case "playlist.delete":
        return handleWrite(cmd);
      default: return;
    }
  };

  const transport = {
    send: (raw) => {
      const msg = JSON.parse(raw);
      queueMicrotask(() => { if (msg.kind === "query") handleQuery(msg); else handleCommand(msg); });
    },
    onMessage: (cb) => { deliver = cb; },
  };
  const client = new IpcClient(transport);

  return {
    client, state, songs, lists, commands, queries,
    addSong, addChapter, addList, addItem,
    sent: (type) => commands.filter((c) => c.type === type),
    shows: () => commands.filter((c) => c.type === "output.showContent"),
    presentationShows: () => commands.filter((c) => c.type === "presentation.show"),
    rejectedOrigins: () => rejectedOrigins,
    presentationGotos: () => commands.filter((c) => c.type === "presentation.goto"),
    confirm,
    /** El estado de salida que vería el panel (el último confirmado). */
    output: () => state.output,
    setMaster: (master) => { state.master = master; return confirm(); },
    setWindow: (w) => { state.window = { ...state.window, ...w }; return confirm(); },
    /** Otro panel o la Biblia proyectan algo que NO viene de una lista. */
    showForeign: (text) => { state.slide = { id: `f${++slideCounter}`, blocks: [{ text }], theme: THEME, origin: null }; return confirm(); },
    /** El estado trae un origen a mano (de otra lista, de un elemento que no existe…). */
    showOrigin: (origin, text = "texto sintético") => { state.slide = { id: `o${++slideCounter}`, blocks: [{ text }], theme: THEME, origin }; return confirm(); },
    event, addMedia, addPresentation, presentations,
    /** El video o la pista TERMINÓ (lo que haría el backend): `back` lo quita, `stay` y `next` lo dejan terminado; con `next` y origen avisa al panel (`media.ended`). */
    endMedia: (target) => {
      const cur = target === "foreground" ? state.foreground : state.track;
      if (!cur || cur.loop) return;   // un medio en bucle nunca termina (el backend real tampoco recibe «ended»)
      if (target === "foreground") { state.foreground = cur.onEnd === "back" ? null : { ...cur, phase: "ended" }; confirm(); }
      else { state.track = { ...cur, phase: "ended" }; confirmAudio(); }
      if (cur.onEnd === "next" && cur.origin) event("media.ended", { target, mediaId: cur.mediaId, origin: cur.origin });
    },
    removeSong: (id) => { songs.delete(id); event("song.changed", { commandId: "x", songId: id, revision: 0, kind: "deleted", usedInServices: 1, usedInLists: [] }); },
    failNext: (type, code, message) => { failure = { type, code, message }; },
    /** Los comandos de escritura de listas que sí se aplicaron (en orden). */
    writes,
    /** Retiene las escrituras (el backend «tarda») hasta `releaseWrites()`. */
    holdWrites: () => { holdAll = true; },
    releaseWrites: () => { holdAll = false; while (holdWrites.length > 0) handleWrite(holdWrites.shift()); },
    /** Otra ventana edita la lista: sube su revisión SIN avisar a este panel. */
    externalEdit: (listId, fn) => { const l = lists.get(listId); fn(l); l.revision++; },
    /** …y esta vez sí avisa (llega `playlist.changed`). */
    externalEditNotify: (listId, fn) => { const l = lists.get(listId); fn(l); l.revision++; event("playlist.changed", { commandId: "otra-ventana", playlistId: listId, revision: l.revision, kind: "itemAdded", itemId: null, sourceId: null, copied: 0, skipped: 0 }); },
  };
}

export const fakeFit = () => ({ fits: (blocks) => blocks.reduce((n, b) => n + b.split("\n").reduce((m, l) => m + Math.max(1, Math.ceil(l.length / 40)), 0), 0) <= 6, dispose: () => undefined });
