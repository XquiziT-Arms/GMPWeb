// GMP Web's static build in a browser:  SITE_DIR=<site> node tools/pages/test.mjs
// Serves SITE_DIR at http://127.0.0.1:<first free of 5171-5179>/browser/ (a subfolder, like a project page, and no
// isolation headers: the service worker adds them) and drives headless Chrome over CDP (as tools/sync/smoke.mjs does):
//   - the first visit opens with the database the site ships (a tester's Database folder; persistent storage asked
//     first), never asking for one: its .xml files come, none of its pictures;
//   - the first validation load, picked the way File ▸ Open from this device does, shows its pressure within 1 % of validation/ref;
//     saved into the loads folder, and File ▸ Save a copy to this device gives a copy (and Share…, a wrong file's notice); the site's files have the server's headers,
//     and come with the cache full too (a quota of 1 MB);
//   - the "User verified values" note on that load and on a new load once its three components are picked, off with its
//     Don't show this again, on and off in the View menu;
//   - a save the browser can't store (gmp-worker.js's writes made to fail) shows GMP's notice that it could not be
//     saved, and is stored at the next change once writes work;
//   - after a reload the loads are still in the loads list and the database isn't asked for again, and the tables made
//     of the shipped database's files are kept (IndexedDB "gmp-cache") for the next start;
//   - Extras ▸ Import from your DB.. is gone (no menu item, no import-db tool); a .db stored before it
//     (picked or imported) is moved aside once at the next start, kept as the user folder's "Database imported before
//     0.1.439", with GMP's notice, and the shipped database opens; not again at the start after;
//   - the Propellant database's Picture tab shows a powder's picture, fetched only then (one of the site's pictures);
//   - GMP's start-up questions answered (not again); no menu item, sub-menu item or tool offers plugins, and
//     no datasheet item or button is shown; Save as PDF… opens the browser's print window on the report alone; Help ▸ Check for new version/update… against the site's version.json (served here): the same version
//     says it's up to date, a higher one offers Restart now; a new version deployed (sw.js's stamp changed) leaves the
//     open page on its own version until then, and Restart now starts the page again on the new one, the load still open;
//     with a file of the version before still coming (a slow connection), Restart now starts the page on its own version
//     (not GMP's start failure "updating"), and the next start, once the file has come, is on the newer one; a hard
//     reload (Ctrl+F5) with a newer build deployed starts on that build;
//   - Help ▸ About shows "GMP Web <stamp>" (the running files' build) under GMP's build line; with a newer build in the
//     site's version.json, GMP's "New version … is available!" and Restart now;
//   - the database picker: its projectile rows show their weight; Enter in its search with no row active keeps it open
//     (with rows, and with none);
//   - the caliber list's Org. / Type / Origin filters (the Caliber database, the load's picker) leave the window and the open
//     panel in place when the list gets short, and the database's search works as it is typed;
//   - a restart while the browser can't store what changed (gmp-worker.js's writes made to fail) leaves the page as it
//     is, with GMP's could-not-save notice;
//   - the menus, toolbar and tab menu hold every item of GMP's parity manifest (GMP_PARITY_MANIFEST) that parity/parity-map.json
//     puts on the page, in GMP's order, and none it maps not applicable (skipped without a manifest);
//   - View ▸ Change GUI language… ▸ de, Restart now: the page starts again in German with the load still open, the
//     menus still GMP's, and no English text left (GMP's Strings.resx against gmp.de.locale, and the page's own texts);
//   - a second tab shows the already-open state and doesn't start; its /api requests go to the first tab, and once
//     that one is closed get a 503;
//   - a tab without the service worker shows what it lacks, not a blank page;
//   - no script error, failed request or console error.
// Firefox too (fewer checks; of these, the update check's Restart now onto a new version, the load still open) when PLAYWRIGHT_PACKAGE (a playwright package folder, or the node_modules holding one) is set:
// Playwright's own Firefox with PLAYWRIGHT_BROWSERS_PATH, else the installed one (in a profile of its own). Prints one line per check and exits 1 if any failed.
// Env: SITE_DIR (required), GMP_VALIDATION (default: the GMP copy's validation), CHROME, TEST_TMP (scratch
// folder for profiles and files; default: a new one in the system's temp folder, deleted after), TEST_VERBOSE (print every
// console message, the workers' too), TEST_ONLY (chrome or firefox),
// CDP_PORT (Chrome's debugging port, default 9352), TEST_PORTS (the site's ports to try, comma-separated; default 5171-5179).
// GMP_PARITY_MANIFEST (GMP's parity-manifest.json for the site's GMP; build.sh makes it).
import { spawn } from "node:child_process";
import { createServer } from "node:http";
import { existsSync, mkdtempSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, extname, join, normalize, resolve } from "node:path";
import { createRequire } from "node:module";

const repo = resolve(new URL("../..", import.meta.url).pathname);
const SITE = process.env.SITE_DIR;
if (!SITE || !existsSync(join(SITE, "index.html"))) { console.log("FAIL  SITE_DIR must be a built site (index.html in it)"); process.exit(1); }
const VALIDATION = process.env.GMP_VALIDATION || join(repo, "dist/gmp-src", readFileSync(join(repo, "sync/gmp-version"), "utf8").trim(), "validation");
const LOAD = "000 6.5 CM 144 H4350";
const CHROME = process.env.CHROME || "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
const CDP_PORT = +(process.env.CDP_PORT || 9352);
const PORTS = (process.env.TEST_PORTS || "5171,5172,5173,5174,5175,5176,5177,5178,5179").split(",").map(Number);
const ownTmp = !process.env.TEST_TMP;
const TMP = process.env.TEST_TMP ? resolve(process.env.TEST_TMP) : mkdtempSync(join(tmpdir(), "gmpweb-pages-test-"));
mkdirSync(TMP, { recursive: true });

const sleep = ms => new Promise(r => setTimeout(r, ms));
let failed = 0;
const ok = msg => console.log("ok    " + msg);
const bad = msg => { failed++; console.log("FAIL  " + msg); };
const check = (cond, msg, why = "") => cond ? ok(msg) : bad(msg + (why ? ": " + why : ""));

