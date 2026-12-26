// GMP Web smoke test, run by smoke.sh once the server is up:  node smoke.mjs PORT VALIDATION_DIR [LOAD...]
// 1. Every load (default: every validation/ref/<LOAD>.json whose validation/loads/<LOAD>.grtload is in the server's loads
//    folder): POST /api/open, then the headline's maximum pressure and muzzle velocity against Gordon's Reloading Tool's own
//    result for that load (validation/ref/<LOAD>.json) within 1 %.
// 2. Every tool GET /api/tools lists: it opens over a load (the ones that open over another dialog get
//    that dialog first, the way the page opens them), shows rows, finishes a busy run without an error, and closes.
// 3. The page in headless Chrome: it opens the first load the way the File menu does, must show its pressure, and must
//    log no script error, failed request or console error.
// Prints one line per check, the time each part took, and exits 1 if any failed.
import { spawn } from "node:child_process";
import { readFileSync, readdirSync, existsSync, mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

const [port, vdir, ...named] = process.argv.slice(2);
const started = Date.now();
const secs = t => ((Date.now() - t) / 1000).toFixed(1) + " s";
const base = `http://localhost:${port}`;
const sleep = ms => new Promise(r => setTimeout(r, ms));
let failed = 0;
const ok = msg => console.log("ok    " + msg);
const bad = msg => { failed++; console.log("FAIL  " + msg); };

// "3948 bar", "57,260 psi", "834.0 m/s", "2736 fps" → the value in bar or m/s
const toBar = { bar: 1, psi: 0.0689475729, MPa: 10, kPa: 0.01, "kg/cm²": 0.980665, atm: 1.01325 };
const toMs = { "m/s": 1, fps: 0.3048, "ft/s": 0.3048 };
function value(text, table) {
  const m = /^\s*(-?[\d,]*\.?\d+)\s*(\S+)/.exec(text ?? "");
  if (!m || !(m[2] in table)) return NaN;
  return parseFloat(m[1].replace(/,/g, "")) * table[m[2]];
}
function compare(what, got, want) {
  const off = Math.abs(got - want) / want;
  if (Number.isFinite(off) && off <= 0.01) ok(`${what}: ${got.toFixed(1)} against ${want.toFixed(1)} (${(off * 100).toFixed(2)} %)`);
  else bad(`${what}: ${got} against ${want} (over 1 % off or unreadable)`);
}
async function call(method, path, body) {
  const r = await fetch(base + path, { method, headers: { "content-type": "application/json" }, body: body && JSON.stringify(body) });
  const text = await r.text();
  if (!r.ok) throw new Error(`${method} ${path}: HTTP ${r.status} ${text.slice(0, 300)}`);
  return text ? JSON.parse(text) : null;
}

for (let i = 0; ; i++) {
  try { await call("GET", "/api/loads"); break; }
  catch (e) { if (i > 240) { bad("server didn't answer in 60 s: " + e.message); process.exit(1); } await sleep(250); }
}

const served = new Set(await call("GET", "/api/loads"));
const loads = named.length ? named
  : readdirSync(join(vdir, "ref")).filter(f => f.endsWith(".json")).map(f => f.slice(0, -5))
      .filter(n => served.has(n + ".grtload")).sort();
if (!loads.length) bad("no validation load with a ref in the loads folder");

let firstPressure = null, pageLoad = null, measured = null, t0 = Date.now();
for (const name of loads) {
  try {
    const ref = JSON.parse(readFileSync(join(vdir, "ref", name + ".json"), "utf8")).summary;
    const r = await call("POST", "/api/open", { file: name + ".grtload" });
    const head = r.results?.headline ?? [];
    let p = head.find(h => h.kind === "Pressure")?.value, v = head.find(h => h.kind === "Velocity")?.value;
    if (!(value(ref.MaxPressure, toBar) > 0)) {   // GRT had no result (invalid input): neither may GMP Web
      if (!head.length) ok(`${name}: no result, like Gordon's Reloading Tool`);
      else bad(`${name}: shows ${p} where Gordon's Reloading Tool had no result`);
    } else {
      if (!pageLoad) { pageLoad = name; firstPressure = p; }
      // the reference is the load's own charge; a ladder's headline is its focused step, its "Load" row the charge
      const own = r.results?.ladder?.find(l => l.isLoad);
      if (own) { p = own.maxPressure; v = own.muzzleVelocity; }
      const what = own ? `${name} (ladder's Load row)` : name;
      compare(`${what}: maximum pressure (bar)`, value(p, toBar), value(ref.MaxPressure, toBar));
      compare(`${what}: muzzle velocity (m/s)`, value(v, toMs), value(ref.MuzzleVelocity, toMs));
    }
    if (!measured && r.tabs?.list?.some(t => t.kind === "measurement")) measured = name;
    await call("DELETE", `/api/s/${r.id}`);
  } catch (e) { bad(`${name}: ${e.message}`); }
}
console.log(`time  ${loads.length} loads: ${secs(t0)}`);

// The tools. A tool that opens over another dialog gets it as the argument "tool" (Tools.cs ToolResult.Open): its
// parent is opened first and, for the editors' own dialogs, one of the parent's buttons that asks for it is pressed.
t0 = Date.now();
const session = (await call("POST", "/api/open", { file: (measured ?? loads[0]) + ".grtload" })).id;
const openTool = (name, args = null) => call("POST", `/api/tool/${name}`, { session, args });
const press = (id, action) => call("POST", `/api/tool/${id}/do`, { action });
function buttons(view) {   // every action a dialog offers: its rows' (★ ✎ ◇, buttons) and its footer's
  const out = [];
  const walk = rows => rows?.forEach(r => {
    for (const a of [r.action, r.edit, r.info]) if (a) out.push(a);
    r.buttons?.forEach(b => out.push(b.name));
    walk(r.rows);
  });
  walk(view.tool?.rows);
  const add = a => a.enabled !== false && a.name !== "-" && out.push(a.name);
  view.tool?.actions?.forEach(add);
  view.tool?.menus?.forEach(m => m.items?.forEach(add));   // GMP's menu bar over a dialog (the databases' File menu)
  return out;
}
async function over(parent, name, pick) {   // press the parent's buttons that pick() allows until one opens `name`
  for (const a of buttons(parent).filter(pick)) {
    const r = await press(parent.id, a);
    if (r.open === name) return openTool(name, { tool: parent.id });
  }
  throw new Error(`no button of ${parent.tool?.title ?? parent.id} opens ${name}`);
}
const entryEditor = async (opened, table = "projectile") => {   // the projectile's editor has ★ tail type and ✎ UBCS
  const add = await openTool("addtodb", { table }); opened.push(add.id);
  // the load's entry already in the database (a tester's has most): GMP's "already in the database" question first, Add
  // (with no question pending Add changes nothing: AddToDb's ChooseAsync stays)
  await press(add.id, "add");
  return openTool("entry-editor", { tool: add.id });
};
const gunEditor = async opened => {
  const db = await openTool("gun-db"); opened.push(db.id);
  return over(db, "gun-editor", a => a === "new");
};
const chains = {
  "addtodb": () => openTool("addtodb", { table: "projectile" }),
  "black-powder-graphs": async opened => { const bp = await openTool("black-powder"); opened.push(bp.id); return openTool("black-powder-graphs", { tool: bp.id }); },
  "chrono-vs-sim": async () => {
    const s = await call("GET", `/api/s/${session}`);
    const tab = s.tabs?.list?.find(t => t.kind === "measurement");
    if (!tab) throw new Error("no validation load with a measurement tab");
    return openTool("chrono-vs-sim", { tab: String(tab.id) });
  },
  "entry-editor": entryEditor,
  "entry-tail": async opened => { const e = await entryEditor(opened); opened.push(e.id); return over(e, "entry-tail", a => a.startsWith("assist:")); },
  "entry-ubcs": async opened => { const e = await entryEditor(opened); opened.push(e.id); return over(e, "entry-ubcs", a => a.startsWith("assist:")); },
  "entry-picture": async opened => { const e = await entryEditor(opened, "propellant"); opened.push(e.id); return over(e, "entry-picture", a => a === "photo-select"); },
  "gun-editor": gunEditor,
  "gun-leakage": async opened => { const g = await gunEditor(opened); opened.push(g.id); return over(g, "gun-leakage", a => a === "leakage"); },
};
const tools = await call("GET", "/api/tools");
for (const name of tools) {
  const t = Date.now(), opened = [];
  try {
    let v = await (chains[name] ?? (() => openTool(name)))(opened);
    opened.push(v.id);
    if (v.error) throw new Error(v.error);
    for (let i = 0; v.tool?.busy && i < 120; i++) { await sleep(250); v = await call("GET", `/api/tool/${v.id}`); if (v.error) throw new Error(v.error); }
    const rows = v.tool?.rows?.length ?? 0;
    if (!rows) throw new Error("no rows");
    if (v.tool?.busy) throw new Error("still busy after 30 s");
    ok(`tool ${name}: "${v.tool.title}", ${rows} row(s), ${Date.now() - t} ms`);
  } catch (e) { bad(`tool ${name}: ${e.message}`); }
  finally {
    for (const id of opened.reverse()) { try { await call("DELETE", `/api/tool/${id}`); } catch (e) { bad(`tool ${name}: closing ${id}: ${e.message}`); } }
  }
}
// The Kolbe powders list over a load has the Line column, Add User line..., Delete User line... and Use in the load
{
  let id = null;
  try {
    const v = await openTool("bnp1-powders", { load: session });
    id = v.id;
    if (v.error) throw new Error(v.error);
    for (let i = 0; v.tool?.busy && i < 120; i++) { await sleep(250); Object.assign(v, await call("GET", `/api/tool/${v.id}`)); }
    const names = (v.tool?.actions ?? []).map(a => a.name);
    for (const want of ["add-line", "delete-lines", "use"]) if (!names.includes(want)) throw new Error(`no action ${want} (${names.join(", ")})`);
    const label = n => v.tool.actions.find(a => a.name === n)?.label;
    if (label("add-line") !== "Add User line…" || label("delete-lines") !== "Delete User line…" || label("use") !== "Use in the load")
      throw new Error(`the buttons read ${label("add-line")} | ${label("delete-lines")} | ${label("use")}`);
    const tableOf = v => v.tool.rows.find(r => r.kind === "table");
    const table = tableOf(v);
    if (!table) throw new Error("no table");   // the seeded User line shows even when the database has no propellants
    if (!table.cols?.includes("Default or User line")) throw new Error(`no Line column (${table.cols?.join(", ")})`);
    const lines = () => tableOf(v).cells.map(c => c[table.cols.indexOf("Default or User line")]);
    const now = async () => { Object.assign(v, await call("GET", `/api/tool/${v.id}`)); return lines(); };
    const step = async (action, data) => { const r = await call("POST", `/api/tool/${v.id}/do`, { action, data }); if (r.error) throw new Error(r.error); return r; };
    if (!lines().includes("Smoke line")) throw new Error(`the User line is not listed (${lines().join(", ")})`);
    // Add User line...: the name, then the Ba, in boxes over the dialog (GMP's AskTextAsync)
    await call("POST", `/api/tool/${v.id}/set`, { key: "rows", choice: lines().indexOf("Smoke line") });
    let r = await step("add-line");
    if (r.ask?.input == null) throw new Error("Add User line did not ask for a name");
    r = await step("text-yes", "Second line");
    if (r.ask?.input == null) throw new Error("Add User line did not ask for the Ba");
    await step("text-yes", "0.85");
    if (!(await now()).includes("Second line")) throw new Error("the new User line is not listed");
    // Delete User line...: asked first; the line goes, its neighbour stays
    await call("POST", `/api/tool/${v.id}/set`, { key: "rows", choice: lines().indexOf("Second line") });
    r = await step("delete-lines");
    if (!r.ask) throw new Error("Delete User line asked nothing");
    await step("delete-lines-yes");
    const left = await now();
    if (left.includes("Second line") || !left.includes("Smoke line")) throw new Error(`after the delete: ${left.join(", ")}`);
    // Use in the load: the selected line goes into the load and the list closes
    await call("POST", `/api/tool/${v.id}/set`, { key: "rows", choice: left.indexOf("Smoke line") });
    r = await step("use");
    // the smoke database may hold no H4350 (then GMP's own notice says so and the list stays); with it the list closes and the load reloads
    if (!(r.close && r.reload) && !r.message) throw new Error(`Use in the load: close ${r.close}, reload ${r.reload}, ${r.message ?? ""}`);
    ok("tool bnp1-powders: Line column, Add User line..., Delete User line..., Use in the load");
  } catch (e) { bad(`tool bnp1-powders (User lines): ${e.message}`); }
  finally { if (id) try { await call("DELETE", `/api/tool/${id}`); } catch (e) { bad(`tool bnp1-powders: closing: ${e.message}`); } }
}
await call("DELETE", `/api/s/${session}`);
console.log(`time  ${tools.length} tools: ${secs(t0)}`);

t0 = Date.now();
const chromeApp = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
const profile = mkdtempSync(join(tmpdir(), "gmpweb-smoke-chrome-"));
const debugPort = 9300 + (Number(port) % 600);
const chrome = spawn(chromeApp, ["--headless=new", `--remote-debugging-port=${debugPort}`, "--window-size=1400,1000",
  "--no-first-run", `--user-data-dir=${profile}`, "about:blank"], { stdio: "ignore" });
chrome.on("error", e => { bad("page: Chrome didn't start: " + e.message); process.exit(1); });
try {
  let targets;
  for (let i = 0; i < 80 && !targets; i++) { try { targets = await (await fetch(`http://localhost:${debugPort}/json`)).json(); } catch { await sleep(250); } }
  const page = targets?.find(t => t.type === "page");
  if (!page) throw new Error("no Chrome page to drive");
  const ws = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
  let id = 0; const pending = new Map(); const errors = [];
  ws.onmessage = e => {
    const m = JSON.parse(e.data);
    if (m.method === "Runtime.exceptionThrown") errors.push("script error: " + (m.params.exceptionDetails.exception?.description ?? m.params.exceptionDetails.text).slice(0, 300));
    if (m.method === "Runtime.consoleAPICalled" && m.params.type === "error") errors.push("console error: " + m.params.args.map(a => a.value ?? a.description).join(" ").slice(0, 300));
    if (m.method === "Log.entryAdded" && m.params.entry.level === "error") errors.push("log: " + m.params.entry.text.slice(0, 200) + " " + (m.params.entry.url ?? ""));
    if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); }
  };
  const send = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
  const run = async js => (await send("Runtime.evaluate", { expression: `(async () => { ${js} })()`, awaitPromise: true, returnByValue: true, timeout: 20000 })).result;
  await send("Page.enable"); await send("Runtime.enable"); await send("Log.enable");
  await send("Page.navigate", { url: base + "/" });
  await sleep(3000);
  const opened = await run(`await openWith(call("POST", "/api/open", { file: ${JSON.stringify(pageLoad + ".grtload")} })); return "done";`);
  if (opened?.exceptionDetails) errors.push("opening the load: " + (opened.exceptionDetails.exception?.description ?? opened.exceptionDetails.text).slice(0, 300));
  await sleep(3000);
  const shown = (await run(`return document.body.innerText;`))?.result?.value ?? "";
  const number = (firstPressure ?? "").split(" ")[0];
  if (number && shown.includes(number)) ok(`page: opened ${pageLoad} and shows ${firstPressure}`);
  else bad(`page: ${firstPressure ?? "the pressure"} isn't on the page after opening ${pageLoad}`);
  // GMP's PropertyGrid: the first click, or tap, into a number box selects its whole value, so typing replaces it
  const pick = `const b = [...document.querySelectorAll("input[type=text][data-key]")].find(b => b.offsetParent && !b.readOnly
    && !b.disabled && !b.closest("dialog") && /^-?[0-9][0-9.,]*$/.test(b.value));`;
  // a load's notices (User verified values) open over the page: close them with their own Close buttons
  for (let i = 0; i < 10; i++) {
    const open = (await run(`const d = [...document.querySelectorAll("dialog[open]")]; d.forEach(x => x.close());
      return d.map(x => x.querySelector("header strong")?.textContent);`))?.result?.value ?? [];
    if (!open.length) break;
    console.log("info  closed " + JSON.stringify(open));
    await sleep(500);
  }
  for (const how of ["click", "tap"]) {
    await run(`document.activeElement?.blur(); return 1;`);
    const at = (await run(`${pick} if (!b) return null; b.scrollIntoView({ block: "center" }); const r = b.getBoundingClientRect();
      return { key: b.dataset.key, x: r.left + r.width / 2, y: r.top + r.height / 2 };`))?.result?.value;
    if (!at) { bad(`page: no number box to ${how} into`); break; }
    if (how === "click")
      for (const type of ["mousePressed", "mouseReleased"])
        await send("Input.dispatchMouseEvent", { type, x: at.x, y: at.y, button: "left", clickCount: 1 });
    else await send("Input.synthesizeTapGesture", { x: at.x, y: at.y, gestureSourceType: "touch" });
    await sleep(300);
    const sel = (await run(`const b = document.activeElement; return b?.dataset?.key === ${JSON.stringify(at.key)}
      ? [b.selectionStart, b.selectionEnd, b.value.length] : [b?.tagName, b?.dataset?.key];`))?.result?.value;
    if (sel && sel[2] > 0 && sel[0] === 0 && sel[1] === sel[2]) ok(`page: a ${how} into ${at.key} selects its value`);
    else bad(`page: a ${how} into ${at.key}: focus/selection ${JSON.stringify(sel)}, not the whole value`);
  }
  // GMP's PropertyGrid: Tab goes from box to box; the ruler, tick, ★, ⓘ, ✎ and Default are for the mouse (Unlock stays)
  const from = (await run(`const b = [...document.querySelectorAll(".row input[type=text][data-key]")].find(b => b.offsetParent
    && !b.disabled && !b.closest("dialog") && b.closest(".row").querySelector(".unit button, .mark button"));
    if (!b) return null; b.focus(); return b.dataset.key;`))?.result?.value;
  if (!from) bad("page: no box with a ruler or tick to Tab from");
  else {
    const stops = [];
    for (let i = 0; i < 12; i++) {
      for (const type of ["rawKeyDown", "keyUp"])
        await send("Input.dispatchKeyEvent", { type, key: "Tab", code: "Tab", windowsVirtualKeyCode: 9, nativeVirtualKeyCode: 9 });
      await sleep(80);
      stops.push((await run(`const e = document.activeElement; return { tag: e?.tagName, key: e?.dataset?.key ?? null,
        rowButton: !!(e?.tagName === "BUTTON" && e.closest(".row") && e.closest(".unit, .mark") && !e.textContent.includes("🔒")),
        label: e?.getAttribute("aria-label") || e?.title || "" };`))?.result?.value ?? {});
    }
    const wrong = stops.filter(s => s.rowButton), boxes = stops.filter(s => s.key).length;
    if (!wrong.length && boxes >= 3) ok(`page: Tab from ${from} goes box to box (${boxes} boxes in 12 presses, no ruler or tick)`);
    else bad(`page: Tab from ${from} stopped on ${JSON.stringify(wrong.map(s => s.label))}, ${boxes} boxes in 12 presses`);
  }
  await run(`document.activeElement?.blur(); return 1;`);
  if (errors.length) errors.forEach(e => bad("page: " + e)); else ok("page: no script errors, failed requests or console errors");
  ws.close();
} catch (e) { bad("page: " + e.message); }
finally { chrome.kill(); await sleep(500); rmSync(profile, { recursive: true, force: true }); }

console.log(`time  page: ${secs(t0)}`);
console.log(`time  total: ${secs(started)}`);
console.log(failed ? `${failed} check(s) failed` : "all checks passed");
process.exit(failed ? 1 : 0);
