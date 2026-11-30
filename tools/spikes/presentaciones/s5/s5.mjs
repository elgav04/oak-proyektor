// Cliente CDP minimo (Node 22+ trae WebSocket global). Uso: node s5.mjs <puerto> <jsonConfig>
import { readFileSync } from 'node:fs';
const [port, cfgPath] = process.argv.slice(2); const cfg = JSON.parse(readFileSync(cfgPath, 'utf8').replace(/^\uFEFF/, ''));
let page;
for (let i = 0; i < 40 && !page; i++) {
  const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
  page = list.find(t => t.type === 'page' && t.url.includes('s5.html'));
  if (!page) { console.error('objetivos:', JSON.stringify(list.map(t => [t.type, t.url]))); await new Promise(r => setTimeout(r, 250)); }
}
if (!page) throw new Error('no se encontro la pagina s5.html');
const ws = new WebSocket(page.webSocketDebuggerUrl);
await new Promise(r => ws.addEventListener('open', r)); let id = 0; const pend = new Map();
ws.addEventListener('message', e => { const m = JSON.parse(e.data); if (m.id && pend.has(m.id)) { pend.get(m.id)(m); pend.delete(m.id); } });
const send = (method, params = {}) => new Promise(r => { const i = ++id; pend.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
const ev = async (expr) => { const r = await send('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true, timeout: 600000 }); if (r.result.exceptionDetails) throw new Error(JSON.stringify(r.result.exceptionDetails)); return r.result.result.value; };
const metrics = async () => { const m = (await send('Performance.getMetrics')).result.metrics; const g = n => m.find(x => x.name === n)?.value; return { jsHeapMB: +(g('JSHeapUsedSize') / 1048576).toFixed(1), nodes: g('Nodes'), docs: g('Documents') }; };
await send('Performance.enable'); const out = {};
for (const [name, urls] of Object.entries(cfg.sets)) out['decode_' + name] = await ev(`s5.decodeTimes(${JSON.stringify(urls)})`);
out.metricsBefore = await metrics();
out.navigateRelease = await ev(`s5.navigate(${JSON.stringify(cfg.nav)}, ${cfg.n}, ${cfg.hold}, true)`);
out.metricsAfter = await metrics();
console.log(JSON.stringify(out)); ws.close(); process.exit(0);