// the site's build stamp (build.sh): version.json's "build", sw.js's VERSION (its cache, "gmp-<stamp>"), index.html's ?v=
// and its <meta name="gmp-web-build"> (Help ▸ About)
const STAMP = (() => { try { return JSON.parse(readFileSync(join(SITE, "version.json"), "utf8")).build; } catch { return undefined; } })();
{
  const sw = readFileSync(join(SITE, "sw.js"), "utf8").match(/^const VERSION = "([^"]*)";/m)?.[1];
  const html = readFileSync(join(SITE, "index.html"), "utf8");
  const v = [...new Set([...html.matchAll(/\?v=([^"'&]*)/g)].map(m => m[1]))], meta = html.match(/<meta name="gmp-web-build" content="([^"]*)">/)?.[1];
  if (!STAMP || sw !== STAMP || v.length !== 1 || v[0] !== STAMP || meta !== STAMP) { console.log(`FAIL  the site's stamp: version.json ${STAMP}, sw.js ${sw}, index.html ?v= ${v.join(" ")}, meta ${meta}`); process.exit(1); }
  ok(`the site's stamp ${STAMP}: version.json, sw.js, index.html's ?v= and its gmp-web-build meta`);
}
// the stamp of a newer version's build (its own version first, as build.sh writes it)
const stampOf = (running, version) => STAMP.startsWith(running + "-") ? version + STAMP.slice(running.length) : null;

// "3948 bar", "57,260 psi" → bar (smoke.mjs)
const toBar = { bar: 1, psi: 0.0689475729, MPa: 10, kPa: 0.01, "kg/cm²": 0.980665, atm: 1.01325 };
function bar(text) {
  const m = /^\s*(-?[\d,]*\.?\d+)\s*(\S+)/.exec(text ?? "");
  return m && m[2] in toBar ? parseFloat(m[1].replace(/,/g, "")) * toBar[m[2]] : NaN;
}
const ref = JSON.parse(readFileSync(join(VALIDATION, "ref", LOAD + ".json"), "utf8")).summary;
const loadFile = join(VALIDATION, "loads", LOAD + ".grtload");

// the site's pictures (Database/files.json, build.sh)
const PICTURES = Object.keys(JSON.parse(readFileSync(join(SITE, "Database", "files.json"), "utf8")).pictures);
const pictureRequests = () => served.filter(p => p.startsWith("Database/pictures/"));

// ---------- the site ----------
const types = { ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".mjs": "text/javascript", ".css": "text/css", ".json": "application/json",
  ".wasm": "application/wasm", ".png": "image/png", ".ico": "image/x-icon", ".svg": "image/svg+xml", ".dat": "application/octet-stream", ".dll": "application/octet-stream", ".pdb": "application/octet-stream",
  ".xml": "application/xml", ".jpg": "image/jpeg" };
const served = [], misses = [];
// the update check's version.json (the build writes {"version": ..., "build": ...}; null: the site's; siteBuild: its "build",
// none when null) and a deploy (sw.js with this stamp)
let siteVersion = null, siteBuild = null, deployed = null;
// a file that takes longer than boot.js's wait for a newer version (LIMIT, 15 s) to come
const SLOW = "slow-file", SLOW_MS = 25000;
const server = createServer((req, res) => {
  const url = new URL(req.url, "http://x");
  let path = decodeURIComponent(url.pathname);
  const fail = code => { misses.push(`${code} ${req.method} ${url.pathname}`); res.writeHead(code).end(); };
  if (!path.startsWith("/browser/")) return fail(404);
  if (/\/api\//.test(path)) return fail(410);   // /api goes to the page's runtime, never to the site
  path = path.slice("/browser/".length) || "index.html";
  if (path === SLOW) { served.push(path); return void setTimeout(() => res.writeHead(200, { "Content-Type": "text/plain" }).end("slow"), SLOW_MS); }
  if (path.endsWith("/")) path += "index.html";
  if (path === "version.json" && siteVersion != null) {
    served.push(path);
    res.writeHead(200, { "Content-Type": types[".json"], "Cache-Control": "no-cache" });
    return res.end(JSON.stringify(siteBuild != null ? { version: siteVersion, build: siteBuild } : { version: siteVersion }));
  }
  const file = normalize(join(SITE, path));
  if (!file.startsWith(normalize(SITE)) || !existsSync(file) || !statSync(file).isFile()) return fail(404);
  if (path === "sw.js" && deployed != null) {
    served.push(path);
    res.writeHead(200, { "Content-Type": types[".js"], "Cache-Control": "no-cache" });
    return res.end(readFileSync(file, "utf8").replace(/^const VERSION = "[^"]*";/m, `const VERSION = ${JSON.stringify(deployed)};`));
  }
  served.push(path);
  res.writeHead(200, { "Content-Type": types[extname(file)] ?? "application/octet-stream", "Cache-Control": "no-cache" });
  res.end(readFileSync(file));
});
let port;
for (const p of PORTS) {
  if (await new Promise(r => { server.once("error", () => r(false)); server.listen(p, "127.0.0.1", () => r(true)); })) { port = p; break; }
}
if (!port) { console.log(`FAIL  no free port in ${PORTS.join(", ")}`); process.exit(1); }
const SITE_URL = `http://127.0.0.1:${port}/browser/`;
console.log(`site  ${SITE_URL} (${SITE})`);

// ---------- Chrome over CDP ----------
class Tab {
  constructor(ws, name) {
    this.ws = ws; this.name = name; this.id = 0; this.pending = new Map(); this.errors = []; this.events = []; this.workers = new Map();
    ws.onmessage = e => {
      const m = JSON.parse(e.data);
      if (m.id && this.pending.has(m.id)) { this.pending.get(m.id)(m); this.pending.delete(m.id); return; }
      const p = m.params;
      // the page's workers (gmp-worker.js, the runtime's threads, the service worker): their errors count too
      if (m.method === "Target.detachedFromTarget") return this.workers.delete(p.sessionId);
      if (m.method === "Target.attachedToTarget") {
        this.workers.set(p.sessionId, p.targetInfo.url);
        if (process.env.TEST_VERBOSE) console.log(`      [${this.name}] attached ${p.targetInfo.type} ${p.targetInfo.url}`);
        for (const [method, params] of [["Runtime.enable"], ["Target.setAutoAttach", { autoAttach: true, waitForDebuggerOnStart: false, flatten: true }], ["Runtime.runIfWaitingForDebugger"]])
          this.ws.send(JSON.stringify({ id: ++this.id, sessionId: p.sessionId, method, params }));
        return;
      }
      if (process.env.TEST_VERBOSE && m.method === "Runtime.consoleAPICalled") console.log(`      [${this.name}${m.sessionId ? " worker" : ""}] ${p.type}: ${p.args.map(a => a.value ?? a.description).join(" ").slice(0, 400)}`);
      if (m.method === "Runtime.exceptionThrown") this.errors.push("script error: " + (p.exceptionDetails.exception?.description ?? p.exceptionDetails.text).slice(0, 300));
      if (m.method === "Runtime.consoleAPICalled" && p.type === "error") this.errors.push("console error: " + p.args.map(a => a.value ?? a.description).join(" ").slice(0, 300));
      if (m.method === "Log.entryAdded" && p.entry.level === "error") this.errors.push("log: " + p.entry.text.slice(0, 200) + " " + (p.entry.url ?? ""));
      if (m.method === "Network.loadingFailed" && !p.canceled) this.errors.push(`failed request: ${p.errorText} ${this.requests?.get(p.requestId) ?? ""}`);
      if (m.method === "Network.requestWillBeSent") (this.requests ??= new Map()).set(p.requestId, p.request.url);
      if (m.method === "Network.responseReceived" && p.response.status >= 400) this.errors.push(`failed request: ${p.response.status} ${p.response.url}`);
      this.events.push(m);
    };
  }
  static async open(url = "about:blank", name = "tab") {
    const t = await (await fetch(`http://127.0.0.1:${CDP_PORT}/json/new?${encodeURI(url)}`, { method: "PUT" })).json();
    const ws = new WebSocket(t.webSocketDebuggerUrl);
    await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
    const tab = new Tab(ws, name);
    tab.targetId = t.id;
    for (const d of ["Page", "Runtime", "Log", "Network", "DOM"]) await tab.send(d + ".enable");
    await tab.send("Target.setAutoAttach", { autoAttach: true, waitForDebuggerOnStart: false, flatten: true });
    return tab;
  }
  send(method, params = {}, sessionId) { return new Promise(r => { const i = ++this.id; this.pending.set(i, r); this.ws.send(JSON.stringify({ id: i, sessionId, method, params })); }); }
  // a script in the page's gmp-worker.js (the last one started)
  async inWorker(js) {
    const sid = [...this.workers].filter(([, url]) => /gmp-worker\.js/.test(url)).at(-1)?.[0];
    if (!sid) throw new Error("no gmp-worker.js");
    const r = await this.send("Runtime.evaluate", { expression: js, returnByValue: true }, sid);
    if (r.result?.exceptionDetails) throw new Error(r.result.exceptionDetails.text);
    return r.result?.result?.value;
  }
  async eval(js) {
    const r = await this.send("Runtime.evaluate", { expression: `(async () => { ${js} })()`, awaitPromise: true, returnByValue: true, userGesture: true, timeout: 60000 });
    if (r.result?.exceptionDetails) throw new Error((r.result.exceptionDetails.exception?.description ?? r.result.exceptionDetails.text).slice(0, 300));
    return r.result?.result?.value;
  }
  async until(js, seconds, what) {
    const end = Date.now() + seconds * 1000;
    while (Date.now() < end) { try { const v = await this.eval(js); if (v) return v; } catch { } await sleep(200); }
    throw new Error(`${what}: not within ${seconds} s`);
  }
  // the boot box's state and text, for a failure's message
  boot() { return this.eval(`const b = document.getElementById("gmp-boot"); return b ? b.dataset.boot + " " + JSON.stringify(b.innerText.slice(0, 300)) : null;`).catch(() => null); }
  async setFile(selector, path) {
    const doc = await this.send("DOM.getDocument", { depth: 0 });
    const q = await this.send("DOM.querySelector", { nodeId: doc.result.root.nodeId, selector });
    if (!q.result?.nodeId) throw new Error("no " + selector);
    const r = await this.send("DOM.setFileInputFiles", { nodeId: q.result.nodeId, files: [path] });
    if (r.error) throw new Error(r.error.message);
  }
  async goto(url) { await this.send("Page.navigate", { url }); }
  // the file for the next file dialog (a script's input.click(), as GMP's tool dialogs do)
  async nextFile(path) {
    await this.send("Page.setInterceptFileChooserDialog", { enabled: true });
    const n = this.events.length;
    return async () => {
      const end = Date.now() + 10000;
      let ev;
      while (!(ev = this.events.slice(n).find(m => m.method === "Page.fileChooserOpened")) && Date.now() < end) await sleep(100);
      await this.send("Page.setInterceptFileChooserDialog", { enabled: false });
      if (!ev) throw new Error("no file dialog");
      const r = await this.send("DOM.setFileInputFiles", { backendNodeId: ev.params.backendNodeId, files: [path] });
      if (r.error) throw new Error(r.error.message);
    };
  }
  // the browser's storage quota for the site (null: the real one again)
  quota(bytes) { return this.send("Storage.overrideQuotaForOrigin", { origin: new URL(SITE_URL).origin, ...(bytes == null ? {} : { quotaSize: bytes }) }); }
  close() { this.ws.close(); return fetch(`http://127.0.0.1:${CDP_PORT}/json/close/${this.targetId}`).catch(() => { }); }
}

// counts navigator.storage.persist() calls (Review focus 1)
const COUNT_PERSIST = `(() => { const s = navigator.storage; if (!s?.persist) return; const p = s.persist.bind(s);
  s.persist = () => { window.__persistAsked = (window.__persistAsked || 0) + 1; return p(); }; })();`;
// in a tab: every language's text of a boot-strings.json key (the browser's language picks one of them)
const TEXTS = key => `Object.values(await (await fetch("boot-strings.json")).json()).map(l => l[${JSON.stringify(key)}]).filter(Boolean)`;
// GMP's start-up questions: the arrangement (Don't show this again, Skip), then automatic update checks (Do not show
// this anymore, No)
async function startQuestions(tab) {
  await tab.until(`const arr = document.querySelector("dialog.arrangement[open]");
    if (arr) { arr.querySelector("footer input[type=checkbox]").checked = true; arr.querySelector("footer button").click(); return false; }
    const d = [...document.querySelectorAll("dialog.ask[open]")].find(d => d.querySelector("input[type=checkbox]"));
    if (!d) return false; d.querySelector("input[type=checkbox]").checked = true; [...d.querySelectorAll(".buttons button")].at(-1).click(); return true;`, 60, "GMP's start-up update question");
  await tab.until(`return !document.querySelector("dialog[open]");`, 10, "the question closed").catch(async e => {
    throw new Error(e.message + ": " + await tab.eval(`return [...document.querySelectorAll("dialog[open]")].map(d => d.outerHTML.slice(0, 200)).join(" | ");`)); });
}
// a menu item, clicked down from the menu bar (a label ending in ":" is the start of one: "de:")
const MENU = (...path) => `const path = ${JSON.stringify(path)};
  document.body.click();
  document.querySelector('#menus > button[data-menu="' + path[0] + '"]').click();
  let p = document.querySelector(".popup:not(.sub)");
  for (const [i, label] of path.slice(1).entries()) {
    const b = [...p.querySelectorAll(":scope > button")].find(b => { const t = b.querySelector(".text").textContent; return label.endsWith(":") ? t.startsWith(label) : t === label; });
    if (!b) throw new Error("no menu item " + label + " in " + path.slice(0, i + 1).join(" > ") + ": " + [...p.querySelectorAll(":scope > button .text")].map(t => t.textContent).join(", "));
    if (b.disabled) throw new Error(label + " is disabled");
    b.click();
    if (i < path.length - 2) p = p.querySelector(":scope > .popup.sub");
  }
  return true;`;
// every menu's items shown, down every sub-menu (opened: they are made on opening), and every shown button's tip
const MENU_LABELS = `const all = [];
  const walk = p => { for (const b of p.querySelectorAll(":scope > button")) {
    all.push(b.querySelector(".text")?.textContent ?? "");
    if (b.getAttribute("aria-haspopup") && !b.disabled) { b.click(); const s = p.querySelector(":scope > .popup.sub"); if (s) walk(s); }
  } };
  for (const b of document.querySelectorAll("#menus > button[data-menu]")) {
    document.body.click(); b.click();
    all.push(b.textContent);
    walk(document.querySelector(".popup:not(.sub)"));
  }
  document.body.click();
  return [...all, ...[...document.querySelectorAll("button[title]")].filter(b => !b.hidden).map(b => b.title)];`;
// the open ask dialog (GMP's PromptWindow, or the update window): its text and buttons
const ASKED = `const d = [...document.querySelectorAll("dialog.ask[open]")].pop();
  return d ? { text: d.innerText, heading: d.querySelector(".heading")?.textContent ?? null, buttons: [...d.querySelectorAll(".buttons button")].map(b => b.textContent) } : null;`;
// the open loads' tabs (their file names; * the one shown)
const TABS = `return [...document.querySelectorAll("#tabs .tab[data-id]")].map(t => (t.classList.contains("on") ? "*" : "") + (t.title || t.textContent));`;
const PRESS = label => `[...document.querySelectorAll("dialog.ask[open] .buttons button")].find(b => b.textContent === ${JSON.stringify(label)}).click(); return true;`;
// GMP's German texts by our key (Update_Title is GMP_Update.kTitle in its .locale)
const german = readFileSync(join(VALIDATION, "..", "src/Grt.App/Translations/gmp.de.locale"), "utf8");
const xml = t => t.replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&amp;/g, "&");
// a .locale value is URL-encoded on top ("95%25" is "95%"), as GMP reads it (Uri.UnescapeDataString)
const unescape = t => { try { return decodeURIComponent(t); } catch { return t; } };
// Field_Measure_Tip is GMP_Field.kMeasure_Tip: the group up to the first "_", the rest the key
const de = key => { const i = key.indexOf("_"), m = new RegExp(`name="GMP_${key.slice(0, i)}\\.k${key.slice(i + 1)}" value="([^"]*)"`).exec(german); return m && unescape(xml(m[1])); };
// GMP's English texts (Strings.resx) by key
const english = new Map([...readFileSync(join(VALIDATION, "..", "src/Grt.App/Strings.resx"), "utf8")
  .matchAll(/<data name="([^"]+)"[^>]*>\s*<value>([^<]*)<\/value>/g)].map(m => [m[1], xml(m[2])]));
// a text as a menu shows it: the access-key mark gone ("E_xtras" is "Extras", "__" a "_")
const shown = t => t?.replace(/__|_/g, m => m === "__" ? "_" : "");

// GMP's parity manifest (GMP's tools/parity/parity-manifest.py; build.sh makes it from the GMP copy) and GMP Web's map
// (parity/parity-map.json): what the page's menus, toolbar and tab menu must hold
const MANIFEST = (() => { const f = process.env.GMP_PARITY_MANIFEST; return f && existsSync(f) ? JSON.parse(readFileSync(f, "utf8")).entries : null; })();
const PARITY = JSON.parse(readFileSync(join(repo, "parity/parity-map.json"), "utf8")).map;
// the static build leaves these out: the datasheet's download can't come cross-origin (checked above), and GMP itself
// hides Help ▸ Documentation (PDF)… without a doku/pdf folder, which the site doesn't have; Show project on disk… and
// the tab's Show file in its folder are hidden without a loads folder (the browser has none: info.loadsFolderMenu)
const STATIC_OUT = new Set(["Cmd_ShowDatasheet", "Cmd_DocumentationPdf", "Cmd_ShowProjectOnDisk", "Cmd_ShowFileOnDisk"]);
// every menu's items (down every sub-menu), the toolbar's buttons and the tab menu's items, by GMP's key (data-text)
// with their text: { "Menu_View": [[key, text], …], "Menu_View/Menu_ResultsDiagram": […], toolbar: […], tab: […] }; the
// sub-menus shown but off (closed: GMP's Extras ▸ BNP1 heat loss outside BNP1 mode), as { "Menu_Extras/Menu_Bnp1HeatLoss": true };
// and every title, aria-label and placeholder shown
const PAGE_ITEMS = `const out = { offSubs: {} };
  const walk = (p, path) => { const list = out[path] = [];
    for (const b of p.querySelectorAll(":scope > button")) {
      if (b.hidden) continue;
      const key = b.dataset.text ?? null, text = b.querySelector(".text")?.textContent ?? "";
      list.push([key, text]);
      if (b.getAttribute("aria-haspopup") && b.disabled) out.offSubs[path + "/" + (key ?? text)] = true;
      if (b.getAttribute("aria-haspopup") && !b.disabled) { b.click(); const s = p.querySelector(":scope > .popup.sub"); if (s) walk(s, path + "/" + (key ?? text)); }
    } };
  for (const b of document.querySelectorAll("#menus > button[data-menu]")) {
    document.body.click(); b.click();
    walk(document.querySelector(".popup:not(.sub)"), b.dataset.menu);
  }
  document.body.click();
  out.toolbar = [...document.querySelectorAll("#toolbar > button")].filter(b => !b.hidden && b.dataset.text).map(b => [b.dataset.text, b.title]);
  const tab = document.querySelector("#tabs .tab[data-id]");
  if (tab) {
    const r = tab.getBoundingClientRect();
    tab.dispatchEvent(new MouseEvent("contextmenu", { bubbles: true, cancelable: true, clientX: r.left + 4, clientY: r.bottom }));
    out.tab = [...document.querySelectorAll(".popup:not(.sub) > button")].map(b => [b.dataset.text ?? null, b.querySelector(".text")?.textContent ?? ""]);
    document.body.click();
  }
  const seen = e => e.getClientRects().length > 0 && !e.closest("[hidden]");
  // a tip that repeats what its control shows (a long name cut short) is the load's data, not a label
  out.attrs = [...document.querySelectorAll("[title], [aria-label], [placeholder]")].filter(seen)
    .flatMap(e => ["title", "aria-label", "placeholder"].map(a => e.getAttribute(a))
      .filter(t => t && t !== e.value && t !== e.textContent.trim() && t !== e.querySelector("option:checked")?.textContent));
  out.lines = document.body.innerText.split(/[\\n\\t]/).map(t => t.trim()).filter(Boolean);
  return out;`;
// the manifest's menu, toolbar and tab entries that the map puts on the page (menu:<where>/<key>), by where, in GMP's
// order where the map keeps GMP's place ("at"); and the ones mapped na: or marked desktopOnly in GMP's MenuModel (not
// applicable: must not be shown)
function wanted() {
  const want = {}, na = [];
  for (const e of MANIFEST.filter(e => ["menu", "toolbar", "tab"].includes(e.kind))) {
    const t = PARITY[e.id] ?? "";
    if ((t.startsWith("na:") || e.desktopOnly) && e.key) na.push(e);
    if (!t.startsWith("menu:") || STATIC_OUT.has(e.key)) continue;
    const parts = t.slice(5).split("/");
    if (parts.length < 2) continue;   // a menu header: its button (the menu walk opens each)
    const where = parts.slice(0, -1).join("/"), key = parts.at(-1);
    // GMP's place counts when the item stays in its own menu (Menu_View/X at Menu_View/X); else only that it is there
    const own = e.kind !== "menu" || e.path.join("/") === t.slice(5);
    (want[where] ??= []).push({ id: e.id, key, at: own && e.at != null ? e.at : null });
  }
  return { want, na };
}
// the page's items against the manifest: each one there, in GMP's order; none mapped na: shown
function checkItems(items, tag) {
  if (!MANIFEST) { console.log(`skip  ${tag}: the menus, toolbar and tab menu against GMP's parity manifest (no GMP_PARITY_MANIFEST)`); return; }
  const { want, na } = wanted(), missing = [], order = [];
  let n = 0;
  for (const [where, list] of Object.entries(want)) {
    // a sub-menu shown but off can't be opened: its items are checked by the server's tests (Golden HeatLossTests)
    if (items.offSubs?.[where]) continue;
    const keys = (items[where] ?? []).map(i => i[0]);
    for (const w of list) { n++; if (!keys.includes(w.key)) missing.push(`${w.id} (${where}/${w.key})`); }
    const placed = list.filter(w => w.at != null && keys.includes(w.key)).sort((a, b) => a.at - b.at).map(w => w.key);
    const got = keys.filter(k => placed.includes(k));
    if (JSON.stringify(got) !== JSON.stringify(placed)) order.push(`${where}: GMP's ${placed.join(", ")}; the page's ${got.join(", ")}`);
  }
  const shownNa = na.filter(e => Object.entries(items).some(([w, l]) => Array.isArray(l) && l.some(i => i[0] === e.key) &&
    // a menu item in its own menu; a toolbar or tab-menu item in the toolbar or tab menu (GMP's Extras ▸ BNP1 model is there
    // while its toolbar button is not)
    w === (e.kind === "menu" ? e.path.slice(0, -1).join("/") : e.kind)));
  check(missing.length === 0, `${tag}: the menus, toolbar and tab menu hold GMP's ${n} items the parity map puts there (${Object.keys(want).length} menus)`, missing.join("; "));
  check(order.length === 0, `${tag}: their items in GMP's order`, order.join(" | "));
  check(shownNa.length === 0, `${tag}: none of the ${na.length} items mapped not applicable is shown`, shownNa.map(e => e.id).join(", "));
}
// No English left with the GUI language German (en: the page's items in English, before the switch; de: after):
//  - a menu, toolbar or tab item with GMP's key shows its German text (gmp.de.locale) where that differs from English;
//  - an item of the page alone (no key), a tip, a label or a placeholder isn't the same as in English, but for names
//    (languages, loads, files), numbers and units, and the texts German writes the same;
//  - no line of the page is one of GMP's English texts whose German differs.
// The English is GMP's Strings.resx and the page's own texts in English; GERMAN_SAME are the ones German keeps.
const GERMAN_SAME = new Set(["GMP", "GMP Web", "Gordon's Reloading Tool"]);
// English the page has today (found by this check, left for a fix with GMP's own texts; a new one fails):
// drawing.js's measurement table's header (GMP has Appendix_* for those). The landmarks, splitters, units button, field
// folds and "Add a tab" have their GMP Web texts.
const KNOWN_ENGLISH = new Set(["Property", "Value", "Pressure", "Note"]);
function germanCheck(en, de_) {
  const left = [];
  const differs = key => { const e = english.get(key), d = de(key); return e != null && d != null && shown(d) !== shown(e); };
  // GMP's texts German writes as English does ("G1 BC", "Optimal Barrel Time (OBT)")
  const sameInGerman = new Set([...english].filter(([k, v]) => de(k) != null && shown(de(k)) === shown(v)).map(([, v]) => shown(v)));
  for (const [where, list] of Object.entries(de_)) {
    if (!Array.isArray(list) || where === "attrs" || where === "lines") continue;
    for (const [key, text] of list) {
      if (key && differs(key) && !text.startsWith(shown(de(key)))) left.push(`${where}/${key}: "${text}" (German "${shown(de(key))}")`);
    }
  }
  const name = t => /^[a-z]{2,3}(-[A-Za-z0-9]+)?:\s/.test(t) || /\.(grtload|grtproj|db|pdf|csv)\b/i.test(t) || /\d/.test(t) && /^[\d\s.,:%°+\-–×/()]*[a-zA-Zµ²³/]{0,6}[\d\s.,%°()]*$/.test(t)
    || GERMAN_SAME.has(t) || sameInGerman.has(t) || KNOWN_ENGLISH.has(t) || /^\d{3} /.test(t);
  const enOnly = new Set([...Object.entries(en).filter(([w]) => w !== "lines" && w !== "attrs" && w !== "offSubs").flatMap(([, l]) => l.filter(i => !i[0]).map(i => i[1])), ...en.attrs]);
  const same = [...new Set([...Object.entries(de_).filter(([w]) => w !== "lines" && w !== "attrs" && w !== "offSubs").flatMap(([, l]) => l.filter(i => !i[0]).map(i => i[1])), ...de_.attrs])]
    .filter(t => enOnly.has(t) && !name(t));
  left.push(...same.map(t => `"${t}" (the same as in English)`));
  const englishTexts = new Map([...english].filter(([k]) => differs(k)).map(([k, v]) => [shown(v), k]));
  left.push(...[...new Set(de_.lines)].filter(t => englishTexts.has(t) && !name(t)).map(t => `"${t}" (GMP's English ${englishTexts.get(t)})`));
  check(left.length === 0, `chrome: no English text on the page in German (${Object.values(de_).filter(Array.isArray).flat().length} items, tips and lines)`, left.join("; "));
}

// IndexedDB writes failing as a full storage's do (on), or working again (off): in the page or in gmp-worker.js
const FAIL_WRITES = on => `(() => { const s = IDBObjectStore.prototype; if (!s.__put) { s.__put = s.put; s.put = function (...a) {
  if (self.__failWrites) throw new DOMException("Quota exceeded.", "QuotaExceededError"); return s.__put.apply(this, a); }; }
  self.__failWrites = ${on}; return true; })()`;
// GMP's move-aside in the browser: the stored records named "<user folder>/Database imported before 0.1.439…/GordonsReloadingTool.db"
const ASIDE = `return (await gmpStore.all()).filter(r => /\\/Database imported before 0\\.1\\.439[^/]*\\/GordonsReloadingTool\\.db$/.test(r.path)).map(r => ({ path: r.path, size: r.bytes.byteLength }));`;
const STATE = `const s = window.GMP?.state?.(); const p = s?.results?.headline?.find(h => h.kind === "Pressure")?.value; return p ? { id: s.id, p } : null;`;

let enItems = null;   // the page's items in English (PAGE_ITEMS), for the German check
async function chrome() {
  const profile = join(TMP, "chrome-profile"), downloads = join(TMP, "downloads");
  for (const d of [profile, downloads]) rmSync(d, { recursive: true, force: true });
  mkdirSync(downloads, { recursive: true });
  const proc = spawn(CHROME, ["--headless=new", `--remote-debugging-port=${CDP_PORT}`, "--remote-debugging-address=127.0.0.1", "--window-size=1400,1000",
    "--no-first-run", "--no-default-browser-check", `--user-data-dir=${profile}`, "about:blank"], { stdio: "ignore" });
  proc.on("error", e => bad("Chrome didn't start: " + e.message));
  // a hung run must not leave a hidden Chrome behind (one spun a core for 45 hours)
  const stopChrome = () => { try { proc.kill("SIGKILL"); } catch { } };
  process.once("exit", stopChrome);
  const watchdog = setTimeout(() => { bad("chrome: the run took over 30 minutes; Chrome stopped"); stopChrome(); process.exit(1); }, 30 * 60e3);
  const tabs = [];
  try {
    let up = false;
    for (let i = 0; i < 80 && !up; i++) { try { await (await fetch(`http://127.0.0.1:${CDP_PORT}/json/version`)).json(); up = true; } catch { await sleep(250); } }
    if (!up) throw new Error("no Chrome to drive");
    const tab = await Tab.open("about:blank", "first");
    tabs.push(tab);
    await tab.send("Page.addScriptToEvaluateOnNewDocument", { source: COUNT_PERSIST });
    await tab.send("Page.setDownloadBehavior", { behavior: "allow", downloadPath: downloads });

    // first visit: the service worker, the reload into it, GMP with the shipped database (no pick)
    let t0 = Date.now();
    await tab.goto(SITE_URL);
    try { await tab.until(`return window.GMP?.info?.()?.dbAvailable === true;`, 180, "GMP started with the shipped database"); }
    catch (e) { throw new Error(`${e.message}; state ${await tab.boot()}`); }
    const firstMs = Date.now() - t0;
    ok(`chrome: the first visit opens with the database the site ships (${firstMs} ms; runtime start to answer ${await tab.eval("return __gmpBoot.startMs;")} ms)`);
    check(!(await tab.eval(`return __gmpBoot.states;`)).includes("pick") && !(await tab.eval(`return await gmpStore.hasDb();`)),
      "chrome: no database asked for, none stored");
    check(await tab.eval(`return window.__persistAsked > 0;`), "chrome: persistent storage asked (navigator.storage.persist)");
    check(await tab.eval(`return crossOriginIsolated;`), "chrome: the page is cross-origin isolated");
    {
      const xml = [...new Set(served.filter(p => /^Database\/[^/]+\.xml$/.test(p)))];
      check(xml.includes("Database/propellant.xml") && xml.length >= 4 && pictureRequests().length === 0,
        `chrome: the shipped database's .xml files came (${xml.length}), none of its ${PICTURES.length} pictures`, JSON.stringify([xml, pictureRequests().slice(0, 5)]));
    }

    // the load, picked as File ▸ Open from this device does
    await tab.setFile("#upload", loadFile);
    const st = await tab.until(STATE, 60, "the uploaded load's results");
    const off = Math.abs(bar(st.p) - bar(ref.MaxPressure)) / bar(ref.MaxPressure);
    check(off <= 0.01, `chrome: ${LOAD}: maximum pressure ${st.p} against ${ref.MaxPressure} (${(off * 100).toFixed(2)} %)`);
    const shown = await tab.eval(`return document.body.innerText;`);
    check(shown.includes(st.p.split(" ")[0]), `chrome: the page shows ${st.p}`);

    // GMP's "User verified values" note: on the opened load; on a new load once its caliber, projectile and powder
    // are picked; its Don't show this again and View ▸ Explain the "user verified" boxes are one switch
    const NOTE = `[...document.querySelectorAll("dialog.ask[open]")].find(d => d.querySelector("header strong")?.textContent === "User verified values")`;
    const noteText = what => tab.until(`return ${NOTE}?.innerText ?? null;`, 30, "the user verified note " + what);
    const closeNote = async tick => {
      await tab.eval(`const d = ${NOTE}; d.querySelector("input[type=checkbox]").checked = ${tick}; d.querySelector(".buttons button").click(); return true;`);
      await tab.until(`return !${NOTE};`, 10, "the user verified note closed");
    };
    const EXPLAIN = 'Explain the "user verified" boxes';
    const explainOn = () => tab.eval(`document.body.click(); document.querySelector('#menus > button[data-menu="Menu_View"]').click();
      const b = [...document.querySelectorAll(".popup:not(.sub) > button")].find(b => b.querySelector(".text").textContent === ${JSON.stringify(EXPLAIN)});
      const on = b?.getAttribute("aria-checked"); document.body.click(); return on;`);
    const firstId = await tab.eval(`return GMP.state().id;`);
    try {
      const opened = await noteText("on the opened load");
      check(opened.includes("some values are not user verified yet") && opened.includes("Why it matters") && opened.includes("Don't show this again"),
        "chrome: an opened load explains its values not user verified yet", opened);
      await closeNote(false);

      await tab.eval(MENU("Menu_File", "New"));
      await tab.until(`const s = GMP.state(); return s && s.id !== ${JSON.stringify(firstId)};`, 30, "the new load");
      const early = [];
      for (const group of ["caliber", "projectile", "propellant"]) {
        if (await tab.eval(`return !!${NOTE};`)) early.push("before " + group);
        await tab.eval(`const id = GMP.state().id, d = await GMP.call("GET", "/api/s/" + id + "/db/${group}?q=&all=false&current=false");
          await GMP.change("pick", { index: 0, useStored: false, token: d.token }); return true;`);
        await sleep(300);
      }
      const picked = await noteText("on the new load");
      check(early.length === 0 && picked.includes("come with default values from the database"),
        "chrome: a new load explains its default values once caliber, projectile and powder are picked", early.join(", ") + " " + picked);
      await closeNote(true);
      await tab.until(`return GMP.info().verifyNotice === false;`, 10, "Don't show this again stored");
      check(await explainOn() === "false", "chrome: Don't show this again takes the tick off View's " + EXPLAIN);
      // the new load closed again, not saved
      await tab.eval(`document.querySelector("#tabs .tab.on .x").click(); return true;`);
      const asked = await tab.until(ASKED, 10, "the question on closing the new load");
      await tab.eval(PRESS(asked.buttons[1]));
      await tab.until(`return GMP.state()?.id === ${JSON.stringify(firstId)};`, 30, "the first load on top again");

      await tab.eval(MENU("Menu_View", EXPLAIN));
      await tab.until(`return GMP.info().verifyNotice !== false;`, 10, "the note on again");
      check(await explainOn() === "true", `chrome: View's ${EXPLAIN} turns the note on again`);
      await tab.eval(MENU("Menu_View", EXPLAIN));
      await tab.until(`return GMP.info().verifyNotice === false;`, 10, "the note off again");
    } catch (e) { bad(`chrome: the user verified note: ${e.message}`); }

    // GUI 200 % (View's GMP text size) reflows the grids as GMP's larger text does: fewer columns, no label cut short
    const LAYOUT = `const labels = [...document.querySelectorAll("#main .row .label")].filter(l => l.offsetParent);
      return { cols: getComputedStyle(document.getElementById("main")).gridTemplateColumns.split(" ").filter(c => parseFloat(c) > 40).length,
        cut: labels.filter(l => l.scrollWidth > l.clientWidth + 1).length, wide: document.documentElement.scrollWidth > innerWidth };`;
    const at1 = await tab.eval(LAYOUT);
    await tab.eval(`GMP.setSizes({ gui: 2 }); return true;`);
    await sleep(1500);
    const at2 = await tab.eval(LAYOUT);
    await tab.eval(`GMP.setSizes({ gui: 1 }); return true;`);
    check(at2.cols < at1.cols && at2.cut === 0 && !at2.wide, `chrome: GUI 200 % reflows the grids (${at1.cols} columns at 100 %, ${at2.cols} at 200 %, ${at2.cut} labels cut short)`, JSON.stringify([at1, at2]));

    // instant feedback (GMP.change): the page answers an action at once, before the worker's answer: a tab added through "+"
    // shows in the strip selected, the ✕'s Yes takes it out, an edited field dims the results under the spinner with the busy
    // cursor; an answer that is an error drops the guess and the strip is drawn as the state says again
    try {
      const STRIP = `[...document.querySelectorAll("#appendix .atablist [role=tab]")].map(a => (a.classList.contains("on") ? "*" : "") + (a.dataset.id ?? (a.classList.contains("guess") ? "new" : "R")))`;
      const BUSY = `({ busy: document.documentElement.classList.contains("busy"), working: document.querySelector(".results").classList.contains("working"),
        recalc: document.querySelector(".results").classList.contains("recalc"), spin: !!document.querySelector("#appendix > .tabstrip.working"),
        dim: !!document.querySelector(".results > .awaiting") })`;
      const before = await tab.eval(`return ${STRIP};`);
      await tab.eval(`document.querySelector("#appendix .atab.add").click(); return true;`);
      await tab.until(`return !!document.querySelector(".popup [role=menuitem]");`, 10, "the + menu");
      const add = await tab.eval(`const b = [...document.querySelectorAll(".popup [role=menuitem]")].find(b => /note/i.test(b.textContent));
        b.click(); const now = { strip: ${STRIP}, ...${BUSY} }; await GMP.idle(); return { now, after: ${STRIP}, idle: ${BUSY} };`);
      check(add.now.strip.at(-1) === "*new" && add.now.busy && add.now.working && add.now.spin && !add.now.recalc && !add.now.dim && /^\*\d+$/.test(add.after.at(-1)) && add.after.length === before.length + 1
        && !add.idle.busy && !add.idle.working && !add.idle.spin, "chrome: a tab added through + shows in the strip at once, selected, with the busy look until the answer", JSON.stringify([before, add]));
      const id = add.after.at(-1).slice(1);
      await tab.eval(`document.querySelector('#appendix .atab[data-id="${id}"] .x').click(); return true;`);
      await tab.until(`return !!document.querySelector("dialog.ask[open]");`, 10, "Close Tab?");
      // the dialog's close event (GMP.ask's answer) comes a task after the click: the strip is read once the dialog is gone
      const close = await tab.eval(`document.querySelector("dialog.ask[open] .buttons button.primary").click();
        while (document.querySelector("dialog.ask")) await new Promise(r => setTimeout(r, 0));
        const now = ${STRIP}; await GMP.idle(); return { now, after: ${STRIP} };`);
      // GMP's selection after the close (SyncTabs): the tab before the closed one, as the guess has it
      const ids = a => a.map(x => x.replace("*", "")).join();
      check(close.now.join() === close.after.join() && ids(close.after) === ids(before), "chrome: the ✕'s Yes takes the tab out of the strip at once, the tab before it selected", JSON.stringify([before, close]));
      const oal = `GMP.visibleKey(document, "caliber.oal")`;
      const field = await tab.eval(`const b = ${oal}, was = b.value; b.value = String(parseFloat(was) + 0.01); b.dispatchEvent(new Event("change", { bubbles: true }));
        const now = { ...${BUSY}, value: ${oal}.value }; await GMP.idle();
        b.value = was; b.dispatchEvent(new Event("change", { bubbles: true })); await GMP.idle(); return { now, idle: ${BUSY} };`);
      check(field.now.busy && field.now.spin && field.now.recalc && field.now.dim && !field.idle.busy && !field.idle.spin && !field.idle.dim,
        "chrome: an edited field dims the results with the spinner at once, cleared by the answer", JSON.stringify(field));
      const n0 = tab.errors.length;
      const wrong = await tab.eval(`await GMP.idle(); const was = ${STRIP};
        const p = GMP.change("tab", { action: "close", tab: 987654 }, { recalc: false, predict: () => document.querySelector("#appendix .atab[data-id]")?.remove() });
        const now = ${STRIP}; await p; return { was, now, after: ${STRIP} };`);
      check((wrong.now.length === wrong.was.length - 1 || wrong.was.length === 1) && wrong.after.join() === wrong.was.join(),
        "chrome: a guess whose answer is an error is dropped, the strip drawn as the state says", JSON.stringify(wrong));
      await sleep(300);
      tab.errors = [...tab.errors.slice(0, n0), ...tab.errors.slice(n0).filter(e => !/\/api\/s\/[^/ ]+\/tab\b/.test(e))];   // the refused close is the point
      await tab.eval(`document.querySelectorAll("#notices .notice").forEach(n => n.remove()); return true;`);
    } catch (e) { bad(`chrome: instant feedback: ${e.message}`); }

    // the Measurement tab's charge row: big Expand / Collapse arrows in the text colour, and the Shots and
    // Summary chips (GMP's "Show shots" / "Show summary"), each on its own, in both themes; on a new load, closed unsaved
    try {
      const was = await tab.eval(`return GMP.state().id;`);
      await tab.eval(MENU("Menu_File", "New"));
      await tab.until(`const s = GMP.state(); return s && s.id !== ${JSON.stringify(was)};`, 30, "the new load");
      await tab.eval(`await GMP.change("tab", { action: "add", kind: "measurement" }); return true;`);
      const tid = await tab.eval(`return GMP.state().tabs.list.filter(t => t.kind === "measurement").at(-1).id;`);
      await tab.eval(`await GMP.change("tab", { action: "addcharge", tab: ${tid} }); return true;`);
      const row = kind => `GMP.state().tabs.tab.rows.find(r => r.kind === ${JSON.stringify(kind)}).i`;
      await tab.eval(`await GMP.change("tab", { action: "addshot", tab: ${tid}, row: ${row("Charge")} }); return true;`);
      await tab.eval(`await GMP.change("tab", { action: "cell", tab: ${tid}, row: ${row("Shot")}, field: "Value", text: "800" }); return true;`);
      await tab.until(`return !!document.querySelector(".measure tr.m-stat") && !!document.querySelector(".measure button.chip");`, 10, "the charge with its shot and summary");
      const arrows = `return ["light", "dark"].map(theme => {
          const root = document.documentElement, old = root.dataset.theme; root.dataset.theme = theme;
          const text = getComputedStyle(document.querySelector(".measure thead th")).color, cell = parseFloat(getComputedStyle(document.querySelector(".measure table")).fontSize);
          const out = [".tabbar .folds button", ".measure button.tog"].map(q => { const b = document.querySelector(q), c = getComputedStyle(b), r = b.getBoundingClientRect();
            return { q, glyph: b.textContent, size: parseFloat(c.fontSize) / cell, full: c.color === text, w: r.width, h: r.height }; });
          if (old == null) delete root.dataset.theme; else root.dataset.theme = old;
          return out; }).flat();`;
      const a = await tab.eval(arrows);
      check(a.length === 4 && a.every(x => x.glyph === "▴" && x.size >= 1.5 && x.full && x.w >= 28 && x.h >= 28),
        "chrome: the Expand / Collapse arrows are big, in the text colour and 28 px to tap, light and dark", JSON.stringify(a));
      const seen = () => tab.eval(`return { shots: document.querySelectorAll(".measure tr.m-shot").length, stats: document.querySelectorAll(".measure tr.m-stat").length > 0,
        on: [...document.querySelectorAll(".measure button.chip")].map(b => b.getAttribute("aria-pressed")).join() };`);
      const press = async what => { await tab.eval(`document.querySelector('.measure button.chip[data-chip="${what}"]').click(); await GMP.idle(); return true;`); return seen(); };
      const steps = [await seen(), await press("showshots"), await press("showshots"), await press("showsummary"), await press("showshots"), await press("showsummary")];
      const got = steps.map(x => `${x.shots} ${x.stats} ${x.on}`).join("; ");
      check(got === "1 true true,true; 0 true false,true; 1 true true,true; 1 false true,false; 0 false false,false; 0 true false,true",
        "chrome: a charge's Shots and Summary chips show and hide each on its own", got);
      // a right-click on the charge's name box opens GMP's row menu, not the browser's (Chrome showed saved passwords there);
      // while the box is being edited the browser's menu stays, for copy and paste; no autofill on the table's boxes
      const rclick = (focus = false) => `const box = [...document.querySelectorAll(".measure tr.m-charge input[type=text]")].find(b => b.getClientRects().length); ${focus ? "box.focus();" : ""} const r = box.getBoundingClientRect(), at = { bubbles: true, cancelable: true, button: 2, clientX: r.left + 4, clientY: r.top + 4 };
        const down = new MouseEvent("mousedown", at); box.dispatchEvent(down);
        const menu = new MouseEvent("contextmenu", at); box.dispatchEvent(menu);
        return { focused: document.activeElement === box, downStopped: down.defaultPrevented, menuStopped: menu.defaultPrevented, auto: [...document.querySelectorAll(".measure input[type=text]")].every(i => i.autocomplete === "off") };`;
      const r1 = await tab.eval(rclick());
      const shown = await tab.until(`const p = document.querySelector(".popup:not(.sub)"); return p && [...p.querySelectorAll(":scope > button")].map(b => b.textContent).join("|");`, 10, "GMP's row menu");
      await tab.eval(`document.body.click(); await GMP.idle(); return true;`);
      // the start-up arrangement question (modal, answered later on) keeps the box from taking the focus: out of the way meanwhile
      const r2 = await tab.eval(`const arr = document.querySelector("dialog.arrangement[open]"); arr?.close();
        try { return await (async () => { ${rclick(true)} })(); } finally { arr?.showModal(); }`);
      await tab.eval(`document.activeElement?.blur?.(); return true;`);
      check(!r1.focused && r1.downStopped && r1.menuStopped && r1.auto && /Chrono vs\. simulation/i.test(shown) && !/Show shots/i.test(shown) && r2.focused && !r2.downStopped && !r2.menuStopped,
        "chrome: a right-click on a charge's name opens GMP's row menu; while it's being edited, the browser's", JSON.stringify({ r1, shown, r2 }));
      await tab.eval(`document.querySelector(".measure button.tog").click(); await GMP.idle(); return true;`);
      check(await tab.eval(`return document.querySelector(".measure button.tog").textContent === "▾" && !document.querySelector(".measure button.chip");`),
        "chrome: a collapsed charge shows ▾ and no chips");
      await tab.eval(`document.querySelector("#tabs .tab.on .x").click(); return true;`);
      const asked = await tab.until(ASKED, 10, "the question on closing the new load");
      await tab.eval(PRESS(asked.buttons[1]));
      await tab.until(`return GMP.state()?.id === ${JSON.stringify(was)};`, 30, "the first load on top again");
    } catch (e) { bad(`chrome: the charge row's arrows and chips: ${e.message}`); }

    // a load file to and from the device: File's items, the picker's name check, Share where the browser takes a file
    const FILE_ITEMS = `document.body.click(); document.querySelector('#menus > button[data-menu="Menu_File"]').click();
      const t = [...document.querySelectorAll(".popup:not(.sub) > button .text")].map(e => e.textContent); document.body.click(); return t;`;
    const STUB = can => `window.__shared = []; window.__shareError = null;
      Object.defineProperty(navigator, "canShare", { configurable: true, value: () => ${can} });
      Object.defineProperty(navigator, "share", { configurable: true, value: async d => {
        window.__shared.push(d.files.map(f => ({ name: f.name, size: f.size })));
        if (window.__shareError) throw new DOMException("test", window.__shareError); } }); return true;`;
    const NOTICES = `return [...document.querySelectorAll("#notices .notice")].map(n => n.innerText);`;
    const NO_NOTICES = `document.querySelectorAll("#notices .notice").forEach(n => n.remove()); return true;`;
    try {
      await tab.eval(STUB(true));
      const items = await tab.eval(FILE_ITEMS);
      const at = t => items.indexOf(t);
      check(at("Open from this device…") >= 0 && items[at("Open from this device…") - 1]?.startsWith("Open")
        && at("Save a copy to this device") >= 0 && items[at("Share…") - 1] === "Save a copy to this device"
        && !items.some(t => /^(Upload|Download) \.grtload/.test(t)), "chrome: File has Open from this device under Open, Save a copy and Share", items.join(" | "));
      check(await tab.eval(`return !document.getElementById("upload").hasAttribute("accept");`), "chrome: the file picker greys out no file (no accept filter)");

      const wrongFile = join(TMP, "not a load.txt");
      writeFileSync(wrongFile, "not a load");
      const before = await tab.eval(`return GMP.state().id;`);
      await tab.eval(NO_NOTICES);
      await tab.setFile("#upload", wrongFile);
      await tab.until(`return !!document.querySelector("#notices .notice");`, 10, "the wrong file's notice");
      const said = await tab.eval(NOTICES);
      await sleep(500);
      check(said.length === 1 && said[0].includes("not a load.txt") && await tab.eval(`return GMP.state().id;`) === before,
        "chrome: a picked file that isn't a load gets a notice and no upload", JSON.stringify(said));

      await tab.eval(NO_NOTICES);
      const share = () => tab.eval(MENU("Menu_File", "Share…"));
      await share();
      await tab.until(`return window.__shared.length === 1;`, 30, "the share");
      const shared = (await tab.eval(`return window.__shared;`))[0];
      check(shared.length === 1 && shared[0].name === LOAD + ".grtload" && shared[0].size > 1000, "chrome: Share… hands the load file to the share sheet", JSON.stringify(shared));
      await tab.eval(`window.__shareError = "AbortError"; return true;`);
      await share();
      await tab.until(`return window.__shared.length === 2;`, 30, "the cancelled share");
      await sleep(300);
      check((await tab.eval(NOTICES)).length === 0, "chrome: a cancelled share says nothing");
      const downloaded = () => tab.events.filter(m => m.method === "Page.downloadWillBegin").map(m => m.params.suggestedFilename);
      check(downloaded().length === 0, "chrome: a shared or cancelled file isn't downloaded", downloaded().join(", "));
      // refused (Chromium on Android): the file is saved instead, with a notice; after a fresh tap at once, and when the
      // tap is gone after asking for one more
      for (const [error, tapped] of [["NotAllowedError", true], ["TypeError", true], ["DataError", true], ["NotAllowedError", false]]) {
        await tab.eval(`window.__shareError = "${error}"; Object.defineProperty(navigator, "userActivation", { configurable: true, value: { isActive: ${tapped} } }); return true;`);
        await tab.eval(NO_NOTICES);
        const n = downloaded().length;
        await share();
        if (!tapped) {
          await tab.until(`return !!document.querySelector("dialog.ask[open]");`, 30, "the second tap asked for");
          await tab.eval(`document.querySelector("dialog.ask[open] .buttons button").click(); return true;`);
        }
        await tab.until(`return !!document.querySelector("#notices .notice");`, 30, "the refused share's notice");
        for (let i = 0; i < 100 && downloaded().length === n; i++) await sleep(100);
        await sleep(300);
        const note = await tab.eval(NOTICES), got = downloaded().slice(n);
        check(got.length === 1 && got[0] === LOAD + ".grtload" && note.length === 1 && note[0].includes("Saved to Downloads"),
          `chrome: a share refused with ${error}${tapped ? "" : " after the tap is gone"} saves the file and says so`, JSON.stringify([got, note]));
      }
      await tab.eval(`delete navigator.userActivation; return true;`);
      await tab.eval(NO_NOTICES);
      // the files saved so far out of the way of Save a copy's check below
      for (const f of readdirSync(downloads)) rmSync(join(downloads, f), { force: true });
      await tab.eval(STUB(false));
      check(!(await tab.eval(FILE_ITEMS)).includes("Share…"), "chrome: no Share… where the browser can't share a file");
    } catch (e) { bad(`chrome: files to and from the device: ${e.message}`); }

    // saved into the loads folder; File ▸ Save a copy to this device keeps a copy on the computer
    await tab.eval(`await GMP.change("save", { name: ${JSON.stringify(LOAD + ".grtload")} }); return true;`);
    const earlier = tab.events.length;
    await tab.eval(MENU("Menu_File", "Save a copy to this device"));
    let got = null;
    for (let i = 0; i < 100 && !got; i++) { got = readdirSync(downloads).find(f => f.endsWith(".grtload")); if (!got) await sleep(200); }
    const named = tab.events.slice(earlier).find(m => m.method === "Page.downloadWillBegin")?.params.suggestedFilename;
    check(got && statSync(join(downloads, got)).size > 1000 && named === LOAD + ".grtload", `chrome: Save a copy to this device gives ${got ?? "no file"} (named ${named})`);
    check(await tab.eval(`return location.pathname.endsWith("/browser/") && !!window.GMP;`), "chrome: the page stays after the download");

    // File ▸ Save's first save in this browser says once where the load is kept (GMP's Web_StoredHere + Web_OtherDevice)
    const STORED = `return [...document.querySelectorAll("dialog.ask[open]")].find(d => d.querySelector("header strong")?.textContent === "GMP Web")?.querySelector("p")?.textContent || "";`;
    await tab.eval(`GMP.save(false); return true;`);
    const said = await tab.until(STORED, 20, "the where-your-loads-are-kept notice");
    const words = await tab.eval(`return [GMP.T("Web_StoredHere", ""), GMP.T("Web_OtherDevice", "")];`);
    check(!!words[0] && said.startsWith(words[0]) && (!words[1] || said.includes(words[1])), `chrome: the first save says where the load is kept: ${said.slice(0, 120)}`);
    await tab.eval(`document.querySelector("dialog.ask[open] .buttons button").click(); return true;`);
    await tab.eval(`await GMP.save(false); return true;`);
    await sleep(500);
    check(!(await tab.eval(STORED)) && (await tab.eval(`return GMP.pref("storedNotice");`)) === "1", "chrome: the second save doesn't say it again");
    const heads = await tab.eval(`const h = (await fetch("index.html")).headers; return ["x-frame-options", "content-security-policy", "x-content-type-options", "cross-origin-embedder-policy"].map(k => h.get(k));`);
    check(heads[0] === "SAMEORIGIN" && /frame-ancestors 'self'/.test(heads[1]) && heads[2] === "nosniff" && heads[3] === "require-corp",
      "chrome: the site's files come with the server's headers (X-Frame-Options, CSP frame-ancestors, nosniff, COEP)", JSON.stringify(heads));

    // the cache full: the site's files come anyway (from the site)
    await tab.quota(1 << 20);
    const full = await tab.eval(`return (await fetch("boot-strings.json?full")).status;`);
    await tab.quota(null);
    check(full === 200, `chrome: with the cache full the site's files still come (${full})`);

    // a save the browser can't store: GMP's notice that it could not be saved; stored at the next change once writes work
    const QUOTA_LOAD = "quota test.grtload";
    try {
      await tab.inWorker(FAIL_WRITES(true));
      await tab.eval(`await GMP.change("save", { name: ${JSON.stringify(QUOTA_LOAD)} }); return true;`);
      const n = await tab.until(`return [...document.querySelectorAll("#notices .notice.err")].map(n => n.textContent).find(t => t.startsWith("Could not save " + ${JSON.stringify(QUOTA_LOAD)}));`, 20, "the could-not-save notice");
      check(n.startsWith("Could not save " + QUOTA_LOAD + ": "), `chrome: a save the browser can't store shows GMP's notice: ${n.slice(0, 160)}`);
    } catch (e) { bad(`chrome: a save the browser can't store: ${e.message}: ` + await tab.eval(`return [...document.querySelectorAll("#notices .notice")].map(n => n.textContent).join(" | ") + " / " + JSON.stringify(__gmpBoot.storeFailed);`).catch(() => "")); }
    await tab.inWorker(FAIL_WRITES(false)).catch(() => { });
    await tab.eval(`await GMP.change("save", { name: "quota test 2.grtload" }); return true;`);
    check(await tab.eval(`return !!(await gmpStore.get(${JSON.stringify("/gmp/loads/" + QUOTA_LOAD)}));`), `chrome: ${QUOTA_LOAD} is stored once writes work`);

    // an unsaved change, then a reload (its leave prompt accepted): the next start writes the load's recovery copy and
    // says so, as the server does after a crash
    await tab.eval(`const box = [...document.querySelectorAll("#main input[type=text][data-key]")].find(b => b.offsetParent && !b.readOnly && !b.disabled && /^[0-9.]+$/.test(b.value));
      await GMP.change("field", { key: box.dataset.key, text: String(+box.value + 0.01) }); return true;`);
    const unsaved = await tab.eval(`return GMP.state()?.changed === true;`);

    // a reload: the load is still in the loads list, no pick
    t0 = Date.now();
    await tab.eval(`window.__before = true; return true;`);
    const asks = tab.events.length;
    const reloaded = tab.send("Page.reload");
    for (let i = 0; i < 25; i++) {
      if (tab.events.slice(asks).some(m => m.method === "Page.javascriptDialogOpening")) { await tab.send("Page.handleJavaScriptDialog", { accept: true }); break; }
      if (tab.events.slice(asks).some(m => m.method === "Page.frameNavigated")) break;
      await sleep(200);
    }
    await reloaded;
    try {
      await tab.until(`return !window.__before && window.GMP?.info?.()?.dbAvailable === true && document.getElementById("loads")?.options.length > 0;`, 120, "GMP after a reload");
    } catch (e) { throw new Error(`${e.message}; state ${await tab.boot()}`); }
    const repeatMs = Date.now() - t0;
    const states = await tab.eval(`return __gmpBoot.states;`);
    check(!states.includes("pick"), `chrome: after a reload the database isn't asked for again (${repeatMs} ms)`, states.join(" "));
    // the tables GMP made of the shipped database's files are kept for the next start (gmp-worker.js keptTables)
    const tables = await tab.eval(`const r = await gmpStore.tables.get(); return r ? { key: r.key, size: r.bytes.length } : null;`);
    check(/^[0-9a-f]{64}$/.test(tables?.key ?? "") && tables.size > 1e6, `chrome: the shipped database's tables are kept for the next start (${tables?.size ?? 0} bytes)`, JSON.stringify(tables));
    const listed = await tab.eval(`return [...document.getElementById("loads").options].map(o => o.textContent + "|" + o.value);`);
    check(listed.some(o => o.includes(LOAD)) && listed.some(o => o.includes("quota test")), `chrome: after a reload ${LOAD} and quota test are in the loads list`, listed.join(", "));
    // the start-up notices come after the loads list is filled; they name a load by its file name, not its path
    await tab.until(`return [...document.querySelectorAll("#notices .notice")].some(n => n.textContent.includes(".recovered.grtload"));`, 10, "the recovery notice").catch(() => { });
    const recovered = await tab.eval(`return { stored: (await gmpStore.all()).map(r => r.path).filter(p => p.endsWith(".recovered.grtload")),
      notices: [...document.querySelectorAll("#notices .notice")].map(n => n.textContent) };`);
    recovered.notice = recovered.notices.find(t => t.includes(".recovered.grtload")) ?? null;
    check(unsaved && recovered.stored.length === 1 && recovered.notice?.includes(recovered.stored[0].split("/").pop()),
      `chrome: a load with unsaved changes comes back after the reload as its recovery copy, with GMP's notice (${recovered.stored[0]})`, JSON.stringify({ unsaved, ...recovered }));

    // the Open list's Delete (no way to delete the recovered copies): the copy's row has a Delete button
    // and the list a "Delete all recovered copies" row; Delete asks with the file's name, then the copy leaves the list and
    // the browser's store. The Delete key on a load open in a tab asks too, and the server refuses it (the file stays); a
    // name outside the loads folder is refused
    try {
      const copy = (recovered.stored[0] ?? "").replace(/^\/gmp\/loads\//, ""), label = copy.replace(/\.grtload$/i, "");
      const ROWS = `return [...document.querySelectorAll(".popup.list .lrow .lmain .text")].map(t => t.textContent);`;
      const ROW = name => `[...document.querySelectorAll(".popup.list .lrow")].find(r => r.querySelector(".lmain .text").textContent === ${JSON.stringify(name)})`;
      await tab.eval(`document.body.click(); openFromFolder(); return true;`);
      const before = await tab.until(`const r = (() => { ${ROWS} })(); return r.length ? r : null;`, 20, "the Open list");
      const all = await tab.eval(`return [...document.querySelectorAll(".popup.list > button .text")].map(t => t.textContent).find(t => /^Delete all recovered copies \\(1\\)/.test(t)) ?? null;`);
      check(before.includes(label) && !!all && await tab.eval(`return !!${ROW(label)}?.querySelector(".rowdel");`),
        `chrome: the Open list shows ${label} with a Delete button and "${all}"`, JSON.stringify([before, all]));
      await tab.eval(`${ROW(label)}.querySelector(".rowdel").click(); return true;`);
      const q1 = await tab.until(ASKED, 10, "the delete question");
      await tab.eval(PRESS("Delete"));
      const after = await tab.until(`const r = (() => { ${ROWS} })(); return r.length && !r.includes(${JSON.stringify(label)}) ? r : null;`, 20, "the list without the copy");
      const stored = await tab.until(`return !(await gmpStore.get(${JSON.stringify(recovered.stored[0])})) ? "gone" : null;`, 10, "the copy gone from the store").catch(() => "still stored");
      check(q1.text.includes(copy) && q1.buttons.join("|") === "Delete|Cancel" && stored === "gone" && !(await tab.eval(`return [...document.querySelectorAll(".popup.list > button .text")].some(t => /recovered copies/.test(t.textContent));`)),
        `chrome: Delete asks "${q1.text.trim()}", then ${copy} leaves the list (${after.length} loads) and the browser's store`, JSON.stringify([q1, after, stored]));
      // the Delete key on a row whose load is open in a tab: asked, refused, kept
      const open = (await tab.eval(`return (await GMP.call("GET", "/api/sessions")).map(s => s.loadsFile).filter(Boolean);`))[0];
      const openLabel = open.replace(/\.grtload$/i, "");
      await tab.eval(`${ROW(openLabel)}.querySelector(".lmain").focus(); return true;`);
      await tab.send("Input.dispatchKeyEvent", { type: "keyDown", key: "Delete", code: "Delete", windowsVirtualKeyCode: 46 });
      await tab.send("Input.dispatchKeyEvent", { type: "keyUp", key: "Delete", code: "Delete", windowsVirtualKeyCode: 46 });
      const q2 = await tab.until(ASKED, 10, "the Delete key's question");
      await tab.eval(PRESS("Delete"));
      const refused = await tab.until(`return [...document.querySelectorAll("#notices .notice.err")].map(n => n.textContent).find(t => t.includes("is open in a tab")) ?? null;`, 10, "the refusal");
      check(q2.text.includes(open) && refused.includes(open) && await tab.eval(`return !!(await gmpStore.get(${JSON.stringify("/gmp/loads/" + open)}));`)
          && (await tab.until(`const r = (() => { ${ROWS} })(); return r.length ? r : null;`, 10, "the list again")).includes(openLabel),
        `chrome: the Delete key on ${open}, open in a tab, asks and is refused: "${refused}"`, JSON.stringify([q2, refused]));
      await tab.eval(`document.body.click(); return true;`);
      // the server's guard: nothing outside the loads folder, nothing but a load
      const outside = await tab.eval(`const out = [];
        for (const file of ["../home/gmp-web-prefs.json", "../" + ${JSON.stringify(open)}, "/gmp/loads/" + ${JSON.stringify(open)}, "sub/../" + ${JSON.stringify(open)}, "gmp-web-session.json"])
          try { await GMP.call("POST", "/api/loads/delete", { file }); out.push(file + ": deleted"); } catch (e) { out.push(e.status); }
        return out;`);
      check(outside.every(x => x === 400) && await tab.eval(`return !!(await gmpStore.get(${JSON.stringify("/gmp/loads/" + open)}));`),
        "chrome: a delete outside the loads folder or of a file that isn't a load is refused (400)", JSON.stringify(outside));
    } catch (e) { bad(`chrome: the Open list's Delete: ${e.message}`); }
    tab.errors = tab.errors.filter(e => !/\/api\/loads\/delete\b/.test(e));   // its refusals (400, 409) are the point

    // No Import from your DB.. any more; a .db stored before it (as a pick or an import kept it, the
    // file's bytes don't matter) moves aside once at the next start, kept in the user folder, and GMP's notice says so
    try {
      check(!(await tab.eval(`return GMP.info().tools;`)).includes("import-db") && !(await tab.eval(MENU_LABELS)).some(l => /Import from your DB/.test(l)),
        "chrome: Extras ▸ Import from your DB.. is gone (no menu item, no import-db tool)");
      const size = 64 * 1024;
      await tab.eval(`await gmpStore.write([{ path: gmpStore.DB_PATH, bytes: new Uint8Array(${size}), mtime: Date.now() }]); return true;`);
      const restart = async what => {
        await tab.eval(`window.__before = true; return true;`);
        const at = tab.events.length;
        const again = tab.send("Page.reload");
        for (let i = 0; i < 25; i++) {
          if (tab.events.slice(at).some(m => m.method === "Page.javascriptDialogOpening")) { await tab.send("Page.handleJavaScriptDialog", { accept: true }); break; }
          if (tab.events.slice(at).some(m => m.method === "Page.frameNavigated")) break;
          await sleep(200);
        }
        await again;
        await tab.until(`return !window.__before && window.GMP?.info?.()?.dbAvailable === true;`, 120, what);
      };
      t0 = Date.now();
      await restart("GMP with the shipped database after the move-aside");
      const notice = await tab.until(`return [...document.querySelectorAll("#notices .notice")].map(n => n.textContent).find(t => /Database imported before 0\\.1\\.439/.test(t));`, 20, "GMP's App_OldImportMoved notice").catch(() => null);
      // stored once the start has flushed
      const aside = await tab.until(`const a = await (async () => { ${ASIDE} })(); return a.length ? a : null;`, 20, "the moved .db stored").catch(() => []);
      check(notice && !(await tab.eval(`return await gmpStore.hasDb();`)) && aside.length === 1 && aside[0].size === size,
        `chrome: a .db stored before 0.1.439 is moved aside at the next start, kept as ${aside[0]?.path ?? "nothing"}, GMP's notice shown, the shipped database opens (${Date.now() - t0} ms)`,
        JSON.stringify({ notice, aside }));
      await restart("GMP after the next start");
      await sleep(2000);
      const again = await tab.eval(`return [...document.querySelectorAll("#notices .notice")].map(n => n.textContent).filter(t => /Database imported before/.test(t));`);
      check(again.length === 0 && (await tab.eval(ASIDE)).length === 1, "chrome: at the start after, no notice again and the kept copy stays", JSON.stringify(again));
    } catch (e) { bad(`chrome: a .db stored before 0.1.439: ${e.message}; state ${await tab.boot()}`); }

    // GMP's start-up questions: not again once answered with Don't show this again / Do not show this anymore
    try { await startQuestions(tab); ok("chrome: GMP's start-up questions answered (arrangement: Skip, automatic update checks: No; not again)"); }
    catch (e) { bad(`chrome: GMP's start-up questions: ${e.message}`); }

    // the load on top now (the first one saved under another name: quota test 2), its results shown
    await tab.until(STATE, 60, "the load's results").catch(() => { });
    const onTop = (await tab.eval(TABS)).find(t => t.startsWith("*")) ?? "no load";
    // after a restart: the same load on top again, with its results
    const sameLoad = () => tab.until(`const s = (() => { ${STATE} })(), t = (() => { ${TABS} })(); return s && t.includes(${JSON.stringify(onTop)}) ? t : null;`, 60, onTop + " open again");

    // the static build has no plugins: nothing offers them (no menu item, sub-menu item or button, no tool); and no
    // datasheet (its download can't come cross-origin): neither Load Data's item nor its toolbar button is shown
    try {
      const labels = await tab.eval(MENU_LABELS), tools = await tab.eval(`return GMP.info().tools;`);
      check(labels.length > 150 && labels.includes("de: Deutsch") && !labels.some(l => /plug-?in/i.test(l)) && !tools.some(t => /plug/i.test(t)),
        `chrome: no menu item, sub-menu item, button or tool offers plugins (${labels.length} items and tips, ${tools.length} tools)`,
        JSON.stringify([...labels.filter(l => /plug/i.test(l)), ...tools.filter(t => /plug/i.test(t))]));
      const sheet = labels.filter(l => l.startsWith("Show caliber datasheet"));
      check(sheet.length === 0, "chrome: no Show caliber datasheet item or toolbar button", JSON.stringify(sheet));
    } catch (e) { bad(`chrome: the menus: ${e.message}`); }

    // the database picker's search box: Enter with no active row (GMP's Choose is off then) keeps the picker open, with rows
    // and with none; the picker's form has ✕ as its first button, and the browser's implicit submission closed it
    try {
      const enter = async () => {
        await tab.send("Input.dispatchKeyEvent", { type: "keyDown", key: "Enter", code: "Enter", windowsVirtualKeyCode: 13, text: "\r" });
        await tab.send("Input.dispatchKeyEvent", { type: "keyUp", key: "Enter", code: "Enter", windowsVirtualKeyCode: 13 });
        await new Promise(ok => setTimeout(ok, 1000));
      };
      const seen = {};
      await tab.eval(`openDbFor("projectile", ""); return true;`);
      seen.rows = await tab.until(`const n = document.querySelectorAll("#db-rows tr").length; return document.getElementById("db").open && n ? n : null;`, 60, "the picker's list");
      // GMP's projectile rows show the weight and ∅
      seen.weights = await tab.eval(`return [...document.querySelectorAll("#db-rows tr")].filter(r => /^\\d+(\\.\\d)? gr$/.test(r.lastElementChild.textContent)).length;`);
      await tab.eval(`dbActive(-1); document.getElementById("db-q").focus(); return true;`);
      await enter();
      seen.withRows = await tab.eval(`return document.getElementById("db").open;`);
      await tab.eval(`const q = document.getElementById("db-q"); q.value = "zzqx no such entry"; q.dispatchEvent(new Event("input")); q.focus(); return true;`);
      await enter();
      seen.none = await tab.until(`return document.querySelectorAll("#db-rows tr").length === 0 ? document.getElementById("db").open : null;`, 60, "the empty list");
      check(seen.withRows === true && seen.none === true, `chrome: Enter in the picker's search with no row active keeps the picker open (${seen.rows} rows, and none)`, JSON.stringify(seen));
      check(seen.weights > 0 && seen.weights === seen.rows, `chrome: the projectile picker's rows show their weight (${seen.weights} of ${seen.rows})`, JSON.stringify(seen));
    } catch (e) { bad(`chrome: Enter in the picker's search: ${e.message}`); }
    await tab.eval(`const d = document.getElementById("db"); if (d.open) d.close(); return true;`).catch(() => { });

    // the menus are GMP's (MainWindow.axaml): its texts and order; the BNP1 items are at the end of Extras, not View;
    // View's lines fall where GMP's do
    try {
      const view = await tab.eval(`document.body.click(); document.querySelector('#menus > button[data-menu="Menu_View"]').click();
        const r = [...document.querySelector(".popup:not(.sub)").children].map(n => n.tagName === "HR" ? "-" : n.querySelector(".text").textContent);
        document.body.click(); return r;`);
      const want = ["Metric", "Imperial", "Default units", "Change GUI language…", "-", "Dimensioning", "Values table", "3D effect", "Glow/Shadow effect", "-",
        "Results & diagram", "Propellant graph", "Inspector / Tooltips", "-", "Colors, Appearance…", "Mono icons", "Size of text and toolbar…",
        "Reset Window Positions", "-", "Explain the \"user verified\" boxes", "Choose the window arrangement at start-up", "Expert mode (more & separate property fields)", "Show property fields",
      ];
      check(JSON.stringify(view) === JSON.stringify(want), "chrome: View is GMP's menu", JSON.stringify(view));
    } catch (e) { bad(`chrome: the View menu: ${e.message}`); }

    // The model items left Extras; Kolbe's model is switched with Ctrl+B (a key with no menu item) and
    // turning it on opens the toolbar's Model panel (.popup.modelpanel) with the five heat loss choices (hl:<fraction>)
    // enabled; Escape closes it; turning Kolbe's model off again (Ctrl+B) opens nothing
    const ctrlB = () => tab.eval(`(document.activeElement || document.body).dispatchEvent(new KeyboardEvent("keydown",
      { key: "b", code: "KeyB", ctrlKey: true, bubbles: true, cancelable: true })); return 1;`);
    try {
      await ctrlB();
      const got = await tab.until(`const p = document.querySelector(".popup.modelpanel");
        return p && p.querySelectorAll('button[data-key^="hl:"]:not([disabled])').length;`, 30, "the Model panel with its heat loss choices");
      check(got === 5, "chrome: turning Kolbe's model on (Ctrl+B) opens the Model panel with its 5 enabled heat loss choices", String(got));
      // The options are there only while Kolbe's model runs; one that had the focus gives it to Gordon's segment
      await tab.eval(`document.querySelector('.popup.modelpanel [data-key="hl:0.5"]').focus(); return 1;`);
      await ctrlB();
      const key = await tab.until(`const p = document.querySelector(".popup.modelpanel");
        return p && !p.querySelector('[data-key^="hl:"], [data-key^="cov:"], [data-key^="cmp:"]') && (document.activeElement?.dataset.key || "none");`, 30, "the Model panel under Gordon's model");
      check(key === "model:grt", "chrome: Gordon's model hides Kolbe's options and takes the focus in the Model panel", String(key));
      await tab.eval(`document.querySelector('.popup.modelpanel [data-key="model:bnp1"]').click(); return 1;`);
      const back = await tab.until(`return document.querySelectorAll('.popup.modelpanel [data-key^="hl:"]').length;`, 30, "Kolbe's options again");
      check(back === 5, "chrome: Kolbe's model brings its options back in the open Model panel", String(back));
      await tab.eval(`(document.activeElement || document.body).dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })); return 1;`);
      check(await tab.until(`return !document.querySelector(".popup.modelpanel");`, 30, "Escape closes the Model panel"), "chrome: Escape closes the Model panel");
      await ctrlB();
      await sleep(1500);
      const off = await tab.eval(`return !document.querySelector(".popup");`);
      check(off, "chrome: turning Kolbe's model off again (Ctrl+B) opens nothing");
    } catch (e) { bad(`chrome: Kolbe's model on opens the heat loss choices: ${e.message}`); }

    // GMP's Org. / Type / Origin filters, in the Caliber database and in the load's picker: unticking All empties the
    // list and takes neither the window nor the open panel from its place; the database's search works as it is typed
    try {
      for (const [what, dlg, open] of [["the Caliber database", "#tool", `GMP.tool.open("user-db", { table: "caliber", theme: GMP.theme() });`],
        ["the load's caliber picker", "#db", `document.querySelector("#main .search > button").click();`]]) {
        const FILTER = `document.querySelector('${dlg}[open] button.filter')`, PANEL = `document.querySelector("${dlg} .filterpanel")`;
        const WHERE = `const w = document.querySelector("${dlg}").getBoundingClientRect(), p = ${PANEL}.getBoundingClientRect();
          return [w.top, w.height, p.left, p.top].map(Math.round);`;
        const all = on => tab.eval(`const b = ${PANEL}.querySelector(".all input"); if (b.checked !== ${on}) b.click(); return true;`);
        await tab.eval(open + " return true;");
        const before = await tab.until(`return ${FILTER}?.title;`, 30, what + "'s filters");
        const n = await tab.eval(`return document.querySelectorAll("${dlg} button.filter").length;`);
        await tab.eval(`${FILTER}.click(); return true;`);
        const at = await tab.eval(WHERE);
        await all(false);
        const none = await tab.until(`const t = ${FILTER}?.title; return t !== ${JSON.stringify(before)} && ${PANEL} && t;`, 30, what + " filtered");
        const then = await tab.eval(WHERE);
        check(n === 3 && /: 0 \/ \d+$/.test(none) && JSON.stringify(then) === JSON.stringify(at),
          `chrome: ${what}: All unticked (${none}) leaves the window and the filter panel in place`, JSON.stringify([n, before, at, then]));
        await all(true);
        await tab.until(`return ${FILTER}?.title === ${JSON.stringify(before)};`, 30, what + " unfiltered");
        if (dlg === "#tool") {
          const ROWS = `document.querySelectorAll("#tool .ttable tbody tr").length`, full = await tab.eval(`return ${ROWS};`);
          await tab.eval(`document.body.click(); const q = document.querySelector("#tool .tsearch input"); q.focus(); q.value = "6.5 Creedmoor";
            q.dispatchEvent(new Event("input", { bubbles: true })); return true;`);
          const few = await tab.until(`const n = ${ROWS}; return n > 0 && n < ${full} && n;`, 30, "the list searched without Enter");
          check(await tab.eval(`return document.activeElement?.closest(".tsearch") != null;`), `chrome: ${what} searches as you type (${full} to ${few} rows), the search box keeps the focus`);
        }
        await tab.eval(`document.body.click(); document.querySelector("${dlg}").close(); return true;`);
      }
    } catch (e) { bad(`chrome: the caliber list's filters: ${e.message}`); }

    // the Propellant database: a powder's picture on its Picture tab, its file fetched then and not before
    try {
      const had = pictureRequests().length;
      await tab.eval(`GMP.tool.open("user-db", { table: "propellant", theme: GMP.theme() }); return true;`);
      const ROWS = `document.querySelectorAll("#tool[open] .ttable tbody tr")`;
      const n = await tab.until(`return ${ROWS}.length;`, 30, "the Propellant database's list");
      let shown = null;
      const PICTAB = `document.querySelector('#tool[open] .atab[data-key$=":ptab:tab:1"]')`;
      // the list is GMP's tree: a maker's row (bold) opens on a click, its powders' rows show their details
      if (await tab.eval(`return ${ROWS}[0].classList.contains("bold");`)) {
        await tab.eval(`${ROWS}[0].click(); return true;`);
        await tab.until(`return ${ROWS}.length > ${n} || null;`, 30, "a maker opened");
      }
      for (let i = 0; i < 60 && !shown; i++) {
        if (await tab.eval(`const r = ${ROWS}[${i}]; return !r || r.classList.contains("bold");`)) continue;
        await tab.eval(`${ROWS}[${i}].click(); return true;`);
        if (!await tab.until(`return ${PICTAB} && true;`, 10, "the details' Picture tab").catch(() => null)) continue;
        await tab.eval(`if (!${PICTAB}.classList.contains("on")) ${PICTAB}.click(); return true;`);
        shown = await tab.until(`const img = document.querySelector("#tool[open] img.tphoto");
          return img?.complete && img.naturalWidth > 0 && ${PICTAB}?.classList.contains("on") ? { w: img.naturalWidth, row: ${ROWS}[${i}]?.innerText.trim().slice(0, 60) } : null;`, 3, "a picture").catch(() => null);
      }
      const got = pictureRequests().length - had;
      check(shown && got >= 1 && got <= 8, `chrome: the Propellant database's Picture tab shows a powder's picture (${shown?.row}); ${got} of ${PICTURES.length} picture files fetched for it`, JSON.stringify([shown, got]));
      await tab.eval(`document.body.click(); document.querySelector("#tool").close(); return true;`);
    } catch (e) { bad(`chrome: a powder's picture: ${e.message}`); }

    // the menus, toolbar and tab menu are GMP's (MainWindow.axaml, by its parity manifest): every item the parity map
    // puts on the page is there, in GMP's order, and none it maps not applicable (desktop only) is shown
    try {
      enItems = await tab.eval(PAGE_ITEMS);
      checkItems(enItems, "chrome");
    } catch (e) { bad(`chrome: the menus against GMP's manifest: ${e.message}`); }

    // Load Data ▸ Show simulation report, Save as PDF…: the browser's own print window on the shown page (window.print, stubbed
    // here), titled with GMP's PDF name; in print media only the report's page shows (no app, no bar), and Chrome's PDF of it
    // has pages; after the print window the page is as it was
    try {
      await tab.eval(MENU("Menu_LoadData", "Show simulation report"));
      await tab.until(`return document.querySelector("#report[open] .rep-title")?.textContent;`, 60, "the report");
      await tab.until(`return document.querySelector("#report[open] .rep-body")?.innerText.length > 200;`, 60, "the report's text");
      const title = await tab.eval(`return document.title;`);
      const asked = await tab.eval(`return await new Promise(r => {
        window.print = () => r({ printing: document.body.classList.contains("rep-printing"), title: document.title, theme: document.documentElement.dataset.theme });
        [...document.querySelectorAll("#report[open] button")].find(b => b.textContent === "Save as PDF…").click();
        setTimeout(() => r(null), 5000);
      });`);
      check(asked?.printing && asked.theme === "light" && /\d{4}-\d\d-\d\d \d{4}$/.test(asked.title),
        `chrome: Save as PDF… opens the browser's print window on the report, titled with GMP's PDF name (${asked?.title})`, JSON.stringify(asked));
      await tab.send("Emulation.setEmulatedMedia", { media: "print" });
      const paper = await tab.eval(`const r = document.querySelector("#report"), cs = e => e && getComputedStyle(e).display;
        return { app: document.querySelector("#main").checkVisibility() ? "shown" : "none", bar: cs(r.querySelector(".rep-bar")), text: r.querySelector(".rep-body").innerText.length };`);
      const pdf = await tab.send("Page.printToPDF", { printBackground: true });
      const bytes = Buffer.from(pdf.result?.data ?? "", "base64"), pages = (bytes.toString("latin1").match(/\/Type\s*\/Page[^s]/g) || []).length;
      await tab.send("Emulation.setEmulatedMedia", { media: "" });
      check(paper.app === "none" && paper.bar === "none" && paper.text > 200 && bytes.subarray(0, 5).toString("latin1") === "%PDF-" && pages >= 1,
        `chrome: the report prints alone (app ${paper.app}, bar ${paper.bar}, ${paper.text} characters; ${pages} PDF pages, ${bytes.length} bytes)`, JSON.stringify(paper));
      const after = await tab.eval(`window.dispatchEvent(new Event("afterprint"));
        return { printing: document.body.classList.contains("rep-printing"), title: document.title };`);
      check(!after.printing && after.title === title, `chrome: after the print window the page is as it was`, JSON.stringify([after, title]));
      await tab.eval(`document.querySelector("#report[open]")?.close(); return true;`);
    } catch (e) { bad(`chrome: Save as PDF…: ${e.message}`); }

    const running = await tab.eval(`return GMP.info().version;`);
    // Help ▸ About: GMP's build line, then the site's own build (the stamp the running files carry); a newer build in the
    // site's version.json adds GMP's "New version … is available!" with Restart now (not pressed here)
    try {
      const ABOUT = `const d = document.querySelector("dialog.about[open]"); return d ? { build: d.querySelector(".about-build")?.textContent ?? null,
        newer: d.querySelector(".about-newer:not([hidden])")?.textContent ?? null, restart: d.querySelector(".about-newer button")?.textContent ?? null } : null;`;
      const about = async newer => {
        await tab.eval(MENU("Menu_Help", "About GRTMultiPlatform…"));
        await tab.until(ABOUT, 30, "the About box");
        // its look at version.json: the newer build's line once it is there, else a moment for one that shouldn't come
        if (newer) await tab.until(`const a = (() => { ${ABOUT} })(); return a?.newer ? a : null;`, 15, "the newer build's line");
        else await sleep(1500);
        const a = await tab.eval(ABOUT);
        await tab.eval(`document.querySelector("dialog.about[open]")?.close(); return true;`);
        return a;
      };
      const same = await about(false);
      check(same.build === "GMP Web " + STAMP && same.newer === null, `chrome: Help ▸ About shows "GMP Web ${STAMP}", no newer build`, JSON.stringify(same));
      const NEXT = STAMP.replace(/-w(\d+)/, (m, n) => "-w" + (+n + 1));
      siteVersion = running; siteBuild = NEXT;
      const next = await about(true);
      check(next.build === "GMP Web " + STAMP && next.newer?.startsWith(`New version ${NEXT} is available!`) && next.restart === "Restart now",
        `chrome: with ${NEXT} on the site Help ▸ About still shows "GMP Web ${STAMP}" and offers Restart now`, JSON.stringify(next));
    } catch (e) { bad(`chrome: Help ▸ About: ${e.message}`); }
    siteVersion = null; siteBuild = null;

    // Help ▸ Check for new version/update… against the site's version.json: the running version is up to date
    try {
      siteVersion = running;
      await tab.eval(MENU("Menu_Help", "Check for new version/update…"));
      const a = await tab.until(ASKED, 30, "the check's answer");
      check(a.text.includes(`Newest version: ${running}`) && /is up to date/.test(a.text), `chrome: the check against version.json ${running} says it's up to date`, JSON.stringify(a));
      await tab.eval(PRESS(a.buttons[0]));
    } catch (e) { bad(`chrome: the check, same version: ${e.message}`); }
    // a higher one: the update window offers Restart now (no download: the new version is this site's)
    const NEW = running.replace(/\d+$/, n => String(+n + 1)), NEW_STAMP = stampOf(running, NEW);
    check(NEW_STAMP != null, `chrome: the site's stamp ${STAMP} begins with the app's version ${running}`);
    try {
      siteVersion = NEW;
      await tab.eval(MENU("Menu_Help", "Check for new version/update…"));
      const a = await tab.until(`const a = (() => { ${ASKED} })(); return a?.heading ? a : null;`, 30, "the update window");
      check(a.heading === `New version ${NEW} is available!` && a.buttons[0] === "Restart now" && !a.buttons.includes("Download"),
        `chrome: the check against version.json ${NEW} offers Restart now`, JSON.stringify(a));
      // the new version deployed: the open page stays on its own version (its files from its cache) until Restart now
      deployed = NEW_STAMP;
      const before = await tab.eval(`return { caches: await caches.keys(), sw: (await (await fetch("sw.js?v=" + Date.now())).text()).match(/const VERSION = "([^"]*)"/)?.[1] };`);
      check(before.caches.includes("gmp-" + STAMP) && !before.caches.includes("gmp-" + NEW_STAMP) && before.sw === NEW_STAMP,
        `chrome: with ${NEW} deployed (sw.js ${NEW_STAMP}) the open page stays on ${running} (cache gmp-${STAMP}) until it starts again`, JSON.stringify(before));
      t0 = Date.now();
      const navs = tab.events.length;
      await tab.eval(`window.__before = true; ${PRESS("Restart now")}`);
      await tab.until(`return !window.__before && window.GMP?.info?.()?.dbAvailable === true && (await caches.keys()).includes("gmp-${NEW_STAMP}");`, 120, "GMP on the new version");
      const ms = Date.now() - t0;
      const after = await tab.eval(`return { caches: await caches.keys(), states: __gmpBoot.states };`);
      after.tabs = await sameLoad().catch(async e => e.message + ": " + JSON.stringify(await tab.eval(TABS)));
      // two page loads: Restart now's, and the one the new version's service worker takes over in (boot.js "updating")
      after.loads = tab.events.slice(navs).filter(m => m.method === "Page.frameNavigated" && !m.params.frame.parentId).length;
      check(!after.caches.includes("gmp-" + STAMP) && Array.isArray(after.tabs) && !after.states.includes("pick") && after.loads === 2,
        `chrome: Restart now starts the page again on ${NEW} (cache gmp-${NEW_STAMP}, gmp-${STAMP} gone) with ${onTop.slice(1)} still open (${ms} ms)`, JSON.stringify(after));
    } catch (e) { bad(`chrome: the check, a newer version: ${e.message}; state ${await tab.boot()}`); }

    // a file of the version before still coming when the page starts again (a slow connection): the browser holds a
    // newer version back until it has come, so the page starts on its own version after boot.js's wait, not GMP's start
    // failure "updating"; the newer one takes over once the file has come, and the next start is on it
    try {
      const NEWER = running.replace(/\d+$/, n => String(+n + 2)), NEWER_STAMP = stampOf(running, NEWER);
      siteVersion = NEWER; deployed = NEWER_STAMP;
      await tab.eval(`await (await navigator.serviceWorker.getRegistration()).update(); return true;`);
      await tab.until(`return !!(await navigator.serviceWorker.getRegistration())?.waiting;`, 30, "the newer version waiting");
      t0 = Date.now();
      await tab.eval(`window.__before = true; fetch("${SLOW}?" + Date.now()).catch(() => { }); setTimeout(() => GMP.restartPage(), 0); return true;`);
      await tab.until(`return !window.__before && window.GMP?.info?.()?.dbAvailable === true;`, 120, "GMP while the file is still coming");
      const ms = Date.now() - t0;
      const held = await tab.eval(`return { states: __gmpBoot.states, caches: await caches.keys() };`);
      held.tabs = await sameLoad().catch(async e => e.message + ": " + JSON.stringify(await tab.eval(TABS)));
      check(held.states.includes("updating") && !held.states.includes("failed") && held.states.includes("started") && Array.isArray(held.tabs),
        `chrome: a file still coming when Restart now starts the page again: it starts on its own version with ${onTop.slice(1)} still open, not GMP's start failure (${ms} ms)`, JSON.stringify(held));
      await tab.until(`return !(await caches.keys()).includes("gmp-${NEW_STAMP}");`, 60, "the newer version taking over");
      const at = tab.events.length;
      await tab.eval(`window.__before = true; return true;`);
      await tab.send("Page.reload");
      await tab.until(`return !window.__before && window.GMP?.info?.()?.dbAvailable === true;`, 120, "GMP at the next start");
      const next = await tab.eval(`return { states: __gmpBoot.states, caches: await caches.keys() };`);
      next.tabs = await sameLoad().catch(async e => e.message + ": " + JSON.stringify(await tab.eval(TABS)));
      next.loads = tab.events.slice(at).filter(m => m.method === "Page.frameNavigated" && !m.params.frame.parentId).length;
      check(next.caches.includes("gmp-" + NEWER_STAMP) && !next.states.includes("updating") && Array.isArray(next.tabs),
        `chrome: once the file has come the next start is on ${NEWER} (cache gmp-${NEWER_STAMP}) with ${onTop.slice(1)} still open`, JSON.stringify(next));
    } catch (e) { bad(`chrome: a file still coming at the update: ${e.message}; state ${await tab.boot()}`); }

    // a hard reload (Ctrl+F5: past the service worker and the browser's cache) with a newer build deployed that the
    // browser hasn't looked for: the page starts on that build, not on the one before
    try {
      const NEWEST = running.replace(/\d+$/, n => String(+n + 3)), NEWEST_STAMP = stampOf(running, NEWEST);
      siteVersion = NEWEST; deployed = NEWEST_STAMP;
      t0 = Date.now();
      await tab.eval(`window.__before = true; return true;`);
      await tab.send("Page.reload", { ignoreCache: true });
      await tab.until(`return !window.__before && window.GMP?.info?.()?.dbAvailable === true && (await caches.keys()).includes("gmp-${NEWEST_STAMP}");`, 120, "GMP on the newest build");
      // (boot.js's "updating" was the page load before this one, which the new build's service worker took over)
      const hard = await tab.eval(`return { states: __gmpBoot.states, caches: await caches.keys() };`);
      hard.tabs = await sameLoad().catch(async e => e.message + ": " + JSON.stringify(await tab.eval(TABS)));
      check(!hard.caches.includes("gmp-" + stampOf(running, running.replace(/\d+$/, n => String(+n + 2)))) && !hard.states.includes("failed") && Array.isArray(hard.tabs),
        `chrome: a hard reload (Ctrl+F5) with ${NEWEST} deployed starts the page on it (cache gmp-${NEWEST_STAMP}) with ${onTop.slice(1)} still open (${Date.now() - t0} ms)`, JSON.stringify(hard));
    } catch (e) { bad(`chrome: a hard reload onto a newer build: ${e.message}; state ${await tab.boot()}`); }

    // what changed can't be stored: the language's Restart now leaves the page as it is, GMP's could-not-save notice up
    try {
      await tab.inWorker(FAIL_WRITES(true));
      await tab.eval(`document.querySelectorAll("#notices .notice").forEach(n => n.remove()); return true;`);
      await tab.eval(MENU("Menu_View", "Change GUI language…", "de:"));
      const a = await tab.until(ASKED, 30, "the language alert");
      await tab.eval(`window.__before = true; ${PRESS(a.buttons[0])}`);
      await sleep(4000);
      const s = await tab.eval(`return { stayed: !!window.__before, notice: [...document.querySelectorAll("#notices .notice.err")].map(n => n.textContent).find(t => t.startsWith("Could not save ")) ?? null };`).catch(e => ({ error: e.message }));
      check(s.stayed && s.notice, `chrome: a restart while the browser can't store what changed leaves the page, with GMP's notice: ${s.notice?.slice(0, 120)}`, JSON.stringify(s));
    } catch (e) { bad(`chrome: a restart that can't store: ${e.message}`); }
    await tab.inWorker(FAIL_WRITES(false)).catch(() => { });
    await tab.eval(`document.querySelectorAll("#notices .notice").forEach(n => n.remove()); return true;`).catch(() => { });

    // View ▸ Change GUI language… ▸ de: GMP's alert in German, Restart now: the page in German, the load still open
    try {
      await tab.eval(MENU("Menu_View", "Change GUI language…", "de:"));
      const a = await tab.until(ASKED, 30, "the language alert");
      check(a.buttons[0] === de("Cmd_RestartNow"), `chrome: the language alert in German (${a.buttons.join(" / ")})`, JSON.stringify(a));
      t0 = Date.now();
      await tab.eval(`window.__before = true; ${PRESS(a.buttons[0])}`);
      await tab.until(`return !window.__before && window.GMP?.info?.()?.dbAvailable === true;`, 120, "GMP after the language change");
      const ms = Date.now() - t0;
      const after = await tab.eval(`return { title: (await GMP.call("GET", "/api/update")).title, de: (await GMP.call("GET", "/api/languages")).find(l => l.code === "de")?.isChecked };`);
      after.tabs = await sameLoad().catch(async e => e.message + ": " + JSON.stringify(await tab.eval(TABS)));
      check(after.title === de("Update_Title") && after.de && Array.isArray(after.tabs),
        `chrome: after Restart now the page is in German (${after.title}) with ${onTop.slice(1)} still open (${ms} ms)`, JSON.stringify(after));
    } catch (e) { bad(`chrome: the language change: ${e.message}; state ${await tab.boot()}`); }
    // in German: the menus are still GMP's, and no English text is left on the page
    try {
      await tab.until(STATE, 60, "the load's results");
      const items = await tab.eval(PAGE_ITEMS);
      checkItems(items, "chrome, in German");
      germanCheck(enItems, items);
    } catch (e) { bad(`chrome: the page in German: ${e.message}`); }

    // a second tab: already open, doesn't start
    const second = await Tab.open("about:blank", "second");
    tabs.push(second);
    await second.goto(SITE_URL);
    try {
      await second.until(`return document.getElementById("gmp-boot")?.dataset.boot === "other-tab";`, 30, "the already-open state");
      const s2 = await second.eval(`return { states: __gmpBoot.states, gmp: !!window.GMP, visible: !document.getElementById("gmp-boot").hidden };`);
      check(!s2.gmp && !s2.states.includes("opening") && s2.visible, "chrome: a second tab shows the already-open state and doesn't start", JSON.stringify(s2));
      const other = await second.eval(`return { shown: document.getElementById("gmp-boot").innerText.trim(), texts: ${TEXTS("Web_OtherTab")} };`);
      check(other.texts.includes(other.shown), "chrome: the already-open state says so in GMP's text (Web_OtherTab)", other.shown);
    } catch (e) { bad(`chrome: second tab: ${e.message}; state ${await second.boot()}`); }
    check(await tab.eval(`return !!(await GMP.call("GET", "/api/info")).dbAvailable;`), "chrome: the first tab still answers");
    check(await second.eval(`return (await fetch("api/info")).status;`) === 200, "chrome: the second tab's /api requests go to the first tab");
    // a form posted to /api (as another site's page can): refused by the service worker, not run by GMP
    const refused = await second.eval(`const f = document.createElement("iframe"); f.name = "post"; document.body.append(f);
      const form = Object.assign(document.createElement("form"), { method: "post", action: "api/update/check", target: "post" });
      document.body.append(form); const done = new Promise(r => f.onload = r); form.submit(); await done;
      const text = f.contentDocument?.body?.innerText ?? ""; f.remove(); form.remove(); return text;`);
    check(/^Refused/.test(refused), "chrome: a form posted to /api is refused by the service worker, not run (05 L10)", refused);
    second.errors = second.errors.filter(e => !/ 403\b.*\/api\/update\/check$/.test(e));

    // a tab without the service worker (as a private window, or a browser without one): what it lacks
    const bare = await Tab.open("about:blank", "no service worker");
    tabs.push(bare);
    await bare.send("Network.setBypassServiceWorker", { bypass: true });
    await bare.goto(SITE_URL + "?bare");
    try {
      const text = await bare.until(`const b = document.getElementById("gmp-boot"); return b?.dataset.boot === "lacks" && !b.hidden ? b.innerText : null;`, 30, "the lacks state");
      check(/crossOriginIsolated/.test(text), `chrome: without the service worker the page says what it lacks: ${text.replace(/\s+/g, " ")}`);
    } catch (e) { bad(`chrome: no service worker: ${e.message}; state ${await bare.boot()}`); }

    // the first tab closed: no page runs GMP, the second tab's /api requests get a 503 (not a wait)
    const noErrors = t => { if (t.errors.length) t.errors.forEach(e => bad(`chrome (${t.name}): ${e}`)); else ok(`chrome (${t.name}): no script errors, failed requests or console errors`); };
    for (const t of tabs) if (t !== second) noErrors(t);
    await tab.close();
    tabs.splice(tabs.indexOf(tab), 1);
    await sleep(500);
    t0 = Date.now();
    const s503 = await second.eval(`const r = await fetch("api/info"); return { status: r.status, body: await r.text(), texts: ${TEXTS("Web_NotRunning")} };`);
    check(s503.status === 503 && Date.now() - t0 < 10000, `chrome: with the first tab closed the second tab's /api requests get a 503 (${s503.status}, ${Date.now() - t0} ms)`);
    check(s503.body && s503.texts.includes(s503.body), "chrome: the 503 says GMP Web isn't running, in GMP's text (Web_NotRunning)", s503.body);
    second.errors = second.errors.filter(e => !/ 503\b.*\/api\/info$/.test(e));

    noErrors(second);
    return { firstMs, repeatMs };
  } catch (e) { bad("chrome: " + e.message + "; state " + await tabs[tabs.length - 1]?.boot()); for (const t of tabs) t.errors.forEach(x => console.log(`      (${t.name}) ${x}`)); }
  finally { clearTimeout(watchdog); for (const t of tabs) await t.close().catch(() => { }); proc.kill(); await sleep(800); rmSync(profile, { recursive: true, force: true }); }
}

// ---------- Firefox (Playwright), when at hand ----------
async function firefox() {
  let pw;
  try {
    const pkg = process.env.PLAYWRIGHT_PACKAGE;
    pw = createRequire(join(pkg, "package.json"))(existsSync(join(pkg, "playwright")) ? join(pkg, "playwright") : pkg);
  } catch (e) { bad("firefox: no playwright at PLAYWRIGHT_PACKAGE: " + e.message); return; }
  const profile = join(TMP, "firefox-profile");
  rmSync(profile, { recursive: true, force: true });
  siteVersion = deployed = null;   // the site as built (Chrome's run changed it)
  // the installed Firefox: Playwright gives it a new profile itself (its persistent context never starts there)
  const installed = process.env.PLAYWRIGHT_BROWSERS_PATH ? null : await pw.firefox.launch({ headless: true, channel: "moz-firefox" });
  if (installed) console.log("      the installed Firefox " + installed.version());
  const ctx = installed ? await installed.newContext() : await pw.firefox.launchPersistentContext(profile, { headless: true });
  const errors = [];
  const watch = (p, name) => {
    if (process.env.TEST_VERBOSE) p.on("console", m => console.log(`      [firefox ${name}] ${m.type()}: ${m.text().slice(0, 400)}`));
    p.on("pageerror", e => errors.push(`${name}: script error: ${String(e).slice(0, 300)}`));
    p.on("console", m => { if (m.type() === "error") errors.push(`${name}: console error: ${m.text().slice(0, 300)}`); });
    p.on("requestfailed", r => r.failure()?.errorText === "NS_BINDING_ABORTED" || errors.push(   // a cancel (Chrome's canceled)
     `${name}: failed request: ${r.failure()?.errorText} ${r.url()}`));
    p.on("response", r => { if (r.status() >= 400) errors.push(`${name}: failed request: ${r.status()} ${r.url()}`); });
  };
  try {
    const page = ctx.pages()[0] ?? await ctx.newPage();
    watch(page, "first");
    let t0 = Date.now();
    await page.goto(SITE_URL);
    await page.waitForFunction(() => window.GMP?.info?.()?.dbAvailable === true, null, { timeout: 180000 });
    ok(`firefox: the first visit opens with the database the site ships (${Date.now() - t0} ms)`);
    await page.setInputFiles("#upload", loadFile);
    const st = await page.waitForFunction(new Function(STATE), null, { timeout: 90000 }).then(h => h.jsonValue());
    const off = Math.abs(bar(st.p) - bar(ref.MaxPressure)) / bar(ref.MaxPressure);
    check(off <= 0.01, `firefox: ${LOAD}: maximum pressure ${st.p} against ${ref.MaxPressure} (${(off * 100).toFixed(2)} %)`);
    await page.evaluate(n => GMP.change("save", { name: n }), LOAD + ".grtload");
    t0 = Date.now();
    await page.reload();
    await page.waitForFunction(() => window.GMP?.info?.()?.dbAvailable === true && document.getElementById("loads")?.options.length > 0, null, { timeout: 180000 });
    const states = await page.evaluate(() => __gmpBoot.states);
    const listed = await page.evaluate(() => [...document.getElementById("loads").options].map(o => o.textContent));
    check(!states.includes("pick") && listed.some(o => o.includes(LOAD)), `firefox: after a reload ${LOAD} is listed and no pick (${Date.now() - t0} ms)`, states.join(" ") + " / " + listed.join(", "));
    // a newer version deployed, Help ▸ Check for new version/update…: Restart now starts the page again on it
    const ft = { eval: js => page.evaluate(`(async () => { ${js} })()`), until: Tab.prototype.until };
    await startQuestions(ft);
    await ft.until(STATE, 60, "the load's results");
    const onTop = (await ft.eval(TABS)).find(t => t.startsWith("*")) ?? "no load";
    let loads = 0;
    page.on("load", () => loads++);   // page loads (framenavigated also counts a URL change within the page)
    const running = await ft.eval(`return GMP.info().version;`), NEW = running.replace(/\d+$/, n => String(+n + 1)), NEW_STAMP = stampOf(running, NEW);
    if (NEW_STAMP == null) throw new Error(`the site's stamp ${STAMP} doesn't begin with the app's version ${running}`);
    siteVersion = NEW; deployed = NEW_STAMP;
    await ft.eval(MENU("Menu_Help", "Check for new version/update…"));
    const a = await ft.until(`const a = (() => { ${ASKED} })(); return a?.heading ? a : null;`, 30, "the update window");
    check(a.heading === `New version ${NEW} is available!` && a.buttons[0] === "Restart now", `firefox: the check against version.json ${NEW} offers Restart now`, JSON.stringify(a));
    t0 = Date.now();
    await ft.eval(`window.__before = true; ${PRESS("Restart now")}`);
    await ft.until(`return !window.__before && window.GMP?.info?.()?.dbAvailable === true && (await caches.keys()).includes("gmp-${NEW_STAMP}");`, 120, "GMP on the new version");
    const ms = Date.now() - t0;
    const after = { caches: await ft.eval(`return await caches.keys();`), states: await ft.eval(`return __gmpBoot.states;`) };
    after.tabs = await ft.until(`const s = (() => { ${STATE} })(), t = (() => { ${TABS} })(); return s && t.includes(${JSON.stringify(onTop)}) ? t : null;`, 60, onTop + " open again")
      .catch(async e => e.message + ": " + JSON.stringify(await ft.eval(TABS)));
    after.loads = loads;   // Restart now's, and the one the new version's service worker takes over in
    check(!after.caches.includes("gmp-" + STAMP) && Array.isArray(after.tabs) && !after.states.includes("pick") && loads === 2,
      `firefox: Restart now starts the page again on ${NEW} (cache gmp-${NEW_STAMP}, gmp-${STAMP} gone) with ${onTop.slice(1)} still open (${ms} ms)`, JSON.stringify(after));
    const second = await ctx.newPage();
    watch(second, "second");
    await second.goto(SITE_URL);
    await second.waitForFunction(() => document.getElementById("gmp-boot")?.dataset.boot === "other-tab", null, { timeout: 30000 });
    ok("firefox: a second tab shows the already-open state");
    if (errors.length) errors.forEach(e => bad("firefox: " + e)); else ok("firefox: no script errors, failed requests or console errors");
  } catch (e) {
    const state = await Promise.all(ctx.pages().map(p => p.evaluate(() => { const b = document.getElementById("gmp-boot"); return b ? b.dataset.boot + " " + JSON.stringify(b.innerText.slice(0, 300)) : location.href; }).catch(x => String(x).slice(0, 100))));
    bad("firefox: " + e.message.split("\n")[0] + "; state " + state.join(" | "));
    errors.forEach(x => console.log("      " + x));
  }
  finally { await ctx.close().catch(() => { }); await installed?.close().catch(() => { }); rmSync(profile, { recursive: true, force: true }); }
}

let times;
try {
  if (process.env.TEST_ONLY !== "firefox") times = await chrome();
  if (process.env.TEST_ONLY === "chrome") { }
  else if (process.env.PLAYWRIGHT_PACKAGE) await firefox();
  else console.log("skip  firefox (PLAYWRIGHT_PACKAGE not set)");
} finally {
  server.close();
  if (ownTmp) rmSync(TMP, { recursive: true, force: true });
}
if (misses.length) misses.forEach(m => bad("site: " + m)); else ok("site: every request the site got was for one of its files");
if (times) console.log(`times first visit to GMP ${times.firstMs} ms, reload to GMP ${times.repeatMs} ms`);
console.log(failed ? `${failed} check(s) failed` : "all checks passed");
process.exit(failed ? 1 : 0);
