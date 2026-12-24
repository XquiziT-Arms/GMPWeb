// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// GMP Web's static build, timed in Chrome:  SITE_DIR=<site> node tools/pages/perf.mjs
// Serves SITE_DIR at http://127.0.0.1:<5181-5189>/browser/ as test.mjs does, drives headless Chrome over CDP and times
// what a user does on a load with Measurement tabs: open it, switch load tabs, select / add / close a Measurement tab
// (close's undo), edit a chrono value, edit a load field. Each action RUNS times (median, min, max): the page's own time
// from the action to its answer shown (GMP.change's promise: request + render), the answer's own request time, the
// requests the page sends after it (chart, drawing, pictures) until the network is quiet, and the JS long tasks. The
// worker's own timings come from console lines "gmp-perf <json>" when the site logs them (a build with temporary
// worker timing lines added by hand; never committed).
// Env: SITE_DIR (required), PERF_LOAD (a .grtload; default GMP's validation 035, two Measurement tabs, 20 strings, a
// 10-step ladder), GMP_VALIDATION (GMP's validation/ folder), RUNS (default 5), PERF_OUT (a JSON file for every sample), CHROME, CDP_PORT (default 9353),
// TEST_PORTS (default 5181-5189), PERF_ACTIONS (comma-separated subset), PERF_CPU (Chrome's CPU throttling rate, e.g. 4),
// PERF_SHOTS (a folder: a screenshot of each gesture PERF_SHOT_MS (default 30) ms after it, to see the page before the answer).
// The g-* actions are the user's own gestures (a click on the tab strip, "Yes" in "Close Tab?", a typed value and its
// change event): "first" is the frame that paints the first visible change after the gesture (a shown element changed,
// outside the dialog or menu the gesture closes; the busy cursor alone doesn't count), "done" the answer shown.
import { spawn } from "node:child_process";
import { createServer } from "node:http";
import { existsSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { extname, join, normalize, resolve } from "node:path";

const repo = resolve(new URL("../..", import.meta.url).pathname);
const SITE = process.env.SITE_DIR;
if (!SITE || !existsSync(join(SITE, "index.html"))) { console.log("FAIL  SITE_DIR must be a built site"); process.exit(1); }
const tag = readFileSync(join(repo, "sync/gmp-version"), "utf8").trim();
const VAL = process.env.GMP_VALIDATION || join(repo, "dist/gmp-src", tag, "validation");
const LOAD = process.env.PERF_LOAD || join(VAL, "loads",
  "035 6.5 CM Hybrid 130 ELD-M VV N550 39.5 to 45.5 gr 2.800 COAL 10 Step Ladder (Chrono vs Sim.grtload");
const LOAD2 = join(VAL, "loads", "000 6.5 CM 144 H4350.grtload");
const RUNS = +(process.env.RUNS || 5);
const CHROME = process.env.CHROME || "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
const CDP_PORT = +(process.env.CDP_PORT || 9353);
const PORTS = (process.env.TEST_PORTS || "5181,5182,5183,5184,5185,5186,5187,5188,5189").split(",").map(Number);
const CPU = +(process.env.PERF_CPU || 1);
const SHOTS = process.env.PERF_SHOTS || "", SHOT_MS = +(process.env.PERF_SHOT_MS || 30);   // Chrome's CPU throttling (DevTools' "4x slowdown" = 4): a slower PC
const ACTIONS = process.env.PERF_ACTIONS ? new Set(process.env.PERF_ACTIONS.split(",")) : null;
const TMP = mkdtempSync(join(tmpdir(), "gmpweb-perf-"));
const sleep = ms => new Promise(r => setTimeout(r, ms));

const types = { ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".mjs": "text/javascript", ".css": "text/css", ".json": "application/json",
  ".wasm": "application/wasm", ".png": "image/png", ".ico": "image/x-icon", ".svg": "image/svg+xml", ".dat": "application/octet-stream", ".dll": "application/octet-stream",
  ".pdb": "application/octet-stream", ".xml": "application/xml", ".jpg": "image/jpeg" };
const server = createServer((req, res) => {
  const url = new URL(req.url, "http://x");
  let path = decodeURIComponent(url.pathname);
  if (!path.startsWith("/browser/") || /\/api\//.test(path)) return void res.writeHead(404).end();
  path = path.slice("/browser/".length) || "index.html";
  if (path.endsWith("/")) path += "index.html";
  const file = normalize(join(SITE, path));
  if (!file.startsWith(normalize(SITE)) || !existsSync(file) || !statSync(file).isFile()) return void res.writeHead(404).end();
  res.writeHead(200, { "Content-Type": types[extname(file)] ?? "application/octet-stream", "Cache-Control": "no-cache" });
  res.end(readFileSync(file));
});
let port;
for (const p of PORTS) if (await new Promise(r => { server.once("error", () => r(false)); server.listen(p, "127.0.0.1", () => r(true)); })) { port = p; break; }
if (!port) { console.log("FAIL  no free port"); process.exit(1); }
const SITE_URL = `http://127.0.0.1:${port}/browser/`;

const perfLines = [];   // the worker's "gmp-perf {...}" console lines, in order
class Tab {
  constructor(ws) {
    this.ws = ws; this.id = 0; this.pending = new Map(); this.workers = new Map();
    ws.onmessage = e => {
      const m = JSON.parse(e.data);
      if (m.id && this.pending.has(m.id)) { this.pending.get(m.id)(m); this.pending.delete(m.id); return; }
      const p = m.params;
      if (m.method === "Target.attachedToTarget") {
        this.workers.set(p.sessionId, p.targetInfo.url);
        const steps = [["Runtime.enable"], ["Target.setAutoAttach", { autoAttach: true, waitForDebuggerOnStart: false, flatten: true }], ["Runtime.runIfWaitingForDebugger"]];
        if (CPU > 1) steps.unshift(["Emulation.setCPUThrottlingRate", { rate: CPU }]);   // workers too, where Chrome takes it
        for (const [method, params] of steps)
          this.ws.send(JSON.stringify({ id: ++this.id, sessionId: p.sessionId, method, params }));
        return;
      }
      if (m.method === "Runtime.consoleAPICalled") {
        const text = p.args.map(a => a.value ?? a.description).join(" ");
        if (text.startsWith("gmp-perf ")) { try { perfLines.push({ at: Date.now(), ...JSON.parse(text.slice(9)) }); } catch { } }
        else if (process.env.PERF_VERBOSE) console.log("   console:", text.slice(0, 300));
      }
      if (m.method === "Runtime.exceptionThrown" && process.env.PERF_VERBOSE) console.log("   error:", p.exceptionDetails.exception?.description ?? p.exceptionDetails.text);
    };
  }
  static async open() {
    const t = await (await fetch(`http://127.0.0.1:${CDP_PORT}/json/new?about:blank`, { method: "PUT" })).json();
    const ws = new WebSocket(t.webSocketDebuggerUrl);
    await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
    const tab = new Tab(ws);
    for (const d of ["Page", "Runtime", "DOM"]) await tab.send(d + ".enable");
    await tab.send("Target.setAutoAttach", { autoAttach: true, waitForDebuggerOnStart: false, flatten: true });
    if (CPU > 1) await tab.send("Emulation.setCPUThrottlingRate", { rate: CPU });
    return tab;
  }
  send(method, params = {}, sessionId) { return new Promise(r => { const i = ++this.id; this.pending.set(i, r); this.ws.send(JSON.stringify({ id: i, sessionId, method, params })); }); }
  async eval(js) {
    const r = await this.send("Runtime.evaluate", { expression: `(async () => { ${js} })()`, awaitPromise: true, returnByValue: true, userGesture: true, timeout: 120000 });
    if (r.result?.exceptionDetails) throw new Error((r.result.exceptionDetails.exception?.description ?? r.result.exceptionDetails.text).slice(0, 400));
    return r.result?.result?.value;
  }
  async until(js, seconds, what) {
    const end = Date.now() + seconds * 1000;
    while (Date.now() < end) { try { const v = await this.eval(js); if (v) return v; } catch { } await sleep(50); }
    throw new Error(`${what}: not within ${seconds} s`);
  }
  async setFile(selector, path) {
    const doc = await this.send("DOM.getDocument", { depth: 0 });
    const q = await this.send("DOM.querySelector", { nodeId: doc.result.root.nodeId, selector });
    const r = await this.send("DOM.setFileInputFiles", { nodeId: q.result.nodeId, files: [path] });
    if (r.error) throw new Error(r.error.message);
  }
}

// in the page: every fetch (url, start, end, bytes), each render's end and the long tasks, from performance.now()
const INSTRUMENT = `if (!window.__perf) {
  window.__perf = { reqs: [], renders: [], longs: [], inflight: 0 };
  const f = window.fetch.bind(window);
  window.fetch = async (u, o) => {
    const rec = { u: String(u).replace(/^.*\\/api\\//, "/api/").replace(/[0-9a-f]{32}/, "{id}"), m: o?.method || "GET", t0: performance.now() };
    __perf.reqs.push(rec); __perf.inflight++;
    try { const r = await f(u, o); const b = await r.clone().arrayBuffer(); rec.bytes = b.byteLength; rec.status = r.status; return r; }
    finally { rec.t1 = performance.now(); __perf.inflight--; }
  };
  // app.js's requests straight to the runtime (boot.js __gmpBoot.api), timed the same way
  const a = window.__gmpBoot?.api;
  if (a) window.__gmpBoot.api = async q => {
    const rec = { u: (q.path + (q.query || "")).replace(/[0-9a-f]{32}/, "{id}"), m: q.method, t0: performance.now() };
    __perf.reqs.push(rec); __perf.inflight++;
    try { const r = await a(q); rec.bytes = r?.body?.byteLength; rec.status = r?.status; return r; }
    finally { rec.t1 = performance.now(); __perf.inflight--; }
  };
  GMP.onRender(() => __perf.renders.push(performance.now()));
  // the first visible change after an action (armed by timedGesture): a DOM change on a shown element outside the
  // dialogs and menus the gesture itself closes, stamped at the next animation frame (the frame that paints it)
  const shown = n => n && n.isConnected && n.getClientRects().length > 0;
  const own = n => n?.nodeType === 1 && (n.matches("dialog, .popup") || n.closest?.("dialog, .popup"));
  new MutationObserver(list => {
    if (!__perf.armed || __perf.firstAt != null) return;
    for (const m of list) {
      const n = m.target.nodeType === 1 ? m.target : m.target.parentElement;
      if (!n || own(n)) continue;
      if (m.type === "attributes" && (n === document.documentElement || n === document.body)) continue;
      if (m.type === "childList" && [...m.addedNodes, ...m.removedNodes].every(own)) continue;
      if (!shown(n)) continue;
      __perf.firstAt = performance.now(); __perf.firstWhat = (n.id || n.className || n.tagName) + " " + m.type;
      requestAnimationFrame(() => { __perf.firstFrame = performance.now(); });
      return;
    }
  }).observe(document.documentElement, { subtree: true, childList: true, attributes: true, characterData: true });
  new PerformanceObserver(l => { for (const e of l.getEntries()) __perf.longs.push([e.startTime, e.duration]); }).observe({ type: "longtask", buffered: false });
} return true;`;

// runs ACTION (page JS, awaited) and waits for the network to be quiet QUIET ms; returns the page's own timings
const QUIET = 400;
async function timed(tab, action) {
  const from = perfLines.length;
  const r = await timedPage(tab, action);
  await sleep(50);   // the worker's console lines arrive after its answer
  r.worker = perfLines.slice(from).map(({ at, ...l }) => l);
  return r;
}
function timedPage(tab, action) {
  return tab.eval(`const P = __perf; P.reqs = []; P.renders = []; P.longs = [];
    const t0 = performance.now();
    await (async () => { ${action} })();
    const tDone = performance.now();
    let quietFrom = performance.now();
    while (true) {
      await new Promise(r => setTimeout(r, 25));
      if (P.inflight > 0 || P.reqs.some(r => r.t1 == null)) { quietFrom = performance.now(); continue; }
      const lastEnd = Math.max(tDone, ...P.reqs.map(r => r.t1));
      if (performance.now() - Math.max(quietFrom, lastEnd) >= ${QUIET}) break;
    }
    const end = Math.max(tDone, ...P.reqs.map(r => r.t1), ...P.renders);
    return { done: tDone - t0, settled: end - t0,
      reqs: P.reqs.map(r => ({ u: r.u, m: r.m, s: +(r.t0 - t0).toFixed(1), ms: +(r.t1 - r.t0).toFixed(1), bytes: r.bytes, status: r.status })),
      renders: P.renders.map(t => +(t - t0).toFixed(1)), longs: P.longs.filter(l => l[0] >= t0).map(l => [+(l[0] - t0).toFixed(0), +l[1].toFixed(0)]) };`);
}

// a user's gesture (clicks, typing) in the page: PREP (page JS, awaited, untimed: opening a dialog, focusing a box),
// then GO (timed from its start; it does the click or the change event), then the next render and the queue's end.
// first = the frame that paints the first visible change (null: none before the answer); done = the answer shown.
async function timedGesture(tab, prep, go, name) {
  if (prep) await tab.eval(prep);
  const from = perfLines.length;
  const shot = SHOTS && name ? sleep(SHOT_MS).then(() => tab.send("Page.captureScreenshot", { format: "png" })) : null;
  const r = await tab.eval(`const P = __perf; P.reqs = []; P.renders = []; P.longs = []; P.firstAt = null; P.firstFrame = null; P.firstWhat = null;
    const rendersBefore = P.renders.length;
    const t0 = performance.now(); P.armed = true;
    await (async () => { ${go} })();
    while (P.renders.length === rendersBefore) await new Promise(r => setTimeout(r, 1));
    await GMP.idle();
    const tDone = performance.now();
    P.armed = false;
    let quietFrom = performance.now();
    while (true) {
      await new Promise(r => setTimeout(r, 25));
      if (P.inflight > 0 || P.reqs.some(r => r.t1 == null)) { quietFrom = performance.now(); continue; }
      const lastEnd = Math.max(tDone, ...P.reqs.map(r => r.t1));
      if (performance.now() - Math.max(quietFrom, lastEnd) >= ${QUIET}) break;
    }
    const end = Math.max(tDone, ...P.reqs.map(r => r.t1), ...P.renders);
    const first = P.firstFrame != null && P.firstAt < tDone ? P.firstFrame - t0 : null;
    return { done: tDone - t0, settled: end - t0, first, firstWhat: P.firstWhat,
      reqs: P.reqs.map(r => ({ u: r.u, m: r.m, s: +(r.t0 - t0).toFixed(1), ms: +(r.t1 - r.t0).toFixed(1), bytes: r.bytes, status: r.status })),
      renders: P.renders.map(t => +(t - t0).toFixed(1)), longs: P.longs.filter(l => l[0] >= t0).map(l => [+(l[0] - t0).toFixed(0), +l[1].toFixed(0)]) };`);
  if (shot) writeFileSync(join(SHOTS, name.replace(/[^\w]+/g, "-").replace(/^-|-$/g, "") + ".png"), Buffer.from((await shot).result.data, "base64"));
  await sleep(50);
  r.worker = perfLines.slice(from).map(({ at, ...l }) => l);
  return r;
}

const median = a => { const s = [...a].sort((x, y) => x - y); return s.length ? s[Math.floor((s.length - 1) / 2)] : NaN; };
const results = {};
function record(name, sample) {
  (results[name] ??= []).push(sample);
}

const proc = spawn(CHROME, ["--headless=new", `--remote-debugging-port=${CDP_PORT}`, "--remote-debugging-address=127.0.0.1", "--window-size=1400,1000",
  "--no-first-run", "--no-default-browser-check", `--user-data-dir=${join(TMP, "profile")}`, "about:blank"], { stdio: "ignore" });
const stop = () => { try { proc.kill("SIGKILL"); } catch { } };
process.once("exit", stop);
let code = 0;
try {
  for (let i = 0; i < 80; i++) { try { await (await fetch(`http://127.0.0.1:${CDP_PORT}/json/version`)).json(); break; } catch { await sleep(250); } }
  const tab = await Tab.open();
  await tab.send("Page.navigate", { url: SITE_URL });
  await tab.until(`return window.GMP?.info?.()?.dbAvailable === true;`, 240, "GMP started");
  // GMP's start-up questions (test.mjs startQuestions)
  await tab.until(`const arr = document.querySelector("dialog.arrangement[open]");
    if (arr) { arr.querySelector("footer input[type=checkbox]").checked = true; arr.querySelector("footer button").click(); return false; }
    const d = [...document.querySelectorAll("dialog.ask[open]")].find(d => d.querySelector("input[type=checkbox]"));
    if (!d) return false; d.querySelector("input[type=checkbox]").checked = true; [...d.querySelectorAll(".buttons button")].at(-1).click(); return true;`, 60, "start-up questions");
  await tab.eval(`await GMP.call("POST", "/api/verify-notice", { on: false }); return true;`);
  await tab.eval(INSTRUMENT);
  const site = JSON.parse(readFileSync(join(SITE, "version.json"), "utf8")).build;
  console.log(`site ${site} at ${SITE_URL}; load ${LOAD.split("/").pop()}; ${RUNS} runs`);
  const want = n => !ACTIONS || ACTIONS.has(n);
  const STATE_OK = `const s = GMP.state(); return s && !s.pending && s.results?.headline?.length > 0 && !s.results.computing ? s.id : null;`;

  // open: the load uploaded as File ▸ Upload does, until its results are shown and the page is quiet
  const openLoad = async file => {
    const before = await tab.eval(`return GMP.state()?.id ?? null;`);
    const r = await (async () => {
      const p = timed(tab, `await new Promise(res => { const t = setInterval(() => { const s = GMP.state();
        if (s && s.id !== ${JSON.stringify(before)} && !s.pending && s.results?.headline?.length > 0) { clearInterval(t); res(); } }, 5); });`);
      await sleep(30);
      await tab.setFile("#upload", file);
      return p;
    })();
    return r;
  };
  const ids = [];
  for (let i = 0; i < (want("open") ? RUNS : 1); i++) {
    const r = await openLoad(LOAD);
    record("open load", r);
    const id = await tab.eval(STATE_OK);
    if (i < RUNS - 1 && want("open")) {   // closed again (not changed), so each run opens it anew
      await tab.eval(`document.querySelector("#tabs .tab.on .x").click(); return true;`);
      await sleep(300);
    } else ids.push(id);
  }
  const mainId = ids[0];
  // a second load for the switch
  if (want("switch")) {
    await openLoad(LOAD2);
    const other = await tab.eval(STATE_OK);
    for (let i = 0; i < RUNS; i++) {
      for (const [to, name] of [[mainId, "switch to the load"], [other, "switch to the other load"]]) {
        record(name, await timed(tab, `document.querySelector('#tabs .tab[data-id="${to}"]').click();
          await new Promise(res => { const t = setInterval(() => { if (GMP.state()?.id === "${to}") { clearInterval(t); res(); } }, 2); });`));
      }
    }
  }
  await tab.eval(`document.querySelector('#tabs .tab[data-id="${mainId}"]').click(); return true;`);
  await tab.until(`return GMP.state()?.id === "${mainId}";`, 10, "the load on top");
  await tab.eval(`await GMP.idle(); return true;`);

  const measTabs = () => tab.eval(`return GMP.state().tabs.list.filter(t => t.kind === "measurement").map(t => t.id);`);
  const CHANGE = (path, body) => `await GMP.change(${JSON.stringify(path)}, ${body});`;
  // the first Measurement tab selected, then the results again
  if (want("select")) for (let i = 0; i < RUNS; i++) {
    const [m] = await measTabs();
    record("select a Measurement tab", await timed(tab, CHANGE("tab", `{ action: "select", tab: ${m} }`)));
    record("select Results", await timed(tab, CHANGE("tab", `{ action: "select", tab: null }`)));
  }
  // close a Measurement tab with strings in it (after the page's "Close tab?"), then Undo brings it back
  if (want("close")) for (let i = 0; i < RUNS; i++) {
    const m = await measTabs();
    record("close a Measurement tab (10 strings)", await timed(tab, CHANGE("tab", `{ action: "close", tab: ${m.at(-1)} }`)));
    record("undo (the tab back)", await timed(tab, CHANGE("undo")));
  }
  // add an empty Measurement tab, close it again
  if (want("add")) for (let i = 0; i < RUNS; i++) {
    record("add a Measurement tab", await timed(tab, CHANGE("tab", `{ action: "add", kind: "measurement" }`)));
    const m = await measTabs();
    record("close an empty Measurement tab", await timed(tab, CHANGE("tab", `{ action: "close", tab: ${m.at(-1)} }`)));
  }
  // a chrono value: the first shot row's velocity of the first Measurement tab, nudged up and back
  if (want("chrono")) {
    const [m] = await measTabs();
    await tab.eval(CHANGE("tab", `{ action: "select", tab: ${m} }`) + " return true;");
    // a shot row: its Value is the velocity (a charge row's is the mass; a shot row also has Pressure)
    const cell = await tab.eval(`const rows = GMP.state().tabs.tab.rows;
      const r = rows.find(r => r.editText && "Pressure" in r.editText && /\\d/.test(r.editText.Value ?? ""));
      return r ? { row: r.i, field: "Value", text: r.editText.Value } : { keys: rows.slice(0, 4).map(r => r.editText) };`);
    if (cell.field == null) throw new Error("no velocity cell: " + JSON.stringify(cell));
    const n = parseFloat(cell.text.replace(/,/g, ""));
    for (let i = 0; i < RUNS; i++) {
      for (const v of [n + 3, n]) record("edit a chrono value", await timed(tab, CHANGE("tab", `{ action: "cell", tab: ${m}, row: ${cell.row}, field: ${JSON.stringify(cell.field)}, text: ${JSON.stringify(String(v))} }`)));
    }
    await tab.eval(CHANGE("tab", `{ action: "select", tab: null }`) + " return true;");
  }
  // a load field: the cartridge's overall length, nudged and back
  if (want("field")) {
    const f = await tab.eval(`for (const g of Object.values(GMP.state().grids)) for (const r of g ?? []) for (const f of r.fields ?? [r]) if (f?.key === "caliber.oal") return { key: f.key, text: f.text ?? f.value };
      return null;`);
    const key = f?.key ?? "caliber.oal";
    const text = f?.text ?? await tab.eval(`return JSON.stringify(GMP.state().grids.left).slice(0, 600);`);
    const n = parseFloat(String(text).replace(/,/g, ""));
    if (!Number.isFinite(n)) throw new Error("no OAL: " + text);
    for (let i = 0; i < RUNS; i++)
      for (const v of [n + 0.01, n]) record("edit a load field (OAL)", await timed(tab, CHANGE("field", `{ key: "${key}", text: ${JSON.stringify(String(v))} }`)));
  }

  // the user's gestures, timed from the click / the change event to the first visible change and to the answer shown
  const G = (name, prep, go) => timedGesture(tab, prep, go, name).then(r => record(name, r));
  const appx = `document.querySelector("#appendix")`;
  if (want("g-select")) for (let i = 0; i < RUNS; i++) {
    const [m] = await measTabs();
    await G("g: click a Measurement tab", null, `${appx}.querySelector('.atab[data-id="${m}"]').click();`);
    await G("g: click Results", null, `${appx}.querySelector('[data-key="appendix-results"]').click();`);
  }
  // the user on the tab they close (its ✕), as after looking at it
  const closeLast = name => measTabs().then(m => G(name,
    `const t = ${appx}.querySelector('.atab[data-id="${m.at(-1)}"]');
     if (!t.classList.contains("on")) { t.click(); await GMP.idle(); await new Promise(r => setTimeout(r, 400)); }
     ${appx}.querySelector('.atab[data-id="${m.at(-1)}"] .x').click();
     while (!document.querySelector("dialog.ask[open]")) await new Promise(r => setTimeout(r, 5));
     await new Promise(r => setTimeout(r, 50)); return true;`,
    `document.querySelector("dialog.ask[open] .buttons button.primary").click();`));
  if (want("g-close")) for (let i = 0; i < RUNS; i++) {
    await closeLast("g: Yes in Close Tab? (10 strings)");
    await G("g: click Undo", null, `document.getElementById("undo").click();`);
  }
  if (want("g-add")) for (let i = 0; i < RUNS; i++) {
    const menu = await tab.eval(`await GMP.idle(); const t0 = performance.now(); ${appx}.querySelector(".atab.add").click();
      while (!document.querySelector(".popup [role=menuitem]")) await new Promise(r => setTimeout(r, 1));
      const ms = performance.now() - t0; await new Promise(r => setTimeout(r, 50)); return ms;`);
    record("g: click + (the menu shown)", { done: menu, settled: menu, first: menu, reqs: [], renders: [], longs: [] });
    await G("g: pick Measurement in the + menu", null,
      `const items = [...document.querySelectorAll(".popup [role=menuitem]")], b = items.find(b => /Measurement/i.test(b.textContent));
       if (!b) throw new Error("no Measurement item in the + menu: " + items.map(b => b.textContent).join(" | ")); b.click();`);
    await closeLast("g: Yes in Close Tab? (empty tab)");
  }
  if (want("g-chrono")) {
    const [m] = await measTabs();
    await tab.eval(CHANGE("tab", `{ action: "select", tab: ${m} }`) + " return true;");
    const at = await tab.eval(`const ins = [...document.querySelectorAll("#appendix td input[type=text]")];
      const r = GMP.state().tabs.tab.rows.find(r => r.editText && "Pressure" in r.editText && /\\d/.test(r.editText.Value ?? ""));
      return r ? ins.findIndex(i => i.dataset.orig === r.editText.Value) : -1;`);
    if (at < 0) throw new Error("no velocity box on the page: " + await tab.eval(`return [...document.querySelectorAll("#appendix td input")].slice(0, 12).map(i => i.type + "=" + i.dataset.orig).join(" | ");`));
    const box = `[...document.querySelectorAll("#appendix td input[type=text]")][${at}]`;
    const n = parseFloat((await tab.eval(`return ${box}.dataset.orig;`)).replace(/,/g, ""));
    for (let i = 0; i < RUNS; i++) for (const v of [n + 3, n])
      await G("g: type a chrono value + Tab", `${box}.focus(); return true;`,
        `const b = ${box}; b.value = ${JSON.stringify(String(v))}; b.dispatchEvent(new Event("change", { bubbles: true })); b.blur();`);
    await tab.eval(CHANGE("tab", `{ action: "select", tab: null }`) + " return true;");
  }
  if (want("g-field")) {
    const box = `GMP.visibleKey(document, "caliber.oal")`;
    const n = parseFloat((await tab.eval(`return ${box}.value;`)).replace(/,/g, ""));
    for (let i = 0; i < RUNS; i++) for (const v of [n + 0.01, n])
      await G("g: type OAL + Enter", `${box}.focus(); return true;`,
        `const b = ${box}; b.value = ${JSON.stringify(String(v))}; b.dispatchEvent(new Event("change", { bubbles: true })); b.blur();`);
  }

  // the table
  const rows = [];
  for (const [name, list] of Object.entries(results)) {
    const req = list.map(s => s.reqs.find(r => r.m === "POST" || /\/api\/(open|upload|s\/\{id\}$)/.test(r.u))?.ms ?? NaN);
    const firsts = list.map(s => s.first ?? s.done);
    rows.push({ action: name, n: list.length, done: median(list.map(s => s.done)), settled: median(list.map(s => s.settled)),
      first: list.some(s => "first" in s) ? median(firsts) : null, firstWhat: list.at(-1).firstWhat,
      main: median(req.filter(Number.isFinite)), min: Math.min(...list.map(s => s.done)), max: Math.max(...list.map(s => s.done)),
      follow: list.at(-1).reqs.filter(r => !(r.m === "POST")).map(r => `${r.m} ${r.u.split("?")[0]} ${r.ms}`).slice(0, 6).join("; ") });
  }
  console.log(`CPU throttling ${CPU}x`);
  console.log("action".padEnd(40) + "first".padStart(7) + "done ms".padStart(9) + "  min–max".padEnd(14) + "settled".padStart(9) + "  answer".padStart(9) + "  follow-ups (last run)");
  for (const r of rows) console.log(r.action.padEnd(40) + (r.first == null ? "-" : r.first.toFixed(0)).padStart(7) + r.done.toFixed(0).padStart(9) + `  ${r.min.toFixed(0)}–${r.max.toFixed(0)}`.padEnd(14) + r.settled.toFixed(0).padStart(9) + (Number.isFinite(r.main) ? r.main.toFixed(0) : "-").padStart(9) + "  " + r.follow + (r.firstWhat ? `  [first: ${r.firstWhat}]` : ""));
  // the worker's own timings (GMP_PERF builds): the median per action of each line's total
  if (perfLines.length) {
    console.log("\nworker timings (median ms per action, summed per kind)");
    for (const [name, list] of Object.entries(results)) {
      const kinds = {};
      for (const s of list) {
        const sum = {};
        for (const l of s.worker ?? []) { const k = l.w === "request" ? "req " + l.x.replace(/ \d+$/, "") : l.w; sum[k] = (sum[k] ?? 0) + l.ms; }
        for (const [k, v] of Object.entries(sum)) (kinds[k] ??= []).push(v);
      }
      console.log("  " + name + ": " + Object.entries(kinds).map(([k, v]) => `${k} ${median(v).toFixed(0)}${v.length < list.length ? `(${v.length}/${list.length})` : ""}`).join("; "));
    }
  }
  if (process.env.PERF_OUT) writeFileSync(process.env.PERF_OUT, JSON.stringify({ site, load: LOAD.split("/").pop(), runs: RUNS, rows, samples: results, worker: perfLines }, null, 1));
} catch (e) {
  console.log("FAIL  " + e.message);
  code = 1;
} finally {
  stop();
  server.close();
  rmSync(TMP, { recursive: true, force: true });
}
process.exit(code);
