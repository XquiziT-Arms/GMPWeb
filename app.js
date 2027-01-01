// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// GMP Web: draws the load the server's GMP holds, and sends each change back. GMP does every calculation.

const $ = id => document.getElementById(id);
const el = (tag, props = {}, ...kids) => {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (v == null || v === false) continue;
    if (k === "class") e.className = v;
    else if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
    else if (k in e && typeof v !== "string") e[k] = v;
    else e.setAttribute(k, v === true ? "" : v);
  }
  for (const c of kids.flat()) if (c != null && c !== false) e.append(c);
  return e;
};
// base64 to bytes without a callback per byte (a PDF or a spreadsheet export can be many MB): the browser's own decoder
// where it has one, else a plain loop into the array (X-7)
const fromBase64 = s => {
  if (Uint8Array.fromBase64) return Uint8Array.fromBase64(s);
  const b = atob(s), out = new Uint8Array(b.length);
  for (let i = 0; i < b.length; i++) out[i] = b.charCodeAt(i);
  return out;
};
let uids = 0;
const uid = () => "u" + ++uids;   // a fresh element id for aria-labelledby / aria-describedby

let state = null;          // the load shown (the active tab), as the server last sent it
let queue = Promise.resolve();
const tabs = new Map();    // id → { header, changed, state } for every open load, in opening order
let info = {};             // /api/info
let project = null;        // /api/project: GMP's project (File ▸ Open Project..), { open, name, path, changed, colours }
const renderHooks = [];    // features draw their panels after each render: GMP.onRender(fn(state))

// ---------- talking to the server ----------

// An /api request in the static build, handed to the runtime by boot.js (__gmpBoot.api) instead of through the service
// worker, answered as the service worker would (sw.js response). null: fetch it (not the static build, not an /api
// request, GMP not running, or a redirect for the browser to follow).
async function direct(url, opts) {
  const api = window.__gmpBoot?.api;
  if (!api) return null;
  const q = new Request(url, opts), u = new URL(q.url), root = new URL("./", document.baseURI).pathname;
  if (u.origin !== location.origin) return null;
  const path = u.pathname.startsWith(root + "api/") ? u.pathname.slice(root.length - 1) : /^\/api\//.test(u.pathname) ? u.pathname : null;
  if (!path) return null;
  const get = q.method === "GET" || q.method === "HEAD";
  const a = await api({ method: q.method, path, query: u.search, type: q.headers.get("content-type"), body: get ? null : await q.arrayBuffer() });
  if (!a || a.notHost || (get && a.status >= 300 && a.status < 400)) return null;
  const headers = { "content-type": a.type || "application/octet-stream" };
  if (a.file) headers["content-disposition"] = `attachment; filename*=UTF-8''${encodeURIComponent(a.file)}`;   // sw.js's
  return new Response(a.status === 204 || a.status === 304 ? null : a.body, { status: a.status, headers });
}

async function call(method, url, body) {
  const opts = { method, headers: {} };
  if (body instanceof FormData) opts.body = body;
  else if (body !== undefined) { opts.body = JSON.stringify(body); opts.headers["content-type"] = "application/json"; }
  const r = await direct(url, opts) ?? await fetch(url, opts);
  const text = await r.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = { error: text }; }
  if (r.status === 401 && data?.login) location.assign("/login");   // the server's password (05 M8): the login cookie ran out
  if (!r.ok) { const e = new Error(data?.error || `${r.status} ${r.statusText}`); e.status = r.status; e.data = data; throw e; }
  return data;
}

// Changes go one at a time, in the order made. A 409 is a question the server asks (GMP's ConfirmAsync): with ask it is
// handed back as the rejection for the caller to put to the user, otherwise shown as a notice like other errors.
// The page answers at once, before the change's turn comes: a busy cursor and spinner (wait), the results dimmed while they
// are worked out again (recalc: false for a change that leaves them as they are), and predict, the page's guess drawn
// straight away (a tab gone, added or picked). The guess is drawn again after every render until the change's own answer
// is shown; an error drops it, and the render that follows puts the page back as the state says.
function change(path, body, { ask = false, recalc = true, predict = null } = {}) {
  if (!state) return;
  const id = state.id;
  let question = null;
  const done = wait(recalc);
  changing.push(id);
  if (recalc) setText($("status"), "Calculating…");
  const guess = predict && { id, draw: predict };
  if (guess) { predictions.add(guess); drawGuess(guess); }
  let out = true;
  const over = () => { if (!out) return; out = false; predictions.delete(guess); changing.splice(changing.indexOf(id), 1); done(); };
  queue = queue.then(async () => {
    setText($("status"), "Calculating…");
    try { const s = await call("POST", `api/s/${id}/${path}`, body ?? {}); over(); show(s); }
    catch (e) {
      over();
      if (ask && e.status === 409) { question = e; setText($("status"), ""); if (guess && state) render(); return; }
      failed(e); if (state) render();
    }
  });
  return queue.then(() => { if (question) throw question; });
}

// The page's busy look: a progress cursor and the spinner by the results' tab strip while any wait is open, the results
// dimmed while a change that recalculates them is out. wait() opens one and returns the function that closes it (once).
let waiting = 0, recalcs = 0;
const changing = [];   // the loads (ids) of the changes out, one entry per change
const predictions = new Set();
function wait(recalc = false) {
  waiting++; if (recalc) recalcs++;
  paintBusy();
  const done = () => {
    if (!done.live) return;
    done.live = false; waiting--; if (recalc) recalcs--;
    paintBusy();
  };
  done.live = true;
  return done;
}
// .results's working and recalc say so (no style hangs on them); the spinner's and the dimming's classes go on the
// elements themselves: the results' parts, a measurement tab's cells (a sent one stays clear) and chart
function paintBusy() {
  const res = document.querySelector(".results"), working = waiting > 0 || !!state?.results?.computing, dim = recalcs > 0;
  document.documentElement.classList.toggle("busy", waiting > 0);
  res?.classList.toggle("working", working);
  res?.classList.toggle("recalc", dim);
  res?.querySelector("#appendix > .tabstrip")?.classList.toggle("working", working);
  for (const k of res?.children ?? []) if (!k.classList.contains("appendix")) k.classList.toggle("awaiting", dim);
  for (const k of res?.querySelectorAll(".tabpage .measure td, .tabpage .mchart") ?? []) k.classList.toggle("awaiting", dim && !k.classList.contains("sent"));
}
function drawGuess(g) {
  if (state?.id !== g.id) return;
  try { g.draw(); } catch (e) { console.warn(e); }
}

// GMP's PromptWindow strings (/api/info prompt) with English fallbacks while the info hasn't loaded.
function prompts() {
  return { title: "GRTMultiPlatform", saveChanges: 'Save the changes to "{0}"?', save: "Save", dontSave: "Don't save", refreshYes: "Reload",
    replace: "Replace", saveAs: "Save as…", saveProject: "Save Project changes", saveAsProject: "Save this window as Project…",
    cancel: info?.cancel || "Cancel", ...(info?.prompt || {}) };
}

function failed(e) {
  if (e.status === 404 && state && /no longer open/.test(e.message)) { tabs.delete(state.id); state = null; pickTab(null); }
  notice(e.message, true);
}

// A fresh picture of a load from the server: shown when it is the active tab, kept otherwise. Only openWith adds a tab
// (opening): a late answer for a load closed meanwhile (a queued change, a re-read) doesn't bring its tab back (F-3).
function show(s, opening = false) {
  if (!opening && !tabs.has(s.id)) return;
  const t = tabs.get(s.id) || { };
  t.header = s.header; t.changed = s.changed; t.loadsFile = s.loadsFile; t.modelTag = !!s.modelTag; t.state = s;
  tabs.set(s.id, t);
  if (!state || state.id === s.id) {
    state = s;
    if (s.kolbeList) setTimeout(() => GMP.openBnp1Powders?.(), 0);   // 0.1.412: the load asked for the Kolbe powders list
    followTabModel();
    if (location.hash.slice(1) !== s.id) history.replaceState(null, "", "#" + s.id);
    render();
  } else renderTabs();
  for (const n of s.notices || []) notice(n);
  if (s.verifyNote) tellVerify(s.verifyNote);
  if (s.pending) reread(s.id);
}

// GMP 0.1.416's "User verified values" note (TellUnverifiedAsync): an opened load, or a new one whose components are all
// picked, has values not user verified yet. Its box ticked = not again (a server pref). Files dropped together get one
// note, the last one's: verifyHold keeps it while they open.
let verifyHold = null;
function tellVerify(note) {
  if (verifyHold) { verifyHold.note = note; return; }
  setTimeout(async () => {
    if ((await askTool(note)).checked) await setVerifyNotice(false);
  }, 0);
}

// GMP's ToggleVerifyNoticeCommand (View ▸ Explain the "user verified" boxes), and the note's own box
async function setVerifyNotice(on) {
  try { Object.assign(info, await call("POST", "api/verify-notice", { on })); } catch (e) { failed(e); }
}

// The server's wait for the results ran out (05 M1: still calculating): the load is read again behind the queued
// changes until the results are in; one re-read per load at a time.
const rereading = new Set();
function reread(id) {
  if (rereading.has(id)) return;
  rereading.add(id);
  queue = queue.then(async () => {
    let s = null;
    try { if (tabs.has(id)) s = await call("GET", `api/s/${id}`); }
    catch { }   // a closed load: its next change says so
    rereading.delete(id);
    if (s) show(s);   // still pending: the next re-read is queued from here
  });
}

// Opens a load in a new tab and shows it.
// GMP's PromptWindow: a title, a question and a button per answer (Escape / ✕ = cancel). Resolves with the chosen
// answer's index, null when cancelled.
function ask(title, text, options) {
  return new Promise(resolve => {
    let answer = null;
    const id = uid();   // G-11: the dialog is named by its title and described by its question; G-12: the default answer has the focus
    const dlg = el("dialog", { class: "ask", "aria-labelledby": id, "aria-describedby": id + "t", onclose: () => { dlg.remove(); resolve(answer); } },
      el("header", {}, el("strong", { id }, title), el("button", { class: "flat", "aria-label": closeText(), onclick: () => dlg.close() }, "✕")),
      el("p", { id: id + "t" }, text),
      el("div", { class: "buttons" }, options.map((o, i) => el("button", { class: i === 0 ? "primary" : "", autofocus: i === 0, onclick: () => { answer = i; dlg.close(); } }, o))));
    document.body.append(dlg);
    dlg.showModal();
  });
}

// GMP's PromptWindow a tool asked through (ToolAsk in Tools.cs): its buttons, the first the default, the last what ✕ and
// Escape answer, and the "do not show again" box when it has one; resolves the pressed button's name and the box
function askTool(a) {
  return new Promise(resolve => {
    const buttons = a.buttons || [];
    let pressed = buttons[buttons.length - 1];
    const box = a.check ? el("input", { type: "checkbox" }) : null;
    // GMP's AskTextAsync (the Kolbe list's User line name and Ba): a one-line box, the first button (OK) sends its text
    const field = a.input != null ? el("input", { type: "text", value: a.input, spellcheck: "false",
      onkeydown: e => { if (e.key === "Enter") { e.preventDefault(); pressed = buttons[0]; dlg.close(); } } }) : null;
    const id = uid();
    if (field) field.setAttribute("aria-labelledby", id + "t");
    const dlg = el("dialog", { class: "ask", "aria-labelledby": id, "aria-describedby": id + "t", onclose: () => { dlg.remove(); resolve({ name: pressed?.name || "", checked: !!box?.checked, text: field?.value }); } },
      el("header", {}, el("strong", { id }, a.title), el("button", { class: "flat", "aria-label": closeText(), onclick: () => dlg.close() }, "✕")),
      el("p", { id: id + "t" }, a.text),
      a.list ? el("pre", { class: "ask-list", tabindex: "0" }, a.list) : null,   // GMP's ConfirmListAsync: the list in a read-only scroll box
      field,
      box ? el("label", { class: "check" }, box, " ", a.check) : null,
      el("div", { class: "buttons" }, buttons.map((b, i) => el("button", { class: i === 0 ? "primary" : "", autofocus: i === 0 && !field, onclick: () => { pressed = b; dlg.close(); } }, b.label))));
    document.body.append(dlg);
    dlg.showModal();
    if (field) { field.focus(); field.select(); }
  });
}

// GMP's EditTextAsync (PromptWindow with a text editor, or ShotNoteEditWindow for a note): a box over the text with
// OK / Cancel; resolves the text, null when cancelled. lines = GMP's multi-line editor. opts.password = GMP's
// AskPasswordAsync (a hidden one-line box, #193), opts.message = its text over the box.
function editText(title, text, lines = true, opts = {}) {
  return new Promise(resolve => {
    let answer = null;
    const box = lines
      ? el("textarea", { spellcheck: "false", rows: "10", onkeydown: e => { if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) ok(); } }, text ?? "")
      : el("input", { type: opts.password ? "password" : "text", value: text ?? "", spellcheck: "false", autocomplete: opts.password ? "off" : null,
          onkeydown: e => { if (e.key === "Enter") { e.preventDefault(); ok(); } } });
    const ok = () => { answer = box.value; dlg.close(); };
    const id = uid();
    box.setAttribute("aria-labelledby", id);
    const dlg = el("dialog", { class: "ask edit" + (lines ? " lines" : ""), "aria-labelledby": id, onclose: () => { dlg.remove(); resolve(answer); } },
      el("header", {}, el("strong", { id }, title), el("button", { class: "flat", "aria-label": closeText(), onclick: () => dlg.close() }, "✕")),
      opts.message ? el("p", {}, opts.message) : null,
      box,
      el("div", { class: "buttons" }, el("button", { onclick: () => dlg.close() }, info.cancel || "Cancel"), el("button", { class: "primary", onclick: ok }, info.ok || "OK")));
    document.body.append(dlg);
    dlg.showModal();
    box.focus();
    if (!lines) box.select();
  });
}

async function openWith(promise) {
  try {
    const s = await promise;
    state = null;
    show(s, true);
    if (project?.open) refreshProject();
  } catch (e) { failed(e); }
  loadRecent();   // an open puts the file on top of Last opened..; a failed one from the list may have dropped it
}

// GMP's restart in place (a language change, Edit database's copy or an update): the page starts
// again, after `before`. In the static build not while what changed couldn't be stored (boot.js's unstored, from the
// runtime's answer to the last change; GMP's could-not-save notice is up): a reload would lose it.
async function restartPage(before) {
  if (window.__gmpBoot?.unstored) return;
  await before?.();
  location.reload();
}

// View ▸ Change GUI language.. (GMP's ChooseLanguageAsync): the choice is saved on the server and GMP's alert asks for
// the restart in the new language; Restart now rebuilds the loads there and the page starts again.
let languages = [];
async function loadLanguages() { try { languages = await call("GET", "api/languages"); } catch { languages = []; } }
async function chooseLanguage(code) {
  try {
    const r = await call("POST", "api/language", { code });
    loadLanguages();
    if (r.failed) { await ask(r.title, r.text, [r.button]); return; }
    if (await ask(r.title, r.text, [r.restart, r.later]) === 0) { await call("POST", "api/restart"); await restartPage(); }
  } catch (e) { failed(e); }
}

// File ▸ Last opened.. (GMP's Recent list, kept by the server)
let recent = [];
// File ▸ Recently used projects.. (GMP 0.1.397, #255): the projects opened or saved, newest first, kept by the server
let recentProjects = [];
async function loadRecent() {
  try { recent = await call("GET", "api/recent"); } catch { recent = []; }
  try { recentProjects = await call("GET", "api/recent-projects"); } catch { recentProjects = []; }
}
function openRecent(path) { openWith(call("POST", "api/recent/open", { path })); }

async function refresh(id = state?.id) {
  if (!id) return;
  try { show(await call("GET", `api/s/${id}`)); } catch (e) { failed(e); }
}

function pickTab(id) {
  const t = id && tabs.get(id);
  state = t?.state || null;
  if (state) history.replaceState(null, "", "#" + state.id);
  else history.replaceState(null, "", location.pathname);
  followTabModel();   // GMP 0.1.393 (#260): with This tab only the Model button and panel follow the tab
  render();
  if (t && !t.state) refresh(id);
}

// Closing a load like GMP's ConfirmCloseAsync: a changed load asks AskSaveChangesAsync's "Save the changes to "{0}"?" with
// Save / Don't save / Cancel (PromptWindow with the app title); Save closes only when the save went through, ✕ / Escape keep it.
async function closeTab(id) {
  const t = tabs.get(id);
  if (!t) return;
  if (t.changed) {
    const p = prompts();
    const a = await ask(p.title, p.saveChanges.replace("{0}", t.header), [p.save, p.dontSave, p.cancel]);
    if (a === 0 ? !await save(false, id) : a !== 1) return;
    if (!tabs.has(id)) return;
  }
  tabs.delete(id);
  call("DELETE", `api/s/${id}`).then(() => { if (project?.open) refreshProject(); }).catch(() => {});
  if (state?.id === id) pickTab([...tabs.keys()].pop() || null);
  else renderTabs();
}

// GMP's tab header (MainWindow's ItemTemplate): the file icon, the title trimmed with an ellipsis, in the danger colour while the
// load has unsaved changes (#135), the ✕; the tooltip is the load's file like GMP's Document.Path, the red title's own tip says
// "unsaved changes" and so does the tab's name for a screen reader (GMP 0.1.338's TabTip / TabName).
// a tab's accessible name like GMP's TabName: the title, "(unsaved changes)" while changed (0.1.338), ", Kolbe's model" with
// the Kolbe tag (0.1.393, #260)
const tabName = t => (t.changed && info.tabUnsaved ? `${t.header || "…"} (${info.tabUnsaved})` : t.header || "…")
  + (t.modelTag ? ", " + T("Label_Bnp1Model", "Kolbe's model") : "");
function renderTabs() {
  $("tabrow").hidden = false;
  $("projtab").hidden = !project?.open;
  if (project?.open) { $("projtab").textContent = T("Title_Project", "PROJECT") + " " + project.name; $("projtab").title = project.path; }
  const selected = [...$("tabs").querySelectorAll(".tab.on")].map(t => t.dataset.id)[0];
  const focused = document.activeElement?.closest?.("#tabs .tab[data-id]")?.dataset.id;
  // the WAI-ARIA tabs pattern: one tab stop (the selected tab), arrows move along the row, Enter / Space pick (tabKeys);
  // the tab is named by its title only; the ✕ is a pointer target kept out of the tab order and the accessibility tree (no
  // control inside a tab, 01 W-2: a plain span, not a button): Delete or the tab's context menu (Shift+F10 / the menu key,
  // with GMP's Close) close it by keyboard
  $("tabs").replaceChildren(...[...tabs.entries()].map(([id, t]) =>
    el("span", { class: "tab" + (state?.id === id ? " on" : "") + (project?.open ? " project" : ""), role: "tab", "aria-selected": String(state?.id === id), "data-id": id,
      id: "tab-" + id, ...((t.changed && info.tabUnsaved) || t.modelTag ? { "aria-label": tabName(t) } : { "aria-labelledby": "tab-" + id + "-t" }), "aria-controls": "main", tabindex: state?.id === id ? "0" : "-1",
      title: t.loadsFile ? (info.loads ? info.loads + "/" : "") + t.loadsFile : "",
      onclick: () => pickTab(id), oncontextmenu: e => { e.preventDefault(); tabMenu(e, id); } },
      fileIcon(),
      el("span", { class: "t" + (t.changed ? " changed" : ""), id: "tab-" + id + "-t", title: t.changed && info.tabUnsaved || null },
        t.header || "…"),
      // GMP's ModelTag (#260): "Kolbe" on every tab running Kolbe's model (since 0.1.431, whatever the other tabs run)
      ...(t.modelTag ? [el("span", { class: "mtag", "aria-hidden": "true", title: T("Label_Bnp1Model", "Kolbe's model") }, T("Model_TabTag", "Kolbe"))] : []),
      el("span", { class: "x", "aria-hidden": "true", onclick: e => { e.stopPropagation(); closeTab(id); } }, "✕"))));
  if (!$("tabs").querySelector('[tabindex="0"]')) $("tabs").querySelector(".tab[data-id]")?.setAttribute("tabindex", "0");
  $("main").setAttribute("role", "tabpanel");
  if (state) $("main").setAttribute("aria-labelledby", "tab-" + state.id); else $("main").removeAttribute("aria-labelledby");
  if (focused) (document.getElementById("tab-" + (tabs.has(focused) ? focused : state?.id)) || $("tabs").querySelector(".tab[data-id]"))?.focus();
  layoutTabs(selected !== state?.id);   // a new selection scrolls into view, as GMP's IsSelected change does
}
// the load tabs' keys (G-04): Left / Right / Home / End move the focus, Enter / Space pick the focused tab, Ctrl+PageUp /
// Ctrl+PageDown pick the previous / next load, Delete closes the focused one, Shift+F10 / the menu key open its context menu
function tabKeys(e) {
  const items = [...$("tabs").querySelectorAll(".tab[data-id]")], at = e.target.closest?.(".tab[data-id]");
  if (!items.length) return;
  const move = t => { for (const i of items) i.tabIndex = i === t ? 0 : -1; t.focus(); };
  if (e.ctrlKey && (e.key === "PageDown" || e.key === "PageUp")) {
    const i = items.findIndex(t => t.dataset.id === state?.id), n = items[(i + (e.key === "PageDown" ? 1 : -1) + items.length) % items.length];
    pickTab(n.dataset.id); document.getElementById(n.id)?.focus();
  } else if (!at || e.ctrlKey || e.altKey || e.metaKey) return;
  else if (e.key === "ArrowRight" || e.key === "ArrowLeft") move(items[(items.indexOf(at) + (e.key === "ArrowRight" ? 1 : -1) + items.length) % items.length]);
  else if (e.key === "Home" || e.key === "End") move(items[e.key === "Home" ? 0 : items.length - 1]);
  else if (e.key === "Enter" || e.key === " ") pickTab(at.dataset.id);
  else if (e.key === "Delete") closeTab(at.dataset.id);
  else if (e.key === "ContextMenu" || e.key === "F10" && e.shiftKey) { const r = at.getBoundingClientRect(); tabMenu({ clientX: r.left, clientY: r.bottom + 2 }, at.dataset.id); }
  else return;
  e.preventDefault(); e.stopPropagation();
}
function fileIcon() {
  const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  svg.setAttribute("viewBox", "0 0 24 24"); svg.setAttribute("class", "fi"); svg.setAttribute("aria-hidden", "true");
  const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
  path.setAttribute("d", "M6,2 H14 L20,8 V22 H6 Z M14,3.5 V8 H18.5 Z"); path.setAttribute("fill-rule", "evenodd");   // GMP's IconFile
  svg.append(path);
  return svg;
}

// GMP's ShrinkTabPanel (#114): one row that never wraps. When the headers don't fit, the widest shrink to an equal share of the
// room (the narrow ones keep their size) and their titles trim, but no tab gets narrower than it would be with the "No name"
// title; past that the row scrolls: the wheel, the bar under the tabs, and the selected tab is scrolled into view (a resize keeps
// it in view unless it was scrolled out already).
let tabsView = 0;
const measureCtx = document.createElement("canvas").getContext("2d");
function textWidth(text, like) {
  const cs = getComputedStyle(like);
  measureCtx.font = `${cs.fontStyle} ${cs.fontWeight} ${cs.fontSize} ${cs.fontFamily}`;
  return measureCtx.measureText(text).width;
}
// GMP's Cap: the largest width each header may take so they all fit in room
function tabCap(natural, room) {
  if (natural.reduce((a, b) => a + b, 0) <= room) return Infinity;
  const sorted = [...natural].sort((a, b) => a - b);
  for (let k = 0; k < sorted.length; k++) {
    const share = room / (sorted.length - k);
    if (sorted[k] > share) return share;
    room -= sorted[k];
  }
  return Infinity;
}
function layoutTabs(reveal) {
  const row = $("tabs"), items = [...row.querySelectorAll(".tab[data-id]")];
  if (!items.length) { tabsView = 0; return; }
  for (const t of items) t.style.width = "";
  const natural = items.map(t => t.getBoundingClientRect().width);
  const cs = getComputedStyle(row), gap = parseFloat(cs.columnGap) || 0, padL = parseFloat(cs.paddingLeft) || 0, padR = parseFloat(cs.paddingRight) || 0;
  // the list holds the tabs only (01 W-2): the project's name and "+" sit beside it in the row, so its room is what they leave
  const strip = row.parentElement, scs = getComputedStyle(strip), sgap = parseFloat(scs.columnGap) || 0;
  const beside = [...strip.children].filter(c => c !== row && !c.hidden).reduce((w, c) => w + c.getBoundingClientRect().width + sgap, 0);
  const room = strip.clientWidth - (parseFloat(scs.paddingLeft) || 0) - (parseFloat(scs.paddingRight) || 0) - beside - padL - padR - gap * (items.length - 1);
  const cap = tabCap(natural, room);
  const noName = info.noName || "No name";
  items.forEach((t, i) => {
    const title = t.querySelector(".t"), titleW = title.getBoundingClientRect().width;
    const min = natural[i] - titleW + textWidth(noName, title);   // GMP's MinWidthOf with MinTitle
    t.style.width = Math.min(natural[i], Math.max(cap, min)) + "px";
  });
  const sel = items.find(t => t.classList.contains("on"));
  const view = row.getBoundingClientRect();
  const edges = t => { const r = t.getBoundingClientRect(); const left = r.left - view.left + row.scrollLeft; return [left, left + r.width]; };
  const inView = t => { if (!t) return false; const [l, r] = edges(t); return l >= row.scrollLeft - 0.5 && r <= row.scrollLeft + row.clientWidth + 0.5; };
  const keep = reveal || row.clientWidth !== tabsView && inView(sel);
  tabsView = row.clientWidth;
  if (keep && sel) {
    const [left, right] = edges(sel);
    const end = sel === items[items.length - 1] ? row.scrollWidth : right + padR;
    if (left - padL < row.scrollLeft) row.scrollLeft = left - padL;
    else if (end > row.scrollLeft + row.clientWidth) row.scrollLeft = end - row.clientWidth;
  }
}
function hookTabScroll() {
  const row = $("tabs");
  // a wheel over the row scrolls it like GMP's OnPointerWheelChanged: wheel down or a trackpad swipe left scrolls right
  row.addEventListener("wheel", e => {
    if (row.scrollWidth <= row.clientWidth) return;
    row.scrollLeft += (e.deltaY + e.deltaX) * (e.deltaMode === 1 ? 48 : e.deltaMode === 2 ? row.clientWidth : 1);
    e.preventDefault();
  }, { passive: false });
  // the layout may show or hide the scroll bar under the row, which resizes the row again: lay out on the next frame
  // the list is as wide as its tabs (01 W-2): the row around it tells when the window gives it more room
  let stripView = 0;
  const ro = new ResizeObserver(() => requestAnimationFrame(() => {
    const sw = row.parentElement.clientWidth;
    if (row.clientWidth !== tabsView || sw !== stripView) { stripView = sw; layoutTabs(false); }
  }));
  ro.observe(row); ro.observe(row.parentElement);
}

// GMP's TabSlideDrag on the load tabs (MainWindow.TabDrag → MoveTab): the dragged tab takes the dropped-on tab's place, the
// server keeps the order (session file, project), the row re-reads it and the dragged tab is the selected one as after GMP's press
function hookTabDrag() {
  GMP.tabDrag($("tabs"), { item: ".tab[data-id]", move: async (moved, taken) => {
    const id = moved.dataset.id;
    try {
      const order = await call("POST", "api/sessions/move", { id, taken: taken.dataset.id });
      const kept = new Map(tabs);
      tabs.clear();
      for (const s of order) tabs.set(s.id, kept.get(s.id) || { header: s.header, changed: s.changed, loadsFile: s.loadsFile, modelTag: !!s.modelTag });
      pickTab(id);
      if (project?.open) refreshProject();
    } catch (e) { failed(e); }
  } });
}

// GMP's tab context menu (MenuModel.Tab, MainWindow's DockPanel.ContextMenu) with its texts (07 rows 98-102); Show the
// file in its folder only in GMP Web on this computer (the server's file manager)
function tabMenu(e, id) {
  const fill = {
    Cmd_NewTab: { run: newLoad },
    Cmd_CreateCopy: { run: () => createCopy(id, false) },
    Cmd_CreateCopyWithAttachments: { run: () => createCopy(id, true) },
    Cmd_ShowFileOnDisk: { run: () => showOnDisk(`api/s/${id}/show-on-disk`), hidden: () => !info?.loadsFolderMenu, enabled: () => !!tabs.get(id)?.loadsFile },
    Cmd_CloseTab: { run: () => closeTab(id) },
  };
  popup(e.clientX, e.clientY, modelItems(info?.menus?.tab).map(it => it === "-" ? it : { ...it, ...fill[it.text] }));
}
function createCopy(id, withAttachments) { return openWith(call("POST", `api/s/${id}/copy`, { withAttachments })); }
// GMP's ShowOnDisk / ShowProjectOnDisk: the server opens its file manager on the file (this computer only)
async function showOnDisk(url) { try { await call("POST", url); } catch (e) { failed(e); } }

// A notice closes by itself after a time that grows with its text (an error stays at least 30 s), paused while the pointer
// or the focus is on it; at most three stack, the oldest goes first.
function notice(text, err) {
  const n = el("div", { class: "notice" + (err ? " err" : "") }, text,
    el("button", { "aria-label": closeText(), onclick: () => n.remove() }, "✕"));
  const box = $("notices");
  box.append(n);
  while (box.children.length > 3) box.firstElementChild.remove();
  const ms = Math.max(err ? 30000 : 0, 12000 + 60 * n.textContent.length);
  let timer = 0;
  const stop = () => clearTimeout(timer);
  const start = () => { stop(); timer = setTimeout(() => n.remove(), ms); };
  n.addEventListener("mouseenter", stop);
  n.addEventListener("focusin", stop);
  n.addEventListener("mouseleave", () => { if (!n.contains(document.activeElement)) start(); });
  n.addEventListener("focusout", e => { if (!n.contains(e.relatedTarget) && !n.matches(":hover")) start(); });
  start();
}

// ---------- the page ----------

function render() {
  const s = state;
  $("main").hidden = !s;
  $("infobar").hidden = !s || !inspectorOn();   // GMP's #131: off gives the line's room to the panels
  if (!s) clearInfo();
  const backToEmpty = !s && $("empty").hidden;   // the start screen comes back (the last tab closed): its list is read again (F-8)
  $("empty").hidden = !!s;
  if (backToEmpty) listLoads();
  for (const b of ["undo", "redo", "axis-travel", "axis-time"]) $(b).disabled = !s;
  renderTabs();
  renderMenus();
  updateToolbar();
  if (!s) { document.title = "GMP" + projectTitle(); $("loadtitle").textContent = "GMP"; for (const h of renderHooks) h(null); return; }

  document.title = `${s.changed ? "• " : ""}${s.header}${projectTitle()} – GMP`;
  $("loadtitle").textContent = s.header;   // 01 W-3: the page's heading is the open load's name
  $("undo").disabled = !s.canUndo;
  $("redo").disabled = !s.canRedo;

  const focus = keepFocus();
  for (const g of ["left", "projectile", "propellant", "compact"]) grid($("grid-" + g), s.grids[g]);
  $("measurenote").textContent = s.measureNote || "";
  results(s.results);
  chart(s.chart);
  for (const h of renderHooks) h(s);
  for (const g of predictions) drawGuess(g);   // changes still out keep their guess over the state shown
  paintBusy();
  focus();   // after everything is redrawn: the ladder, the chart and the appendix tabs are keyed too (G-09, G-10, G-25)
}

// Re-drawing replaces the inputs; put the cursor (and anything typed since) back where it was.
// The shown box of a key inside root (a dialog, or the page outside the dialogs): the compact and expert grids both hold
// every key, one of them hidden.
function visibleKey(root, key) {
  return [...root.querySelectorAll(`[data-key="${CSS.escape(key)}"]`)]
    .find(b => b.getClientRects().length && (root !== document || !b.closest("dialog"))) || null;
}
function keepFocus() {
  const a = document.activeElement;
  // a box, or a button in a box's row (its unit, ✓, fold…; Tab goes there next): found again by the row's box and the
  // button's place in the row
  const row = !a?.dataset?.key && a?.tagName === "BUTTON" ? a.closest("[data-ikey]") : null;
  const key = a?.dataset?.key ?? row?.querySelector("[data-key]")?.dataset.key;
  if (!key) return () => {};
  const nth = row ? [...row.querySelectorAll("button")].indexOf(a) : -1;
  const root = a.closest("dialog") || document;
  const typed = a.value !== a.dataset.orig ? a.value : null;
  const [start, end] = [a.selectionStart, a.selectionEnd];
  return () => {
    const b = visibleKey(root, key);
    if (!b) return;
    if (nth >= 0) { (b.closest("[data-ikey]")?.querySelectorAll("button")[nth] ?? b).focus(); return; }
    b.focus();
    if (typed != null) b.value = typed;
    try { if (start != null) b.setSelectionRange(start, end); } catch { }
  };
}

// GMP's FieldKeys (#69, #14) on the value boxes (the load grids' fields, the BNP1 Ba box, the calibration window's boxes):
// Enter commits the box and leaves it, so the box's change is sent as GMP's LostFocus binding writes (the focus goes nowhere,
// like GMP's Focus(null)); Enter again with nothing focused opens the same box again, selected, found by its key since a redraw
// replaces the element; any focus change forgets it. SelectOnClick: the first click into an unfocused box selects its value,
// so typing replaces it.
let committed = null;
function enterCommit(e) {
  if (e.ctrlKey || e.metaKey || e.altKey || e.shiftKey) return;
  e.preventDefault(); e.stopPropagation();
  committed = { key: e.target.dataset.key, root: e.target.closest("dialog") || document };
  e.target.blur();
}
function selectOnClick(box) {
  box.addEventListener("mousedown", e => {
    if (e.button !== 0 || document.activeElement === box || box.readOnly || box.disabled) return;
    e.preventDefault();
    box.focus();
    box.select();
  });
  // a tap (touch or pen): the browser may focus the box and place the cursor before any mousedown, so the tap that
  // brought the focus selects the value when it ends
  let tapped = false;
  box.addEventListener("pointerdown", e => { tapped = e.pointerType !== "mouse" && document.activeElement !== box; });
  box.addEventListener("click", () => {
    if (!tapped) return;
    tapped = false;
    if (!box.readOnly && !box.disabled && document.activeElement === box) box.setSelectionRange(0, box.value.length);
  });
}
document.addEventListener("focusin", () => { committed = null; });
document.addEventListener("keydown", e => {
  if (e.key !== "Enter" || e.ctrlKey || e.metaKey || e.altKey || e.shiftKey || !committed) return;
  const { key, root } = committed;
  committed = null;
  const a = document.activeElement;
  if (a && a !== document.body && a !== root) return;
  // the shown box of that key (the hidden mode's grid holds the same keys)
  const box = visibleKey(root, key);
  if (!box || box.tagName !== "INPUT" || box.disabled || box.readOnly || !(root === document || root.open)) return;
  e.preventDefault(); e.stopPropagation();
  box.focus();
  box.select();
});

// GMP 0.1.423 (PropertyGrid.Heading, Charlie): the three property panes' names at their top; the compact list has none.
// data-t-text: pageTexts puts the GUI language in when a load is drawn before /api/info is in
const PANE_NAMES = { "grid-left": ["Panel_Caliber", "Cartridge Properties"], "grid-projectile": ["Panel_Projectile", "Projectile Properties"],
  "grid-propellant": ["Panel_Propellant", "Propellant Properties"] };
function paneName(id) {
  const n = PANE_NAMES[id];
  if (!n) return null;
  const text = T(...n);
  return el("h2", { class: "pane-name", "data-t-text": n[0], title: text }, text);
}
function grid(box, rows) {
  box.replaceChildren(...[paneName(box.id), ...rows.map(r => row(r, box.id))].filter(Boolean));   // folded rows come back null
}
// a grid box's element ids (G-03): the compact and the expert grids hold the same keys, so the box id makes them unique
const gridId = (pre, key) => pre + "-" + String(key).replace(/\s+/g, "_");
// a glyph button is named by the title it shows (G-24)
const glyph = (props, text) => el("button", { ...props, "aria-label": props.title }, el("span", { "aria-hidden": "true" }, text));
// GMP's PropertyGrid (#15): the ruler, ★, ⓘ, ✎, tick / untick and Default are for the mouse, so Tab goes from box to box;
// Unlock stays in the chain because it stands in for the box (Charlie, 2026-12-26: Tab stopped on the ruler and the tick)
const MOUSE_ONLY = { tabindex: "-1" };

// 01 B-1: GMP's load-grid colours keep Gordon's look; what each means is said to screen readers through a hidden text
// per meaning (pageTexts), which the label / input points at with aria-describedby: red a pressure, green a temperature or
// the Sebert factor, gray a minor value, a row that does not apply (muted) or a value GMP works out (an info row)
const TONE_IDS = { Danger: "tone-danger", Good: "tone-good", Dim: "tone-dim", Muted: "tone-muted", Derived: "tone-derived" };
const TONE_EN = { Danger: "Shown in red: a pressure value.", Good: "Shown in green: a temperature or the Sebert factor.",
  Dim: "Shown in gray: a value of minor importance.", Muted: "Shown in gray: this value does not apply to this load.",
  Derived: "Shown in gray: calculated by GMP; it cannot be edited." };
function row(r, pre = "g") {
  switch (r.type) {
    case "section": return el("div", { class: "section" }, r.title);
    case "search": return el("div", { class: "search" },
      // GMP's SearchRow: the pick button, its context menu "Add to DB" = GMP's AddToDbCommand for the section (Features/AddToDb.cs)
      el("button", { title: (r.kolbe ? [r.text, r.reason].filter(Boolean).join("\n") : r.text) || null, onclick: () => r.kolbe ? GMP.openBnp1Powders?.() : openDb(r),   // 0.1.412: Kolbe's model: the pane's title opens the Kolbe powders list
        oncontextmenu: r.table ? e => { e.preventDefault(); popup(e.clientX, e.clientY, [{ label: info?.addToDb || "Add to DB", run: () => tool.open("addtodb", { table: r.table }) }]); } : null },
        r.text || "Choose…"),
      r.reason && !r.kolbe && el("span", { class: "reason" }, r.reason));   // with Kolbe's model the reason is GMP's hover tip, not a warning
    // GMP 1.1.73: r.warn (InfoRow.IsWarn) = the eff. case volume with a running Primer Impulse Jump added, in red
    case "info": return el("div", { class: "row info-row" + (r.warn ? " warn" : ""), title: inspectorOn() ? null : r.info || null, "data-info": r.info || null, "data-ikey": r.id },
      // 01 W-9: as a field's label; 01 B-1: a row without an editor (r.tool) is worked out by GMP, its gray label says so
      // to screen readers with GMP's Field_Tone_Derived (InfoRow.ToneHelp)
      el("span", { class: "label", title: inspectorOn() ? r.label : r.info || r.label, "aria-describedby": r.tool ? null : TONE_IDS.Derived }, r.label),
      // #206 (GMP's InfoRow.UnitInText, the guided seating depth's "0.382 in (+22%)"): the text carries its unit and spans the
      // value and unit columns, the ruler alone at its right like GMP's ruler icon
      ...(r.span
        ? [el("span", { class: "text span" }, el("span", {}, r.text),
            r.ruler ? el("button", { ...MOUSE_ONLY, class: "ruler", title: T("Field_ChangeUnit", "Change unit"), "aria-label": T("Field_ChangeUnit", "Change unit"), onclick: () => change("ruler", { key: r.id }) }, "⇄") : null)]
        : [el("span", { class: "text" }, r.text), unit(r.unit, r.ruler, r.id)]),
      el("span", { class: "mark" }, r.tool ? glyph({ ...MOUSE_ONLY, class: "star", title: info?.editTip || "Edit", onclick: () => GMP.tool.open(r.tool) }, "★") : null));
    case "field": return r.shown || !r.child ? field(r, pre) : null;
    case "bnp1": return bnp1Row(r, pre);
  }
}

// GMP's two BNP1 rows (Bnp1PowderViewModel, shown in BNP1 mode after Ba): the base choice saves at once; the Ba box commits
// on Enter / blur like GMP's LostFocus, an empty box drops the saved entry, a bad value marks the box with GMP's reason as
// its tooltip; the source note sits in the unit column in the derived colour.
function bnp1Row(r, pre) {
  const id = gridId(pre, "bnp1." + r.name);
  // GMP 0.1.391 (#258, PropertyGrid's bnp1differs row): "This load keeps its own Ba … (your powders: …)" wrapped in the derived
  // colour across the row, GMP's "Use …" button docked right = UseStoreBaCommand (one undo step)
  if (r.name === "differs")
    return el("div", { class: "row bnp1 differs", "data-ikey": "bnp1.differs" },
      el("span", { class: "note", id: id + "-n" }, r.text),
      el("button", { "aria-describedby": id + "-n", onclick: () => change("bnp1", { useStore: true }) }, r.button));
  // GMP 0.1.403 (#269, PropertyGrid's γ / n row): read-only text in the derived colour, GMP's GasTip on the whole row
  // GMP 0.1.412: the force and Qex rows beside it (kJ/kg), the same read-only text
  if (r.name === "gas" || r.name === "force" || r.name === "qex")
    return el("div", { class: "row bnp1 " + r.name, "data-ikey": "bnp1." + r.name, title: r.tip || null },
      el("span", { class: "label", id: id + "-l" }, r.label),
      el("span", { class: "text", role: "note", "aria-labelledby": id + "-l", "aria-description": r.tip || null }, r.text),
      el("span", { class: "unit" }, r.unit || ""), el("span", { class: "mark" }));
  // GMP 0.1.412: "calibrated with another heat loss or covolume" under the Ba rows, in the derived colour
  if (r.name === "settings")
    return el("div", { class: "row bnp1 differs settings", "data-ikey": "bnp1.settings" }, el("span", { class: "note" }, r.text));
  let input;
  if (r.name === "base")
    input = el("select", { "data-key": "bnp1.base", title: r.tip || null, onchange: e => change("bnp1", { base: +e.target.value }) },
      r.choices.map((c, i) => el("option", { value: String(i), selected: i === r.choice }, c)));
  else
    input = el("input", { type: "text", value: r.text ?? "", "data-key": "bnp1.ba", "data-orig": r.text ?? "", spellcheck: "false",
      title: r.tip || null, class: r.invalid ? "invalid" : null,
      onchange: e => change("bnp1", { ba: e.target.value }),
      onkeydown: e => {
        if (e.key === "Enter") return enterCommit(e);
        if (e.key === "Escape") { e.target.value = e.target.dataset.orig; e.target.blur(); }
      } });
  input.id = id;
  input.setAttribute("aria-labelledby", id + "-l");
  if (r.note) input.setAttribute("aria-describedby", id + "-n");
  if (r.invalid) input.setAttribute("aria-invalid", "true");
  return el("div", { class: "row bnp1" + (r.invalid ? " flagged" : ""), "data-ikey": "bnp1." + r.name },
    el("label", { class: "label", id: id + "-l", for: id, title: r.label }, r.label), el("span", { class: "value" }, input),
    el("span", { class: "unit note", id: id + "-n", title: r.note || null }, r.note || ""), el("span", { class: "mark" }));
}

function unit(text, ruler, key, before, id) {
  return el("span", { class: "unit", id: id || null }, before || null, ruler && text
    ? el("button", { ...MOUSE_ONLY, title: T("Field_ChangeUnit", "Change unit"), onclick: () => change("ruler", { key }) }, text)
    : text || "");
}

function field(f, pre) {
  const id = gridId(pre, f.key);   // the input; id-l its label text, id-u the unit, id-t the tip (G-03, G-18: the tip holds the measure state)
  // GMP 1.1.73 (FieldViewModel.Warning): a running Primer Impulse Jump's label is red, its tip says why
  const cls = ["row", "tone-" + (f.warn ? "Danger" : f.tone), f.child && "child", f.muted && "muted", f.flagged && "flagged",
    f.locked && "locked", f.measure && "m-" + f.measure].filter(Boolean).join(" ");
  const label = el("span", { class: "label", title: inspectorOn() ? f.label : f.info || f.label },
    f.hasChildren && el("button", { class: "fold", "aria-label": f.expanded ? T("Meas_Collapse", "Collapse") : T("Meas_Expand", "Expand"),
      "aria-expanded": String(!!f.expanded), onclick: () => change("toggle", { key: f.key }) }, f.expanded ? "▾" : "▸"),
    el("span", { id: id + "-l" }, f.label));

  let input;
  if (f.isChecked != null) {
    input = el("input", { type: "checkbox", checked: f.isChecked, disabled: f.muted || f.locked, "data-key": f.key,
      onchange: e => change("field", { key: f.key, checked: e.target.checked }) });
  } else if (f.choices) {
    input = el("select", { disabled: f.muted || f.locked, "data-key": f.key,
      onchange: e => change("field", { key: f.key, choice: +e.target.value }) },
      f.choices.map((c, i) => el("option", { value: String(i), selected: i === f.choice }, c)));
  } else if (f.standIn != null) {
    // GMP 0.1.301's stand-in (#199): the ladder Step size reads "Custom" while the load has custom steps; a click opens the
    // row's ★ (Loading ladder steps) like PropertyGrid's standin button
    input = el("button", { type: "button", class: "standin", "data-key": f.key, onclick: () => GMP.assist?.(f) }, f.standIn);
  } else {
    input = el("input", { type: "text", value: f.text ?? "", placeholder: f.placeholder, readOnly: f.locked,
      disabled: f.muted, "data-key": f.key, "data-orig": f.text ?? "", spellcheck: "false",
      onchange: e => change("field", { key: f.key, text: e.target.value }),
      onkeydown: e => {
        if (e.key === "Enter") return enterCommit(e);
        if (e.key === "Escape") { e.target.value = e.target.dataset.orig; e.target.blur(); }
      } });
    // GMP's PropertyGrid (#14): the first click into a number box selects its value, so typing replaces it; text boxes
    // keep the cursor where clicked (Charlie, 2026-12-26: the load boxes did not select their value as GMP's do)
    if (f.kind === "Number" || f.kind === "Integer") selectOnClick(input);
  }
  if (f.tip) input.title = f.tip;
  input.id = id;
  input.setAttribute("aria-labelledby", id + "-l");
  // 01 B-1: the measure state (red / orange / green) in words as well, with GMP's Field_Measure_Tip* texts, when the tip
  // holds something else (a problem or a load error comes first in GMP's tip; the OAL's CBTO note, GMP 0.1.433, comes before it)
  const mtext = f.measure && T({ Verified: "Field_Measure_TipVerified", Entered: "Field_Measure_TipEntered" }[f.measure] || "Field_Measure_Tip", "");
  const mstate = mtext && !(f.tip || "").includes(mtext) ? mtext : "";
  // 01 B-1: the label's colour in words (GMP's FieldViewModel.ToneHelp): a row that does not apply, else its tone
  // (a warning's red is said by its tip: GMP's ToneHelp is null then)
  const tone = f.muted ? TONE_IDS.Muted : f.warn ? null : TONE_IDS[f.tone];
  const described = [f.unit && id + "-u", f.tip && id + "-t", mstate && id + "-s", tone].filter(Boolean).join(" ");
  if (described) input.setAttribute("aria-describedby", described);
  if (f.flagged) input.setAttribute("aria-invalid", "true");

  let mark = el("span", { class: "mark" });
  const extras = [];
  if (f.assist) extras.push(glyph({ ...MOUSE_ONLY, class: "star", title: info?.assistTip || "Assistant", onclick: () => GMP.assist?.(f) }, "★"));
  if (f.infoWindow) extras.push(glyph({ ...MOUSE_ONLY, title: info?.infoTip || "Information", onclick: () => GMP.infoWindow?.(f) }, "ⓘ"));
  if (f.edit) extras.push(glyph({ ...MOUSE_ONLY, title: info?.editTip || "Edit", onclick: () => GMP.editField?.(f) }, "✎"));
  // GMP's UnlockJumpAsync: the Info - Primer Impulse Jump window (js/dokuwin.js) asks first; only the jump field has an unlock
  if (f.canUnlock) mark = el("span", { class: "mark" }, glyph({ title: f.unlockTip || T("Field_Unlock_Tip", "Unlock"), onclick: () => GMP.gjump?.(f) }, "🔒"));
  // GMP's tick / untick buttons with GMP's Field_Measure_Confirm / Unconfirm tips (#194)
  else if (f.measure && f.measure !== "Verified") mark = el("span", { class: "mark" }, glyph({ ...MOUSE_ONLY, class: "tick",
    title: info?.measureConfirm || "Mark as verified", onclick: () => change("measure", { key: f.key, checked: true }) }, "✓"));
  else if (f.measure === "Verified") mark = el("span", { class: "mark" }, glyph({ ...MOUSE_ONLY, class: "untick",
    title: info?.measureUnconfirm || "Take the verification back", onclick: () => change("measure", { key: f.key, checked: false }) }, "✕"));

  if (extras.length) mark.prepend(...extras);
  // GMP's PropertyGrid "Default" button (CanUseStandard: a standard-value field holding its own value): back to the standard,
  // docked in the unit column before the unit text as in GMP
  const std = f.canStandard && el("button", { ...MOUSE_ONLY, class: "standard", title: info?.fieldDefaultTip || "Use the standard value again",
    onclick: () => change("standard", { key: f.key }) }, info?.fieldDefault || "Default");
  return el("div", { class: cls, "data-info": f.info || null, "data-ikey": f.key }, label, el("span", { class: "value" }, input), unit(f.unit, f.ruler, f.key, std, id + "-u"), mark,
    f.tip && el("span", { id: id + "-t", hidden: true }, f.tip), mstate && el("span", { id: id + "-s", hidden: true }, mstate));
}

// GMP's info line (DocumentView.OnPointerMovedTunnel, #131): a row's help shows once the mouse has rested on the row for
// InfoSettle (500 ms); going to another row clears the line at once, moving within the shown row keeps it. Rows are told
// apart by key, so a redraw of the grids keeps the shown help.
const INFO_SETTLE = 500;
let infoMove = 0, infoKey = null;
const inspectorOn = () => info.inspector !== false;
function setInfoText(text) {
  $("infotext").textContent = text || "";
  $("infobar").classList.toggle("has", !!text);
}
function clearInfo() { infoMove++; infoKey = null; setInfoText(""); }
function infoPointerMoved(e) {
  const row = inspectorOn() ? e.target.closest?.(".row[data-info]") : null;
  if (!row) { clearInfo(); return; }
  const key = row.dataset.ikey, text = row.dataset.info;
  if (key === infoKey && $("infotext").textContent === text) return;
  infoKey = null; setInfoText("");
  const move = ++infoMove;
  setTimeout(() => { if (move === infoMove) { infoKey = key; setInfoText(text); } }, INFO_SETTLE);
}

// a live region's text set only when it changes: screen readers read every write out
function setText(node, text) { if (node.textContent !== text) node.textContent = text; }

function results(r) {
  const st = $("status");
  st.className = "status" + (r.error ? " err" : "");
  setText(st, r.error || (r.computing ? "Calculating…" : ""));
  document.querySelector(".results").classList.toggle("stale", !!r.stale && !r.computing);   // GMP dims the pane at half opacity

  // GMP shows the chosen summary markup (View → Choose which results are shown) instead of the standard lines.
  $("headline").replaceChildren(...[   // replaceChildren would print a null or "" as text
    r.model && el("div", { class: "model" }, r.model),
    ...(r.heading?.length ? r.heading.map(line => el("div", { class: "hline" + (line.rule ? " rule" : "") }, line.spans.map(sp =>
      el("span", { class: "hspan" + (sp.bold ? " b" : "") + (sp.italic ? " i" : "") + (sp.underline ? " u" : "") + (sp.highlight ? " hl" : ""),
        style: sp.size ? `font-size:${100 + sp.size * 15}%` : null }, sp.text))))
    : [el("div", { class: "title" }, r.title), ...[r.line1, r.line2].map(line => el("div", {}, line.map(p =>
      el("span", { class: "part" }, p.label ? `${p.label}: ` : "", el("i", {}, p.value), p.tail)))), el("hr")]),
    // GMP's big line: peak pressure and muzzle velocity, in the quantity's color. GMP 1.1.77: each value has its ruler,
    // shown while the mouse is over it (its place kept, so the line doesn't move); value + ruler are one target, as in the summary
    r.headline?.length ? el("div", { class: "big" }, r.headline.map(x =>
      el("span", { class: "k-" + x.kind }, `${x.label}: `, x.unit
        ? el("button", { type: "button", class: "uval", title: T("Field_ChangeUnit", "Change unit"), "data-key": "head:" + x.label,
            onclick: () => change("units", { key: "cycle:" + x.unit }) }, el("b", {}, x.value), el("i", { class: "ruler", "aria-hidden": "true" }, "⇄"))
        : el("b", {}, x.value)))) : null].filter(Boolean));

  // GMP 1.1.22's SummaryList: a row with a changeable unit is one target, the value and its ruler (shown while the
  // mouse is over the row): a hand, a tint, and a click cycles that result quantity's unit (ChangeResultUnit, as the
  // results menu's Change units ▸ does)
  const cols = [0, 1].map(c => r.summary.filter(x => (x.column ?? 0) === c));
  $("summary").replaceChildren(...cols.map(items => el("div", {}, items.map(x =>
    el("div", { class: "item k-" + x.kind }, el("span", {}, x.label + ":"), el("span", {}, x.unit
      ? el("button", { type: "button", class: "uval", title: T("Field_ChangeUnit", "Change unit"), "data-key": "sum:" + x.label,
          onclick: () => change("units", { key: "cycle:" + x.unit }) }, x.value, el("i", { class: "ruler", "aria-hidden": "true" }, "⇄"))
      : x.value))))));

  // GMP's warning block: a danger bar on the left, the pressure mark (hazard diamond over the maximum, the orange
  // triangle near it, the plain warning icon otherwise; app.css sizes it at twice the text, #248), the messages in red
  // the block is an alert (G-14): rewritten only when its messages change, so a redraw doesn't read them out again
  const msgs = $("messages"), said = r.pressureLevel + "\n" + r.messages.join("\n");
  msgs.hidden = !r.messages.length;
  if (msgs.dataset.said !== said) {
    msgs.dataset.said = said;
    msgs.replaceChildren(pressureMark(r.pressureLevel === "OverMax" ? "hazard" : r.pressureLevel === "NearMax" ? "warn" : "icon", 40),
      el("div", { class: "texts" }, r.messages.map(m => el("div", {}, m))));
  }

  // GMP's loading ladder: the order toggle, then one box per step across the width with the charge (no unit) and
  // the load ratio; the shown box in blue, the load's box outlined, the step's results on hover (#134: the orange
  // triangle near the max, the hazard diamond at or over it).
  $("ladder").replaceChildren(...(r.ladder.length ? [
    glyph({ class: "flat order", title: T("Ladder_OrderToggle", "Flip the order"), "data-key": "ladder-order", onclick: () => changeAll("ladder", { descending: !r.ladderDescending }) },
      r.ladderDescending ? "▤ ▼" : "▤ ▲"),
    // the steps are toggle buttons (G-09), the shown one pressed; the key keeps the focus over the redraw
    el("div", { class: "steps" }, r.ladder.map(x => el("button", {
      class: "step" + (x.isLoad ? " load" : "") + (x.selected ? " selected" : ""), title: x.tip || null, type: "button",
      "aria-pressed": String(!!x.selected), "data-key": "ladder-" + x.run,
      onclick: () => change("ladder", { run: x.run }) },
      el("div", { class: "amount" }, x.hazard ? pressureMark("hazard", 14) : x.caution ? pressureMark("warn", 14) : null,
        x.charge.split(" ")[0]),
      el("div", { class: "ratio" }, x.loadRatio))))] : []));

  // GMP's trace strip under the ladder: the overlaid file's name, then Avg, All and each curve's number; the picked one lit
  const t = r.trace;
  $("trace").replaceChildren(...(t ? [el("span", { class: "name", title: t.name }, t.name),
    el("div", { class: "picks", role: "listbox" }, t.choices.map((c, i) => el("button", { class: "pick" + (i === t.focus ? " on" : ""),
      role: "option", "aria-selected": i === t.focus, onclick: () => change("trace", { action: "focus", index: i }) }, c)))] : []));
}

// GMP's PressureMark (fixed colours, as in its drawing): the orange warning triangle with a "!" near the maximum
// pressure, the red hazard diamond with the skull over it; "icon" is its plain warning sign in the danger colour.
function pressureMark(kind, size) {
  const g = kind === "hazard"
    ? [sv("polygon", { points: "0.5,0.02 0.98,0.5 0.5,0.98 0.02,0.5", fill: "#E02020" }),
       sv("polygon", { points: "0.5,0.15 0.85,0.5 0.5,0.85 0.15,0.5", fill: "#fff" }),
       sv("line", { x1: .33, y1: .52, x2: .67, y2: .74, stroke: "#1A1A1A", "stroke-width": .07, "stroke-linecap": "round" }),
       sv("line", { x1: .67, y1: .52, x2: .33, y2: .74, stroke: "#1A1A1A", "stroke-width": .07, "stroke-linecap": "round" }),
       sv("ellipse", { cx: .5, cy: .42, rx: .14, ry: .13, fill: "#1A1A1A" }),
       sv("polygon", { points: "0.42,0.52 0.58,0.52 0.56,0.6 0.44,0.6", fill: "#1A1A1A" }),
       sv("ellipse", { cx: .45, cy: .43, rx: .035, ry: .04, fill: "#fff" }), sv("ellipse", { cx: .55, cy: .43, rx: .035, ry: .04, fill: "#fff" })]
    : kind === "warn"
    ? [sv("polygon", { points: "0.5,0.04 0.97,0.9 0.03,0.9", fill: "#F7A21B", stroke: "#7A4A00", "stroke-width": .04, "stroke-linejoin": "round" }),
       sv("polygon", { points: "0.45,0.34 0.55,0.34 0.53,0.66 0.47,0.66", fill: "#1A1A1A" }), sv("circle", { cx: .5, cy: .78, r: .055, fill: "#1A1A1A" })]
    : [sv("path", { d: "M12,2 L23,21 H1 Z M11,8 H13 V15 H11 Z M11,17 H13 V19 H11 Z", transform: "scale(0.0417)", fill: "var(--danger)", "fill-rule": "evenodd" })];
  return sv("svg", { class: "pmark " + kind, viewBox: "0 0 1 1", width: size, height: size, "aria-hidden": "true" }, g);
}

// ---------- the chart: pressure on the left axis, velocity on the right, as GMP draws it ----------

const SVG = "http://www.w3.org/2000/svg";
const sv = (tag, attrs = {}, ...kids) => {
  const e = document.createElementNS(SVG, tag);
  for (const [k, v] of Object.entries(attrs)) if (v != null) e.setAttribute(k, v);
  e.append(...kids.flat().filter(k => k != null));
  return e;
};
const num = v => (typeof v === "number" ? v : Number(v));

// A Catmull-Rom spline through the points as cubic Béziers (ScottPlot's smooth scatter)
function spline(xs, ys) {
  const n = xs.length;
  if (n < 3) return n ? `M${xs[0]} ${ys[0]}` + (n > 1 ? ` L${xs[1]} ${ys[1]}` : "") : "";
  let d = `M${xs[0]} ${ys[0]}`;
  for (let i = 0; i < n - 1; i++) {
    const x0 = xs[Math.max(i - 1, 0)], y0 = ys[Math.max(i - 1, 0)], x1 = xs[i], y1 = ys[i], x2 = xs[i + 1], y2 = ys[i + 1],
      x3 = xs[Math.min(i + 2, n - 1)], y3 = ys[Math.min(i + 2, n - 1)];
    d += ` C${x1 + (x2 - x0) / 6} ${y1 + (y2 - y0) / 6} ${x2 - (x3 - x1) / 6} ${y2 - (y3 - y1) / 6} ${x2} ${y2}`;
  }
  return d;
}

// The load screen's chart in the wide layout fills what the results pane leaves it (GMP's diagram takes the rest of its pane):
// drawn at the box's pixel size, and again when that changes. Narrower, it is drawn 640 × 330 and scaled to the column.
// The wide layout is app.css's page container query, which follows the GUI text factor: its rule sets --wide on the body.
const wideLayout = { get matches() { return getComputedStyle(document.body).getPropertyValue("--wide").trim() === "1"; } };
let chartDrawn = "";   // the box size the load screen's chart was drawn at ("" = the scaled default)
function chartFill() {
  const b = $("chart");
  return wideLayout.matches && b.clientWidth && b.clientHeight ? { w: b.clientWidth, h: Math.max(250, b.clientHeight) } : null;
}
const chartKey = fill => fill ? `${fill.w}x${fill.h}` : "";
new ResizeObserver(() => requestAnimationFrame(() => {
  if (state?.chart && chartKey(chartFill()) !== chartDrawn) chart(state.chart);
})).observe($("chart"));

// 07 gap 8, row 110: the server lays the diagram out with GMP's ResultsChartLayout at a pixel size and text factor (the
// frame, the label rows and sides, the thinned traces and energy squares depend on them). The load screen's chart asks
// for its box's size when the layout it has was made for another; the state's charts after that come at it.
let chartAsk = 0, chartAsked = "";
function chartWant(fill) { return { w: fill ? fill.w : 640, h: fill ? fill.h : 330, text: sizes().dia }; }
function chartRelayout(c, want) {
  const k = `${state?.id}:${want.w}x${want.h}@${want.text}`;
  if (!state || k === chartAsked) return;
  chartAsked = k;
  const my = ++chartAsk, id = state.id;
  call("GET", `api/s/${id}/chart?w=${want.w}&h=${want.h}&text=${want.text}`).then(d => {
    if (my !== chartAsk || state?.id !== id) return;
    state.chart = d;
    chart(d);
  }).catch(() => {});
}
// An export's diagram at its own pixel size (js/results.js, js/reports.js): the chart JSON laid out there, the session's
// size staying the screen's; null without a load
async function chartData(w, h) {
  if (!state?.chart) return null;
  return call("GET", `api/s/${state.id}/chart?w=${Math.round(w)}&h=${Math.round(h)}&text=${sizes().dia}&keep=false`);
}

let clipSeq = 0;

// Draws GMP's diagram for the chart state `c` into the page's chart box, or, with `size` = { w, h } in pixels, builds it at
// that size for a dialog or an export without touching the page; returns the SVG (null without a curve). What is drawn
// where is the server's layout (c.layout: ChartPainter's lines, squares, bands, markers and ScottPlot's frame and ticks).
function chart(c, size, opts) {   // opts.readout: a dialog chart's readout line (GMP's ChartView toolbar); no size = the load screen's chart
  const box = size ? null : $("chart");
  const fill = size ? null : chartFill();
  if (!size) {
    $("axis-travel").classList.toggle("on", c.axis === "Travel");
    $("axis-time").classList.toggle("on", c.axis === "Time");
    $("axis-travel").setAttribute("aria-pressed", String(c.axis === "Travel"));   // G-25
    $("axis-time").setAttribute("aria-pressed", String(c.axis === "Time"));
  }
  const readoutBox = opts?.readout ?? (size ? { textContent: "" } : $("chart-readout"));
  readoutBox.textContent = "";
  // x is the time or travel array itself when the state names it in xFrom (05 H1: sent once)
  const curves = c.curves.map(k => ({ ...k, x: (k.x ?? k[k.xFrom] ?? []).map(num), p: k.p.map(num), v: k.v.map(num), e: (k.e || []).map(num) }));
  const main = curves.find(k => k.isMain) || curves[0];
  const lay = c.layout;
  if (!size) {
    const want = chartWant(fill);
    if (lay && (lay.w !== want.w || lay.h !== want.h || lay.text !== want.text)) chartRelayout(c, want);
    else chartAsked = "";   // drawn at the size it wants: a later stale state asks again
  }
  if (!main || !main.x.length || !lay?.x || !lay.p) { box?.replaceChildren(el("p", { class: "dim" }, "No curve yet.")); if (box) chartDrawn = chartKey(fill); return null; }

  const W = lay.w, H = lay.h, f = lay.text;
  // ScottPlot's data area and ticks; without them (no fonts where the layout was made) GMP's usual margins and the ends
  const fr = lay.frame ?? { l: 58 * f, t: (lay.top || 10) + 4, r: W - (lay.e ? 116 : 58) * f, b: H - 40 * f, lw: 58 * f, rw: 58 * f, ew: lay.e ? 58 * f : 0, bh: 40 * f,
    tick: 12 * f, axis: 16 * f, mark: 12 * f, xt: lay.x.map(v => [v, String(+v.toPrecision(3))]), pt: [], vt: [], et: [] };
  const ranges = { p: lay.p, v: lay.v, e: lay.e };
  const scaleX = x => fr.l + (x - lay.x[0]) / (lay.x[1] - lay.x[0] || 1) * (fr.r - fr.l);
  const scaleY = r => y => fr.b - (y - r[0]) / (r[1] - r[0] || 1) * (fr.b - fr.t);
  const X = scaleX, P = scaleY(lay.p), V = lay.v ? scaleY(lay.v) : P, E = lay.e ? scaleY(lay.e) : P;
  const Y = { p: P, v: V, e: E, trace: P };
  const font = px => `font-size:${px}px`;

  const path = (xa, ya, fy) => {
    let d = "", pen = false;
    for (let i = 0; i < xa.length; i++) {
      if (!Number.isFinite(xa[i]) || !Number.isFinite(ya[i])) { pen = false; continue; }
      d += (pen ? "L" : "M") + X(xa[i]).toFixed(1) + " " + fy(ya[i]).toFixed(1);
      pen = true;
    }
    return d;
  };

  // The grid and ticks: ScottPlot's major ticks of the bottom and left axes as grid lines, each axis' labels at its side
  const tickLen = 4, inside = (v, r) => r && v >= Math.min(...r) - 1e-9 && v <= Math.max(...r) + 1e-9;
  const zones = sv("g", { class: "zones" });
  const grid = sv("g", { class: "grid" });
  for (const [v, label] of fr.xt) if (inside(v, lay.x)) grid.append(sv("line", { x1: X(v), x2: X(v), y1: fr.t, y2: fr.b }),
    sv("line", { x1: X(v), x2: X(v), y1: fr.b, y2: fr.b + tickLen }),
    sv("text", { x: X(v), y: fr.b + tickLen + 1, "text-anchor": "middle", "dominant-baseline": "hanging", style: font(fr.tick) }, label));
  for (const [v, label] of fr.pt) if (inside(v, lay.p)) grid.append(sv("line", { x1: fr.l, x2: fr.r, y1: P(v), y2: P(v) }),
    sv("line", { x1: fr.l - tickLen, x2: fr.l, y1: P(v), y2: P(v) }),
    sv("text", { x: fr.l - tickLen - 2, y: P(v), "text-anchor": "end", "dominant-baseline": "central", style: font(fr.tick) }, label));
  for (const [v, label] of fr.vt) if (inside(v, lay.v)) grid.append(sv("line", { x1: fr.r, x2: fr.r + tickLen, y1: V(v), y2: V(v) }),
    sv("text", { x: fr.r + tickLen + 2, y: V(v), "dominant-baseline": "central", style: font(fr.tick) }, label));
  for (const [v, label] of fr.et) if (inside(v, lay.e)) grid.append(sv("line", { x1: fr.r + fr.rw, x2: fr.r + fr.rw + tickLen, y1: E(v), y2: E(v) }),
    sv("text", { x: fr.r + fr.rw + tickLen + 2, y: E(v), "dominant-baseline": "central", style: font(fr.tick) }, label));
  grid.append(sv("rect", { x: fr.l, y: fr.t, width: fr.r - fr.l, height: fr.b - fr.t, fill: "none", stroke: "var(--line)" }));
  // Axis titles in the quantity's color, turned on the side axes and centred on their outer padding (ChartPainter.ApplyTheme)
  const midY = (fr.t + fr.b) / 2, pad = fr.axis / 2 + 3;
  const side = (x, rot, label, color) => sv("text", { x, y: midY, "text-anchor": "middle", "dominant-baseline": "central",
    transform: `rotate(${rot} ${x} ${midY})`, style: `fill:${color};${font(fr.axis)}` }, label);   // inline: app.css' .titles fill would win over an attribute
  const titles = sv("g", { class: "titles" },
    sv("text", { x: (fr.l + fr.r) / 2, y: fr.b + fr.bh - 3, "text-anchor": "middle", style: font(fr.axis) }, c.xLabel),
    side(fr.l - fr.lw + pad, -90, c.pressureLabel, "var(--pressure)"),
    lay.v ? side(fr.r + fr.rw - pad, 90, c.velocityLabel, "var(--velocity)") : null,
    lay.e ? side(fr.r + fr.rw + fr.ew - pad, 90, c.energyLabel || "", "var(--energy)") : null);

  // Everything inside the data area is clipped to it, as ScottPlot's plottables are
  const clip = `chart-clip-${++clipSeq}`;
  const defs = sv("defs", {}, sv("clipPath", { id: clip }, sv("rect", { x: fr.l, y: fr.t, width: fr.r - fr.l, height: fr.b - fr.t })));
  const inner = sv("g", { "clip-path": `url(#${clip})` });

  // The pressure zones under the Pmax lines in the preset's area colors (ChartPainter's area fill): above Pmax, Pmax −15 %
  // up to Pmax and Pmax −25 % up to Pmax −15 %, behind the grid and the curves
  for (const a of lay.areas || []) {
    const y1 = a.to == null ? fr.t : Math.max(fr.t, P(num(a.to))), y2 = Math.min(fr.b, P(num(a.from)));
    if (Number.isFinite(y1) && Number.isFinite(y2) && y2 > y1) zones.append(sv("rect", { x: fr.l, y: y1, width: fr.r - fr.l, height: y2 - y1, fill: `var(--${a.c})` }));
  }

  // The lines in ChartPainter's order: per curve pressure, velocity and energy (ladder steps 1 px at .45, the load's and
  // Compare's 2 px, Compare dashed), then the trace file's curves (the file's colour or GRT's automatic ones, splined
  // through the thinned points with the Hermite filter)
  const roleColor = { p: "var(--pressure)", v: "var(--velocity)", e: "var(--energy)" };
  for (const l of lay.lines) {
    const k = curves[l.i], trace = l.q === "trace";
    const xa = trace ? l.x.map(num) : k.x, ya = trace ? l.y.map(num) : k[l.q];
    inner.append(sv("path", { d: l.s ? spline(xa.map(X), ya.map(P)) : path(xa, ya, Y[l.q]), fill: "none",
      stroke: trace ? l.c : roleColor[l.q], "stroke-width": l.w, opacity: l.a === 1 ? null : l.a, "stroke-dasharray": l.d ? "6 4" : null,
      "stroke-linejoin": "round", "stroke-linecap": trace ? "round" : null, class: trace ? "trace" : null }));
    // GRT's 5×5 squares on the main curve's energy line (ChartSeries.EnergySquares, about 20 px apart)
    if (l.q === "e" && l.i === lay.squaresCurve) {
      const sq = sv("g", { fill: "var(--energy)" });
      for (const j of lay.squares) if (Number.isFinite(k.x[j]) && Number.isFinite(k.e[j]))
        sq.append(sv("rect", { x: X(k.x[j]) - 2.5, y: E(k.e[j]) - 2.5, width: 5, height: 5 }));
      inner.append(sq);
    }
  }
  // Pmax lines (the first solid in the danger color, the others dashed and fainter): the label at the left above its
  // line, or below it where the layout found no room (ChartView.BandLabelsBelow)
  const bands = sv("g", {}, c.bands.map((b, i) => {
    const y = P(num(b.p)), lb = lay.bands[i] || {};
    return sv("g", {}, sv("line", { x1: fr.l, x2: fr.r, y1: y, y2: y, stroke: "var(--danger)", "stroke-width": 1,
        "stroke-dasharray": lb.d ? "5 4" : null, opacity: lb.a === 1 ? null : lb.a }),
      sv("text", { class: "band", x: fr.l + 12, y: lb.below ? y + 3 : y - 3, "dominant-baseline": lb.below ? "hanging" : "auto", style: font(11 * f) }, b.label));
  }));
  inner.append(bands);
  // Markers: dotted vertical lines, the label above the plot in its row (ChartView.LabelRows); the value (Burnout's) just
  // inside the top edge. GMP 1.1.61 (FR-31): z1, z2 and 95 % (m.kind) have their own line colour and their label in it
  const rowPx = 18 * f;
  const marks = sv("g", {}, c.markers.map((m, i) => {
    const x = X(num(m.x));
    if (!Number.isFinite(x)) return null;
    const ink = m.kind ? `var(--mark-${m.kind})` : null;
    return sv("g", {}, sv("line", { x1: x, x2: x, y1: fr.t, y2: fr.b, stroke: ink ?? "var(--muted)", "stroke-dasharray": "1.5 3", "clip-path": `url(#${clip})` }),
      sv("text", { class: "mark", x, y: fr.t - 4 - (lay.rows[i] ?? 0) * rowPx, "text-anchor": "middle", style: font(fr.mark) + (ink ? `;fill:${ink}` : "") }, m.label),
      m.value ? sv("text", { class: "mark", x, y: fr.t + 3, "text-anchor": "middle", "dominant-baseline": "hanging", style: font(fr.mark) }, m.value) : null);
  }));
  // The legend appears only for the GRT curves and BNP1's heat loss note (#222: "HL 75%", a text line without a line
  // sample under the Compare entry), at the upper right like GMP's ScottPlot legend so it no longer covers the Pmax
  // absolute label; #226 (GMP 0.1.362): the note's lines split by "\n" ("HL 75%", then "Covolume" while Extras ▸ BNP1
  // covolume is on), one legend entry each like ChartPainter
  const legendOf = lay.lines.filter(l => l.legend);
  const noteLines = lay.note ? lay.note.split("\n") : [];
  const lw = 150 * f, lx = fr.r - 8 - lw;
  const legend = lay.legend ? sv("g", { class: "legend" },
    sv("rect", { x: lx, y: fr.t + 8, width: lw, height: (14 + (legendOf.length + noteLines.length) * 16) * f, fill: "var(--panel)", stroke: "var(--line)" }),
    ...legendOf.map((l, i) => sv("g", {},
      sv("line", { x1: lx + 6 * f, x2: lx + 26 * f, y1: fr.t + (18 + i * 16) * f, y2: fr.t + (18 + i * 16) * f, stroke: "var(--pressure)", "stroke-width": 2, "stroke-dasharray": "6 4" }),
      sv("text", { x: lx + 32 * f, y: fr.t + (22 + i * 16) * f }, l.legend))),
    ...noteLines.map((t, j) => sv("text", { x: lx + 6 * f, y: fr.t + (22 + (legendOf.length + j) * 16) * f }, t))) : null;

  const cross = sv("line", { class: "cross", y1: fr.t, y2: fr.b, stroke: "var(--ink2)", opacity: .6, visibility: "hidden" });
  const crossH = sv("line", { class: "crossh", x1: fr.l, x2: fr.r, stroke: "var(--ink2)", opacity: .6, visibility: "hidden" });
  const hit = sv("rect", { class: "hit", x: fr.l, y: fr.t, width: fr.r - fr.l, height: fr.b - fr.t, fill: "transparent" });
  // G-26: the name carries the load's big line (peak pressure, muzzle velocity); on screen the chart takes the focus and
  // Left / Right / Home / End step the crosshair along the samples with the readout
  const big = !size && state?.results?.headline?.length ? ". " + state.results.headline.map(x => `${x.label}: ${x.value}`).join(", ") : "";
  const svg = sv("svg", { viewBox: `0 0 ${W} ${H}`, role: "img", "aria-label": `${c.pressureLabel} and ${c.velocityLabel} over ${c.xLabel}${big}`,
    ...(size ? {} : { tabindex: "0", "data-key": opts?.readout ? null : "chart" }) },
    defs, zones, grid, titles, inner, marks, legend, cross, crossH, hit);

  // GMP's pointer readout in the toolbar line: v, p, e, t and x of the sample under the cursor (ChartSeries.ReadoutAt);
  // the crosshair rides the nearer of the pressure and velocity curves.
  // GMP 1.1.61 (FR-31, ChartView.ReadoutRuns): v, p and e in their curve's colour (the .k-* text colours), t and x plain
  const readout = (k, i, u) => {
    const e = k.e[i], t = num(k.t?.[i]), x = num(k.s?.[i]);
    const parts = [["Velocity", `v = ${Number.isFinite(k.v[i]) ? k.v[i].toFixed(1) : "–"} ${u.v}`], ["Pressure", `p = ${Number.isFinite(k.p[i]) ? k.p[i].toFixed(0) : "–"} ${u.p}`]];
    if (Number.isFinite(e)) parts.push(["Energy", `e = ${e.toFixed(0)} ${u.e}`]);
    if (Number.isFinite(t)) parts.push([null, `t = ${+t.toFixed(3)} ms`]);
    if (Number.isFinite(x)) parts.push([null, `x = ${+x.toFixed(2)} ${u.x}`]);
    return parts;
  };
  const showReadout = parts => {
    if (!readoutBox.replaceChildren) { readoutBox.textContent = parts.map(p => p[1]).join("   "); return; }
    readoutBox.replaceChildren(...parts.flatMap(([q, text], j) => [...(j ? ["   "] : []), q ? el("span", { class: "k-" + q }, text) : text]));
  };
  let at = -1;
  const show = (i, sy) => {
    at = i;
    const [xv, p, v] = [main.x[i], main.p[i], main.v[i]];
    const yp = Number.isFinite(p) ? P(p) : Infinity, yv = Number.isFinite(v) ? V(v) : Infinity;
    const y = sy == null ? (Number.isFinite(yp) ? yp : yv) : Math.abs(yp - sy) <= Math.abs(yv - sy) ? yp : yv;
    cross.setAttribute("x1", X(xv)); cross.setAttribute("x2", X(xv));
    cross.setAttribute("visibility", "visible");
    crossH.setAttribute("visibility", Number.isFinite(y) ? "visible" : "hidden");
    if (Number.isFinite(y)) { crossH.setAttribute("y1", y); crossH.setAttribute("y2", y); }
    showReadout(readout(main, i, c.units));
  };
  // opts.hover false: a picture (the report's results diagram), no crosshair, as GMP 0.1.378's ReportImages (#244)
  if (opts?.hover !== false) hit.addEventListener("pointermove", ev => {
    const rect = svg.getBoundingClientRect();
    const sx = (ev.clientX - rect.left) * W / rect.width, sy = (ev.clientY - rect.top) * H / rect.height;
    const x = lay.x[0] + (sx - fr.l) / (fr.r - fr.l) * (lay.x[1] - lay.x[0]);
    let i = 0, best = Infinity;
    main.x.forEach((v, j) => { const d = Math.abs(v - x); if (d < best) { best = d; i = j; } });
    show(i, sy);
  });
  if (!size && main) {
    if (readoutBox.setAttribute) readoutBox.setAttribute("aria-live", "polite");
    svg.addEventListener("keydown", e => {
      const n = main.x.length, step = e.shiftKey ? Math.max(1, Math.round(n / 20)) : 1;
      const i = e.key === "ArrowRight" ? Math.min(n - 1, at + step) : e.key === "ArrowLeft" ? Math.max(0, (at < 0 ? n : at) - step)
        : e.key === "Home" ? 0 : e.key === "End" ? n - 1 : null;
      if (i == null || !n || e.ctrlKey || e.metaKey || e.altKey) return;
      e.preventDefault(); e.stopPropagation();
      show(i);
    });
    svg.addEventListener("blur", () => { readoutBox.textContent = ""; for (const n of [cross, crossH]) n.setAttribute("visibility", "hidden"); at = -1; });
  }
  // GMP's ChartView click = the next ladder charge of its own view model (#16): only the load screen's chart has one
  if (!size) hit.addEventListener("click", () => { if (state?.results.ladder.length) change("ladder", { next: true }); });
  hit.addEventListener("pointerleave", () => {
    readoutBox.textContent = "";
    for (const n of [cross, crossH]) n.setAttribute("visibility", "hidden");
  });
  if (box) { box.replaceChildren(svg); chartDrawn = chartKey(fill); }
  return svg;
}

// ---------- the database list ----------

let dbFor = null, dbTimer = 0, dbPick = null;
// dbSeq: the latest search asked (an earlier answer arriving later is dropped); dbToken: the server's token of the list shown,
// sent with the pick so the server picks from that list (a server without tokens sends none and gets none)
let dbSeq = 0, dbToken = null;
// the filters' unticked groups, "filter number\tgroup key" each, as the last list showed them; null before the first list, which
// starts with the filters GMP 0.1.447 keeps (DbFilterPrefs); later searches send them back whole (set=true)
let dbOff = null;

// The database picker for a search row `r` (table, group); `onPick` takes the pick instead of the load's PickCommand
// (a tool dialog asking for a caliber, the gun editor).
function openDb(r, onPick, q = "") {
  if (!r.table) return;
  dbFor = r;
  dbPick = onPick ?? null;
  dbToken = null;
  dbOff = null;
  closePopup();
  $("db-filters").replaceChildren();
  $("db-filters").hidden = true;
  $("db-title").textContent = { caliber: T("Group_caliber", "Caliber"), projectile: T("Group_projectile", "Projectile"),
    propellant: T("Group_propellant", "Propellant") }[r.table] || r.table;
  $("db-q").value = q;   // GMP's SearchSimilar: "Show similar" of Add to DB opens the picker searching the entry's name
  $("db-all").checked = false;
  $("db-all-l").hidden = r.table !== "projectile";
  // GMP 1.1.15 (KeptWindowSize): each database window keeps its own rectangle ("caliber.size", …); applyWinRect puts this table's back
  $("db").dataset.win = "db:" + r.table;
  $("db").removeAttribute("style");
  $("db").showModal();
  $("db-q").focus();
  searchDb();
}

// one search at a time: a slow computer would otherwise work through every pause in the typing in turn, so the list came
// seconds behind; while one runs, only the latest text is searched after it
let dbBusy = false, dbAgain = false;
async function searchDb() {
  if (dbBusy) { dbAgain = true; return; }
  dbBusy = true;
  try { await searchDbNow(); }
  finally { dbBusy = false; if (dbAgain) { dbAgain = false; searchDb(); } }
}
async function searchDbNow() {
  if (!state || !dbFor) return;
  const q = $("db-q").value, all = $("db-all").checked, my = ++dbSeq;
  try {
    // the load's own picker opens at its current entry (GMP's SelectCurrent); a tool's picker asks for none
    const d = await call("GET", `api/s/${state.id}/db/${encodeURIComponent(dbFor.group)}?q=${encodeURIComponent(q)}&all=${all}&current=${!dbPick}`
      + (dbOff ? "&set=true" + (dbOff.size ? `&off=${encodeURIComponent([...dbOff].join("\n"))}` : "") : ""));
    if (my !== dbSeq) return;
    dbToken = d.token ?? null;
    dbOff = new Set((d.filters ?? []).flatMap((f, i) => f.choices.filter(c => !c.on).map(c => i + "\t" + c.key)));
    // GMP 0.1.417's Org. / Type / Origin filters over the caliber list; 0.1.440 (#282): a projectile's Manufacturer / ∅ Caliber /
    // Bullet weight (each offering what the one before leaves, the server reloads them), a propellant's Manufacturer
    $("db-filters").hidden = !d.filters?.length;
    $("db-filters").replaceChildren(...filterButtons("db", d.filters ?? [], (i, group, on) => {
      for (const c of d.filters[i].choices) if (group == null || c.key === group) { if (on) dbOff.delete(i + "\t" + c.key); else dbOff.add(i + "\t" + c.key); }
      return searchDb();
    }),
    // GMP 0.1.447's "Remember my settings" after the filters (DbWindow's RememberFilters): one tick for every database's filters
    ...(d.remember == null ? [] : [el("label", { title: T("Db_FilterRememberTip", "Keep the database filters for the next start too. Unticked, every filter starts at All again.") },
      el("input", { type: "checkbox", checked: d.remember, "data-key": "db:remember", onchange: async e => {
        try { e.target.checked = (await call("POST", "api/db-filters/remember", { on: e.target.checked })).remember; } catch (err) { failed(err); }
      } }), " ", T("Db_FilterRemember", "Remember my settings"))]));
    reopenFilter($("db"));
    $("db-dia").textContent = d.diameter ? T("Web_DiameterNow", "(now: {0})").replace("{0}", d.diameter) : "";
    $("db-rows").replaceChildren(...d.items.map((i, k) => el("tr", { role: "option", id: "db-o" + k, "aria-selected": "false", "data-n": i.n, onclick: () => pick(i.n) },
      el("td", { class: "maker" }, i.maker),
      el("td", {}, i.name, i.user && el("span", { class: "badge" }, T("Web_Mine", "mine"))),
      el("td", { class: "dim doc", title: i.lot || null }, el("span", {}, i.lot)),   // 01 W-6: cut short on a phone, whole in the tip
      el("td", { class: "dim" }, i.caliber),
      // GMP's projectile rows: ∅ (mm) and weight (gr)
      ...(i.grain == null ? [] : [el("td", { class: "dim num" }, i.dia ? "∅ " + i.dia : ""), el("td", { class: "num" }, i.grain + " gr")]))));
    $("db-count").textContent = d.count > d.items.length ? `${d.items.length} of ${d.count} shown; search to narrow` : `${d.count} found`;
    dbActive(d.current ?? -1);   // GMP opens the picker at the load's current entry
  } catch (e) { if (my === dbSeq) failed(e); }
}
// G-02: the picker is a combobox: the focus stays in the search box, Up / Down move the active row (aria-activedescendant),
// Enter picks it
function dbActive(k) {
  const rows = [...$("db-rows").children], q = $("db-q");
  rows.forEach((r, i) => { r.classList.toggle("active", i === k); r.setAttribute("aria-selected", String(i === k)); });
  if (rows[k]) { q.setAttribute("aria-activedescendant", rows[k].id); rows[k].scrollIntoView({ block: "nearest" }); }
  else q.removeAttribute("aria-activedescendant");
}
function dbKeys(e) {
  const rows = [...$("db-rows").children], k = rows.findIndex(r => r.classList.contains("active"));
  // Enter never reaches the picker's form: its first button is ✕, so the browser's implicit submission closed the picker with
  // nothing picked. With no active row (GMP's Choose is off without a selection) it sends a search the typing still holds back
  if (e.key === "Enter") {
    e.preventDefault(); e.stopPropagation();
    if (e.ctrlKey || e.metaKey || e.altKey) return;
    if (k >= 0) pick(+rows[k].dataset.n);
    else if (dbTimer) { clearTimeout(dbTimer); dbTimer = 0; searchDb(); }
    return;
  }
  if (e.ctrlKey || e.metaKey || e.altKey || !rows.length) return;
  if (e.key === "ArrowDown") dbActive(Math.min(rows.length - 1, k + 1));
  else if (e.key === "ArrowUp") dbActive(Math.max(0, k - 1));
  else if (e.key === "PageDown" || e.key === "PageUp") dbActive(Math.max(0, Math.min(rows.length - 1, k + (e.key === "PageDown" ? 10 : -10))));
  else return;
  e.preventDefault(); e.stopPropagation();
}

// GMP's UseStoredAsync (DbPickerViewModel.ApplyAsync): a picked caliber or projectile asks "Important Note: ... Do you want to
// use the stored case volume / projectile length?", Yes the default, No / ✕ / Escape keeping the load's own value, with "Don't
// show this again", whose answer GMP's DbApplyPrefs keeps for the session (here: until the page reloads). No also skips GMP's
// barrel length preset (DbEntry.Apply's only == null): the unticked box this replaces left the case volume, the barrel length
// and the projectile length at 0 on a new load (#289). The page asks for every caliber or projectile, also one without a
// stored value (GMP asks only when there is one), where either answer gives the same load.
const storedKept = {};
async function useStored(table) {
  const k = { caliber: "CaseVolume", projectile: "ProjectileLength" }[table];
  if (!k) return false;
  if (storedKept[table] != null) return storedKept[table];
  const a = await askTool({ title: T("Db_NoteTitle", "Important Note"),
    text: T("Db_Note" + k, "") + "\n\n" + T("Db_Ask" + k, table === "caliber" ? "Do you want to use the stored case volume?" : "Do you want to use the stored projectile length?"),
    buttons: [{ name: "yes", label: T("Db_Yes", "Yes") }, { name: "no", label: T("Db_No", "No") }],
    check: T("Db_DontShowWarning", "Don't show this again") });
  const yes = a.name === "yes";
  if (a.checked) storedKept[table] = yes;
  return yes;
}

async function pick(n) {
  $("db").close();
  const cb = dbPick, token = dbToken, table = dbFor?.table;
  dbPick = null;
  const stored = await useStored(table);
  if (cb) return cb(n, stored);
  change("pick", { index: n, useStored: stored, ...(token != null ? { token } : {}) });
}

$("db-q").addEventListener("input", () => { clearTimeout(dbTimer); dbTimer = setTimeout(() => { dbTimer = 0; searchDb(); }, 200); });
$("db-q").addEventListener("keydown", dbKeys);
for (const [n, a] of [["db", { "aria-labelledby": "db-title" }], ["db-q", { role: "combobox", "aria-autocomplete": "list", "aria-expanded": "true", "aria-controls": "db-rows" }],
  ["db-rows", { role: "listbox", "aria-labelledby": "db-title" }]]) for (const [k, v] of Object.entries(a)) $(n).setAttribute(k, v);
$("db-rows").parentElement.setAttribute("role", "none");
// 01 W-4: the page's own fixed texts in the GUI language, once /api/info's texts are read (index.html's English before): G-24's Undo /
// Redo named by their command, with the menu's keys (01 W-12), the "+" (GMP's Cmd_NewTab), the search box, the chart's
// axis buttons and the propellant chart's alt text
function pageTexts() {
  // the page's own words in the GUI language (final report 11): data-t-text sets an element's text, data-t-label its
  // aria-label, data-t-title its tip; index.html holds the English
  for (const e of document.querySelectorAll("[data-t-text]")) e.textContent = T(e.dataset.tText, e.textContent);
  for (const e of document.querySelectorAll("[data-t-label]")) e.setAttribute("aria-label", T(e.dataset.tLabel, e.getAttribute("aria-label") || e.title));
  for (const e of document.querySelectorAll("[data-t-title]")) e.title = T(e.dataset.tTitle, e.title);
  // 01 B-1: what the grid's label colours mean, for screen readers only (GMP's Field_Tone_* texts, the colours unchanged)
  if (!$(TONE_IDS.Danger)) document.body.append(...Object.entries(TONE_IDS).map(([k, id]) => el("span", { id, hidden: true }, T("Field_Tone_" + k, TONE_EN[k]))));
  for (const [id, key, word, k] of [["undo", "Cmd_Undo", "Undo", "Ctrl+Z"], ["redo", "Cmd_Redo", "Redo", "Ctrl+Shift+Z"]]) {
    const t = T(key, word);
    $(id).setAttribute("aria-label", t); $(id).title = `${t} (${k})`;
  }
  const nt = T("Cmd_NewTab", "New load");
  $("addtab").title = nt; $("addtab").setAttribute("aria-label", nt);
  $("db-q").placeholder = T("Rd_Search", "Search"); $("db-q").setAttribute("aria-label", T("Rd_Search", "Search"));
  $("db").querySelector("header button").setAttribute("aria-label", closeText());
  $("axis-travel").title = T("Chart_ByTravel", "Pressure over travel"); $("axis-time").title = T("Chart_ByTime", "Pressure over time");
  if (info?.texts?.Rd_PropellantChart) $("pchart").alt = `${T("Rd_PropellantChart")}: ${T("PropChart_Model")}, ${T("PropChart_TempDeviation")}`;
}
$("db-all").addEventListener("change", searchDb);

// ---------- menus (GMP's menu bar) and the top bar ----------

// GMP's menu bar, toolbar and tab menu are GMP's MenuModel (07 §4.2.2), sent with /api/info (info.menus): its entries in
// GMP's order with GMP's string keys and gestures, a separator as "-". The page fills an entry with { run, needsLoad,
// check: () => bool, sub, enabled, hidden } here (FILL, by GMP's key) or a feature does (GMP.menu with the same text); an
// entry nobody fills isn't shown, nor a line next to nothing. The entries GMP marks desktopOnly (New Window, Close window,
// Change window, Exit, the Plugins menu and buttons) are left out. An item of the page only (no GMP command) has a label
// instead of a text (PAGE_AFTER, PAGE_END).
const FILL = {
  Cmd_New: { run: () => newLoad() },
  Cmd_Open: { run: () => openFromFolder() },
  // GMP's Open to new window..: a second page of the same server with the open list up (its Ctrl+Shift+O is the
  // browser's, so it is not bound or shown)
  Cmd_OpenToNewWindow: { run: () => window.open(location.pathname + "#open") },
  // GMP's Last opened.. (RecentFiles): the files opened or saved, newest first; disabled while the list is empty
  Menu_LastOpened: { sub: () => recent.map(r => ({ label: r.label, title: r.name, run: () => openRecent(r.path) })), enabled: () => recent.length > 0 },
  Cmd_Save: { run: () => save(false), needsLoad: true },
  Cmd_SaveAs: { run: () => save(true), needsLoad: true },
  Cmd_Refresh: { run: () => refreshLoad(), needsLoad: true, enabled: () => !!state?.loadsFile },   // GMP's menu key; F5 is its toolbar's
  Cmd_OpenProject: { run: () => openProject() },
  // GMP 0.1.397's Recently used projects.. (#255): opens a listed project as Open Project.. does; disabled while empty
  Menu_RecentProjects: { sub: () => recentProjects.map(r => ({ label: r.label, title: r.name, run: () => openProject(null, r.path) })), enabled: () => recentProjects.length > 0 },
  Cmd_SaveProject: { run: () => saveProject(false), enabled: () => !!project?.open },
  Cmd_SaveAsProject: { run: () => saveProject(true) },
  // GMP's Show project on disk..: the file manager of this computer (not with --lan, --host or the static build)
  Cmd_ShowProjectOnDisk: { run: () => showOnDisk("api/project/show-on-disk"), enabled: () => !!project?.open, hidden: () => !info?.loadsFolderMenu },
  Cmd_CloseProject: { run: () => closeProject(), enabled: () => !!project?.open },
  Cmd_ExportResults: { run: () => tool.open("exportresults"), needsLoad: true },
  Cmd_ExportResultsDiagram: { run: () => GMP.exportDiagram?.(), needsLoad: true },
  Cmd_Undo: { run: () => change("undo"), needsLoad: true },
  Cmd_Redo: { run: () => change("redo"), needsLoad: true },
  // GMP's ApplicationCommands on the focused text box: here the text field that had the focus before the menu opened,
  // through the async Clipboard API. Their keys are the browser's own (shown, not bound).
  Cmd_Cut: { run: () => fieldCut(), enabled: () => !!editField(true), native: true },
  Cmd_Copy: { run: () => fieldCopy(), enabled: () => !!editField(false), native: true },
  Cmd_Paste: { run: () => fieldPaste(), enabled: () => !!editField(true), native: true },
  Cmd_EditDelete: { run: () => fieldDelete(), enabled: () => !!editField(true), native: true },
  Cmd_SelectAll: { run: () => { const f = editField(false); f?.focus(); f?.select(); }, enabled: () => !!editField(false), native: true },
  Units_Metric: { run: () => change("units", { key: "metric" }), needsLoad: true, check: () => state?.units === "metric" },
  Units_Imperial: { run: () => change("units", { key: "imperial" }), needsLoad: true, check: () => state?.units === "imperial" },
  Units_Default: { run: () => change("units", { key: "default" }), needsLoad: true, check: () => state?.units === "default" },
  // GMP's LanguageMenu: a check item per language file and Reset to default, the saved choice ticked
  Cmd_ChangeLanguage: { sub: () => languages.map(l => ({ label: l.label, check: () => l.isChecked, run: () => chooseLanguage(l.code) })) },
  Cmd_ResultValues: { run: () => tool.open("result-values") },
  Cmd_DiagramTravel: { run: () => setAxis("Travel"), check: () => diagramAxis() === "Travel" },
  Cmd_DiagramTime: { run: () => setAxis("Time"), check: () => diagramAxis() === "Time" },
  // GMP 1.1.8's View ▸ Results & diagram ▸ Column (PlaceResultsCommand, radio marks IsResultsLeft / Middle / Right): per mode
  Cmd_ResultsLeft: { run: () => placeResults(0), check: () => resultsAt() === 0 },
  Cmd_ResultsMiddle: { run: () => placeResults(1), check: () => resultsAt() === 1 },
  Cmd_ResultsRight: { run: () => placeResults(2), check: () => resultsAt() === 2 },
  Cmd_Inspector: { run: () => setInspector(!inspectorOn()), check: inspectorOn },
  Cmd_Appearance: { run: () => GMP.appearance() },
  Cmd_MonoIcons: { run: () => setMonoIcons(!monoIcons()), check: () => monoIcons() },
  Cmd_TextSize: { run: () => GMP.textSize() },
  Cmd_ResetWindows: { run: resetWindows },
  Cmd_VerifyNotice: { run: () => setVerifyNotice(info.verifyNotice === false), check: () => info.verifyNotice !== false },
  Cmd_ArrangementAtStartup: { run: () => setArrangementAtStartup(info.arrangementAtStartup === false), check: () => info.arrangementAtStartup !== false },
  Cmd_ExpertMode: { run: () => setExpert(info.expertMode === false), check: () => info.expertMode !== false },
  // GMP's MenuModel.KeysOnly (info.keysOnly, buildMenus' keysOnly): the Model panel's keys, with no menu item since GMP
  // 0.1.411 (#272), bound while Bnp1Startup.Available. Ctrl+B switches to the other model (ToggleBnp1ModelCommand);
  // Compare with Gordon's Reloading Tool, the heat loss and the covolume only in Kolbe's model
  Cmd_Bnp1Model: { run: () => useModel(!info.bnp1) },
  Cmd_CompareGrt: { run: () => setModel({ compareGrt: !info.compareGrt }), enabled: () => !!info.bnp1 },
  // NextBnp1HeatLossCommand (Ctrl+H / Cmd+Shift+H): the next choice down, None back to Full, a value off the list starts at Full
  Menu_Bnp1HeatLoss: { run: () => setModel({ bnp1HeatLoss: nextHeatLoss(info.bnp1HeatLoss ?? 1) }), enabled: () => !!info.bnp1 },
  // ToggleBnp1CovolumeCommand: P-Max's covolume on (the default) or the ideal-gas baseline
  Cmd_Bnp1Covolume: { run: () => setModel({ bnp1Covolume: info.bnp1Covolume === false }), enabled: () => !!info.bnp1 },
  Cmd_PickCaliber: { run: () => openDbFor("caliber"), needsLoad: true },
  Cmd_PickProjectile: { run: () => openDbFor("projectile"), needsLoad: true },
  Cmd_PickPropellant: { run: () => openDbFor("propellant"), needsLoad: true },
  // not in the static build (boot.js's __gmpBoot): its download can't come cross-origin there
  Cmd_ShowDatasheet: { run: () => showDatasheet(), needsLoad: true, enabled: () => !!state?.datasheet, hidden: () => !!window.__gmpBoot },
  // GMP's large drawing window (CartridgeDrawingWindow, js/drawing.js); the pane's toggle is Show property fields ▸ Cartridge Drawing
  Cmd_CartridgeDrawing: { run: () => GMP.drawing?.window(), needsLoad: true },
  // the rest: View's drawing items js/drawing.js, Propellant graph js/results.js, Find js/find.js, Report and Help
  // js/reports.js, Extras js/extras.js and js/assistants.js
};
// the Model panel's Heat loss choices left to right (GMP's MainWindowViewModel.HeatLossSteps)
const HEAT_LOSS_STEPS = [1, 0.75, 0.5, 0.25, 0];
const nextHeatLoss = h => HEAT_LOSS_STEPS[(HEAT_LOSS_STEPS.findIndex(s => Math.abs(s - h) < 1e-9) + 1) % HEAT_LOSS_STEPS.length];
// by GMP's command: View ▸ Show property fields ▸ (TogglePanelCommand, its parameter the panel)
const FILL_COMMAND = {
  TogglePanelCommand: e => { const p = e.parameter.toLowerCase(); return { run: () => togglePanel(p), check: () => panelOn(p) }; },
};
// GMP's UseModel / ToggleBnp1Model (the Model panel's segments, Ctrl+B): turning Kolbe's model on shows its heat loss
// choices in the Model panel (MainWindow.ShowHeatLossChoices on any switch on)
function useModel(on) {
  const was = !!info.bnp1;
  return setModel({ bnp1: on }).then(() => { if (on && !was && info.bnp1) showHeatLossChoices(); });
}
// the page's own items, after GMP's entry of that key
const PAGE_AFTER = {
  // a load file to and from the device (a phone or tablet has no loads folder to put it in)
  Cmd_Open: [{ label: "Open from this device…", web: "Web_OpenFromDevice", run: () => $("upload").click() }],
  Cmd_SaveAs: [
    { label: "Save a copy to this device", web: "Web_SaveToDevice", run: () => { if (state) saveToDevice(); }, needsLoad: true },
    // only where the browser's Share sheet takes a file
    { label: "Share…", web: "Web_Share", run: () => { if (state) shareLoad(); }, needsLoad: true, hidden: () => !canShareFiles() },
  ],
  Cmd_OpenToNewWindow: [
    // the loads folder the next start uses, only in GMP Web on this computer (never with --lan or --host)
    { label: "Loads folder…", web: "Web_LoadsFolderMenu", run: () => chooseLoadsFolder(), hidden: () => !info.loadsFolderMenu },
  ],
};
// GMP's tab menu items (the tab's right-click), Close among them, at the end of File: the page is GMP's one window, so its
// File ▸ Close window (desktopOnly: only with another window open) is left out and the tab's Close takes its place, with
// GMP's save question
const PAGE_END = { Menu_File: ["-",
  { text: "Cmd_CreateCopy", run: () => state && createCopy(state.id, false), needsLoad: true },
  { text: "Cmd_CreateCopyWithAttachments", run: () => state && createCopy(state.id, true), needsLoad: true },
  { text: "Cmd_CloseTab", run: () => state && closeTab(state.id), needsLoad: true },
] };
// GMP's gesture as the page writes it: "Ctrl+Shift+D1" is "Ctrl+Shift+1", "Cmd+Alt+G" is "Ctrl+Alt+G" (Ctrl is Cmd on a Mac)
const webKey = g => g?.replace(/\bCmd\+/g, "Ctrl+").replace(/\bD(\d)$/, "$1");
// a model entry as a menu item: its key, the macOS one where GMP's OnPlatform gives another (mac), its fill; a submenu
// of the model (Results & diagram ▸) once one of its items is filled
function menuItem(e) {
  if (e.kind === "separator") return "-";
  const key = webKey(e.gesture), mac = webKey(e.macGesture);
  // its tip: GMP's Tip (in the GUI language), as GMP's ToolTip on the item
  const it = { text: e.key, key, mac: mac !== key ? mac : undefined, hidden: e.bnp1 ? () => !info.bnp1Available : undefined,
    title: e.tip ? T(e.tip) : undefined, ...FILL[e.key], ...FILL_COMMAND[e.command]?.(e) };
  if (e.items) { const sub = modelItems(e.items); if (sub.some(i => i !== "-" && i.run)) it.sub = () => sub; }
  return it;
}
function modelItems(entries) {
  const out = [];
  for (const e of entries || []) {
    if (e.desktopOnly) continue;
    out.push(menuItem(e));
    for (const p of PAGE_AFTER[e.key] || []) out.push({ ...p });
  }
  return out;
}
// the menus by GMP's key (Menu_File ..), built from the model once /api/info is in and again with each feature's fill
let builtMenus = {};
let keysOnly = [];   // GMP's MenuModel.KeysOnly (info.keysOnly) as items: bound by itemForKey, in no menu
const menuFills = [];   // GMP.menu's calls in order
function buildMenus() {
  builtMenus = {};
  keysOnly = (info?.keysOnly || []).map(menuItem);
  if (!info?.menus) return;
  for (const m of info.menus.main) if (!m.desktopOnly) builtMenus[m.key] = modelItems(m.items);
  for (const [name, items] of Object.entries(PAGE_END)) builtMenus[name]?.push(...items.map(i => i === "-" ? i : { ...i }));
  for (const [name, item, where] of menuFills) {
    const m = builtMenus[name] || (builtMenus[name] = []);
    const slot = item !== "-" && item.text && m.find(i => i !== "-" && i.text === item.text);
    if (slot) Object.assign(slot, item);
    else if (where === "top") m.unshift(item); else m.push(item);
  }
}

// GMP's text in the GUI language (/api/info's texts) without its access-key mark: "E_xtras" is "Extras", "__" a "_"
function T(key, fallback) {
  const t = info?.texts?.[key];
  return t == null ? fallback ?? key : t.replace(/__|_/g, m => m === "__" ? "_" : "");
}
// a page item's label is English with its GMP Web text (web) in the GUI language (final report 11)
// an item may name its text key as it opens (textKey, GMP's MenuEntry.TextPath: Edit database's Kolbe-only text, #267)
const itemText = it => it.textKey?.() ? T(it.textKey(), it.label) : it.text ? T(it.text, it.label) : it.web ? T(it.web, it.label) : it.label;
// the ✕ of the page's windows and notices: GMP's Preview_Close (01 W-4)
const closeText = () => T("Preview_Close", "Close");
// an item a slot shows: a filled one (or an item of the page), not hidden
const itemShown = it => !!it && it !== "-" && !!(it.run || it.sub || !it.text) && !it.hidden?.();
// the items a menu shows: the shown ones and the lines between them (none first, last or twice)
function shownItems(items) {
  const out = [];
  for (const it of items) {
    if (it === "-") { if (out.length && out.at(-1) !== "-") out.push("-"); }
    else if (itemShown(it)) out.push(it);
  }
  if (out.at(-1) === "-") out.pop();
  return out;
}

// GMP.menu: fills the entry of the menu (GMP's key, "Menu_View") with the item's text, else adds the item at the end
// ("top": at the start); kept, so each build of the menus has it
function menu(name, item, where) {
  menuFills.push([name, item, where]);
  buildMenus();
  renderMenus();
  updateToolbar();   // a toolbar button of this item takes it (enabled, its tip)
}

// Edit ▸ Cut / Copy / Paste / Delete / Select all: the text field that had the focus last (the menu takes it)
let lastField = null;
const isField = n => n?.matches?.("textarea, input:not([type]), input[type=text], input[type=search], input[type=number], input[type=email], input[type=url]");
document.addEventListener("focusin", e => { if (!e.target.closest?.("#menus, .popup")) lastField = isField(e.target) ? e.target : null; });
// writable: a field that can be changed (Cut, Paste, Delete)
function editField(writable) {
  const f = lastField;
  return f?.isConnected && !f.disabled && !(writable && f.readOnly) ? f : null;
}
// the field's selection (kept while the menu has the focus); a field without one (no such field yet) counts as all of it
function fieldSel(f) {
  const start = f.selectionStart, end = f.selectionEnd;
  return start == null ? { start: 0, end: f.value.length } : { start, end };
}
// the selection replaced as typing would (the field's input event and the browser's own undo), else directly
function fieldReplace(f, { start, end }, text) {
  f.focus();
  if (f.selectionStart != null) f.setSelectionRange(start, end);
  let done = false;
  try { done = text ? document.execCommand("insertText", false, text) : start === end || document.execCommand("delete"); }
  catch { done = false; }
  if (done) return;
  if (f.selectionStart != null) f.setRangeText(text, start, end, "end"); else f.value = f.value.slice(0, start) + text + f.value.slice(end);
  f.dispatchEvent(new Event("input", { bubbles: true }));
}
// the browser said no (a page on http from another computer, a refused permission, an older browser): its own keys still
// work in the field, which keeps the focus for them (GMP Web's Web_ClipboardRefused, final report 11)
function clipboardRefused(f, letter) {
  f.focus();
  const mod = IS_MAC ? "⌘" : "Ctrl+";
  notice(T("Web_ClipboardRefused", "The browser did not let the page use the clipboard. Press {0} in the field instead.").replace("{0}", mod + letter), true);
}
async function fieldCopy() {
  const f = editField(false);
  if (!f) return;
  const { start, end } = fieldSel(f);
  try { await navigator.clipboard.writeText(f.value.slice(start, end)); f.focus(); }
  catch { clipboardRefused(f, "C"); }
}
async function fieldCut() {
  const f = editField(true);
  if (!f) return;
  const sel = fieldSel(f);
  if (sel.start === sel.end) { f.focus(); return; }
  try { await navigator.clipboard.writeText(f.value.slice(sel.start, sel.end)); }
  catch { clipboardRefused(f, "X"); return; }
  fieldReplace(f, sel, "");
}
async function fieldPaste() {
  const f = editField(true);
  if (!f) return;
  const sel = fieldSel(f);
  let text;
  try { text = await navigator.clipboard.readText(); }
  catch { clipboardRefused(f, "V"); return; }
  fieldReplace(f, sel, text);   // a one-line field drops the line breaks itself, as with Ctrl+V
}
// GMP's DeleteSelection: the selection only, no clipboard (nothing selected: nothing happens)
function fieldDelete() {
  const f = editField(true);
  if (f) fieldReplace(f, fieldSel(f), "");
}

// The menu bar follows the WAI-ARIA menubar pattern (G-01): one tab stop, Left / Right move along it, Enter / Space / Down open
// a menu at its first item and Up at its last.
let menuAt = null;   // the menu bar's tab stop, by name
function renderMenus() {
  const nav = $("menus"), had = nav.contains(document.activeElement) && document.activeElement.dataset.menu;
  const names = Object.entries(builtMenus).filter(([, items]) => items.some(itemShown)).map(([name]) => name);
  if (!names.includes(menuAt)) menuAt = names[0];
  nav.replaceChildren(...names.map(name =>
    el("button", { class: "menu", role: "menuitem", "aria-haspopup": "menu", "aria-expanded": String(openPopup?.dataset.menu === name),
      tabindex: name === menuAt ? "0" : "-1", "data-menu": name,
      onclick: e => { e.stopPropagation(); openMenu(e.currentTarget, name, builtMenus[name], !e.detail); } }, T(name))));
  if (had) nav.querySelector(`[data-menu="${CSS.escape(had)}"]`)?.focus();
}
$("menus").setAttribute("role", "menubar");
$("menus").addEventListener("focusin", e => { if (e.target.dataset.menu) menuAt = e.target.dataset.menu; });
$("menus").addEventListener("keydown", menubarKeys);
// a menu bar's keys (the main one and a tool window's): Left / Right / Home / End move the tab stop, Down / Up open the menu
function menubarKeys(e) {
  if (e.ctrlKey || e.metaKey || e.altKey || !e.target.dataset?.menu) return;
  const all = [...e.currentTarget.querySelectorAll(":scope > button[data-menu]")], i = all.indexOf(e.target);
  const to = { ArrowRight: i + 1, ArrowLeft: i - 1, Home: 0, End: all.length - 1 }[e.key];
  if (to != null) {
    const b = all[(to + all.length) % all.length];
    for (const x of all) x.tabIndex = x === b ? 0 : -1;
    b.focus();
  } else if (e.key === "ArrowDown" || e.key === "ArrowUp") {
    if (openPopup?.dataset.menu !== e.target.dataset.menu) e.target.click();
    const items = menuItems(openPopup);
    (e.key === "ArrowUp" ? items.at(-1) : items[0])?.focus();
  } else return;
  e.preventDefault(); e.stopPropagation();
}

let openPopup = null;
function closePopup() {
  openPopup?.remove(); openPopup = null;
  for (const b of document.querySelectorAll('[data-menu][aria-expanded="true"]')) b.setAttribute("aria-expanded", "false");
}
document.addEventListener("click", closePopup);
document.addEventListener("keydown", e => { if (e.key === "Escape") closePopup(); });

// GMP 0.1.417's column filters over the caliber list (DbWindow's FilterBar), in the database window and the load's picker: a
// button per filter ("Org.: 2 / 8", accent while it leaves something out) opens its groups' ticks under All. The panel stays
// open while ticking: each answer redraws the buttons, and reopenFilter draws the open panel again from the new ones.
// tick(filter number, group key or null for All, on)
function filterButtons(pre, filters, tick) {
  return filters.map((f, i) => {
    const name = `${pre}:filter:${i}`;
    const b = el("button", { type: "button", class: "filter" + (f.active ? " primary" : ""), title: f.text, "data-key": name, "data-menu": name,
      "aria-haspopup": "dialog", "aria-expanded": "false", onclick: e => {
        e.stopPropagation();
        const same = openPopup?.dataset.menu === name;
        closePopup();
        if (!same) b.openFilter().querySelector("input")?.focus();
      } }, el("span", { class: "text" }, f.text), el("span", { class: "caret" }, " ▾"));
    b.openFilter = () => {
      const box = (group, text, on) => el("label", { class: group == null ? "all" : null },
        // All with some groups ticked: a click unticks them, as Avalonia's CheckBox does
        el("input", { type: "checkbox", checked: on === true, indeterminate: on == null, "data-key": `${name}:${group == null ? "all" : "g:" + group}`,
          onchange: e => tick(i, group, on == null ? false : e.target.checked) }), text);
      const p = el("div", { class: "popup filterpanel", role: "dialog", "aria-label": f.text, onclick: e => e.stopPropagation(),
        onkeydown: e => {
          if (e.key !== "Escape") return;
          e.preventDefault(); e.stopPropagation();
          closePopup();
          b.focus();
        } }, box(null, T("Db_FilterAll", "All"), f.all), el("div", { class: "flist" }, f.choices.map(c => box(c.key, c.text, c.on))));
      p.dataset.menu = name;
      (b.closest("dialog") || $("page")).append(p);   // inside the modal dialog: everything outside it is inert
      const r = b.getBoundingClientRect();
      p.style.left = Math.max(8, Math.min(r.left, innerWidth - p.offsetWidth - 8)) + "px";
      p.style.top = Math.max(8, Math.min(r.bottom + 2, innerHeight - p.offsetHeight - 8)) + "px";
      openPopup = p;
      b.setAttribute("aria-expanded", "true");
      return p;
    };
    return b;
  });
}
function reopenFilter(root) {
  const old = openPopup;
  if (!old?.classList.contains("filterpanel")) return;
  const b = visibleKey(root, old.dataset.menu);
  if (!b?.openFilter) return;
  const key = old.contains(document.activeElement) ? document.activeElement.dataset.key : null, top = old.querySelector(".flist").scrollTop;
  closePopup();
  const p = b.openFilter();
  p.querySelector(".flist").scrollTop = top;
  if (key) visibleKey(p, key)?.focus({ preventScroll: true });
}

// a tool button's flyout (ToolAction.Menu) as popup items: each runs like a footer button; one with a check (ToolAction.Check)
// is a menu checkbox showing its tick (the Ballistic calculator's Columns…)
const toolMenuItems = (menu, onDo, dlg) => menu.map(m => m.name === "-" ? "-" : { label: m.label, key: m.key, enabled: () => m.enabled,
  check: m.check != null ? () => m.check : null, run: () => tool.run(m, onDo, dlg) });

// byKey: opened from the keyboard, so the focus goes to the first item
function openMenu(button, name, items, byKey) {
  const same = openPopup?.dataset.menu === name;
  closePopup();
  if (same) return;
  button.dataset.menu = name;
  const r = button.getBoundingClientRect();
  const p = popup(r.left, r.bottom + 2, items);
  p.dataset.menu = name;
  button.setAttribute("aria-expanded", "true");
  if (byKey) menuItems(p)[0]?.focus();
}

// Keys the browser keeps for itself (F-07, D-09): not shown on the menus or the toolbar tips and not bound; Ctrl is Cmd on a Mac
const IS_MAC = /Mac|iPhone|iPad/.test(navigator.platform);
const RESERVED = new Set(["Ctrl+F4", "Ctrl+N", "Ctrl+W", "Ctrl+T", "Ctrl+Shift+C", "Ctrl+Shift+O", "Ctrl+Shift+K", "Ctrl+Shift+P",
  ...(IS_MAC ? ["Ctrl+Shift+3", "Ctrl+Shift+4", "Ctrl+Shift+5"] : [])]);
const shownKey = key => key && !RESERVED.has(key) ? key : null;
// a tool button's tip: GMP's ToolTip.Tip (ToolAction.Tip) with the key after it, else the key alone
const actionTip = a => a.tip ? (shownKey(a.key) ? a.tip + " (" + shownKey(a.key) + ")" : a.tip) : shownKey(a.key);
// an item's key on this computer: GMP's OnPlatform gestures give some items another one on macOS (mac, e.g. Cmd+Alt+G
// for the Gun Database, written Ctrl+Alt+G as Ctrl is Cmd there)
const itemKey = it => IS_MAC && it.mac ? it.mac : it.key;

// cls ("list"): a class that changes the size, set before the popup is placed
function popup(x, y, items, parent, cls) {
  if (!parent) closePopup();
  const opener = document.activeElement;
  const p = el("div", { class: "popup" + (parent ? " sub" : "") + (cls ? " " + cls : ""), role: "menu", onclick: e => e.stopPropagation(),
    onkeydown: e => menuKeys(e, p) }, shownItems(items).map(it => {   // hidden: GMP's IsVisible (Help ▸ Documentation (PDF)… without a doku/pdf folder)
    if (it === "-") return el("hr", { role: "separator" });
    // an entry with sub() opens its entries beside this menu (GMP's Change Units ▸, Overlay … ▸)
    const key = shownKey(itemKey(it));
    // data-text: GMP's string key of the slot (tools/pages/test.mjs holds the menus to GMP's parity manifest by it)
    const b = el("button", { role: it.check ? "menuitemcheckbox" : "menuitem", "aria-checked": it.check ? String(!!it.check()) : null, "data-text": it.text,
        "aria-haspopup": it.sub ? "menu" : null, "aria-expanded": it.sub ? "false" : null, tabindex: "-1", title: it.title,
        disabled: (it.needsLoad && !state) || (it.enabled && !it.enabled()),
        onclick: e => { if (it.sub) { openSub(b, it); if (!e.detail) menuItems(b.parentElement.querySelector(":scope > .popup.sub"))[0]?.focus(); } else { closePopup(); it.run(); } } },
      el("span", { class: "check" }, it.check ? (it.check() ? "✓" : "") : ""),
      // a submenu with a key of its own shows it before the chevron, as GMP's menu does
      el("span", { class: "text" }, itemText(it)), key && el("span", { class: "key" }, key), it.sub && el("span", { class: "key sub", "aria-hidden": "true" }, "›"));
    b.addEventListener("mouseenter", () => { if (it.sub && !b.disabled) openSub(b, it); else closeSub(p); });
    if (!it.del) return b;
    // a row with its own Delete (the Open list's loads): the row stays the menu item the keys move through (Delete on it
    // deletes), the Delete button beside it is for the mouse
    const del = itemText({ label: "Delete", text: "Leak_DeleteYes" });
    b.classList.add("lmain");
    b.setAttribute("aria-keyshortcuts", "Delete");
    b.del = it.del;
    return el("div", { class: "lrow", role: "none" }, b,
      el("button", { class: "rowdel", role: "menuitem", tabindex: "-1", title: del + ": " + itemText(it), "aria-label": del + ": " + itemText(it),
        onclick: e => { e.stopPropagation(); it.del(b); } }, del));
  }));
  // a menu opened from a modal dialog (a database window's list) must live inside it: everything outside the top layer is inert
  // 01 W-3: a menu of the page lives in its main landmark (it is fixed, so where it sits in the page doesn't move it)
  (parent || [...document.querySelectorAll("dialog:modal")].pop() || $("page")).append(p);
  // a submenu that has no room on the right opens on the parent's left (Avalonia's flip)
  if (parent && x + p.offsetWidth > innerWidth - 8) x = parent.getBoundingClientRect().left + 4 - p.offsetWidth;
  p.style.left = Math.max(8, Math.min(x, innerWidth - p.offsetWidth - 8)) + "px";
  p.style.top = Math.max(8, Math.min(y, innerHeight - p.offsetHeight - 8)) + "px";
  if (!parent) { openPopup = p; p.opener = opener; p.openerMenu = opener?.dataset?.menu; p.openerRoot = opener?.closest?.("dialog") || document; }
  return p;
}
// The control a popup came from. A menu bar button replaced by a redraw while its menu was open (render() rebuilds the
// menu bar when a change's answer comes in) is found again by its data-menu, so the keys keep their way back (F-9).
function popupOpener(p) {
  if (p.opener?.isConnected) return p.opener;
  if (!p.openerMenu) return null;
  const b = p.openerRoot.querySelector(`[role="menubar"] > button[data-menu="${CSS.escape(p.openerMenu)}"]`);
  return b?.isConnected ? b : null;
}
const menuItems = p => p ? [...p.querySelectorAll(":scope > button:not(:disabled):not([hidden]), :scope > .lrow:not([hidden]) > button.lmain:not(:disabled)")] : [];
// WAI-ARIA menu keys (G-01): Up / Down / Home / End, Right / Enter / Space into a submenu, Left / Escape back out of it,
// Escape / Tab close the menu with the focus back where it was; Left / Right in a menu of a menu bar go to the next menu
function menuKeys(e, p) {
  if (e.target.closest(".popup") !== p || e.ctrlKey || e.metaKey || e.altKey) return;
  const items = menuItems(p), a = document.activeElement, i = items.indexOf(a), sub = p.classList.contains("sub");
  const opener = sub ? null : popupOpener(p);
  const bar = opener?.parentElement?.getAttribute("role") === "menubar" && opener;
  const back = () => { closePopup(); opener?.focus(); };
  if (e.key === "ArrowDown" || e.key === "ArrowUp") {
    if (a?.tagName === "INPUT") { if (e.key === "ArrowDown") items[0]?.focus(); }
    else if (e.key === "ArrowUp" && i === 0 && p.querySelector(":scope > input")) p.querySelector(":scope > input").focus();
    else items[(i + (e.key === "ArrowDown" ? 1 : -1) + items.length) % items.length]?.focus();
  } else if ((e.key === "Home" || e.key === "End") && a?.tagName !== "INPUT") (e.key === "Home" ? items[0] : items.at(-1))?.focus();
  else if (e.key === "ArrowRight" && a?.getAttribute("aria-haspopup")) a.click();
  else if ((e.key === "ArrowLeft" || e.key === "Escape") && sub) { const b = p.parentItem; p.remove(); b?.setAttribute("aria-expanded", "false"); b?.focus(); }
  else if ((e.key === "ArrowLeft" || e.key === "ArrowRight") && bar && a?.tagName !== "INPUT") {
    const all = [...bar.parentElement.querySelectorAll(":scope > button[data-menu]")];
    const next = all[(all.indexOf(bar) + (e.key === "ArrowRight" ? 1 : -1) + all.length) % all.length];
    closePopup();
    for (const x of all) x.tabIndex = x === next ? 0 : -1;
    next.focus(); next.click();
  } else if (e.key === "Escape" || e.key === "Tab") back();
  else return;
  e.preventDefault(); e.stopPropagation();
}
function closeSub(p) {
  const s = p.querySelector(":scope > .popup.sub");
  s?.parentItem?.setAttribute("aria-expanded", "false");
  s?.remove();
}
function openSub(button, it) {
  const p = button.parentElement;
  const name = it.text || it.label;
  if (p.querySelector(":scope > .popup.sub")?.dataset.for === name) return;
  closeSub(p);
  const r = button.getBoundingClientRect(), pr = p.getBoundingClientRect();
  const s = popup(pr.right - 4, r.top - 5, it.sub(), p);
  s.dataset.for = name;
  s.parentItem = button;
  button.setAttribute("aria-expanded", "true");
}
// GMP 0.1.411's MainWindow.ShowHeatLossChoices (#272): Kolbe's model turned on by the user opens the toolbar's Model panel,
// so its heat loss choices are seen; picked in the panel, it just stays open. Nothing while a modal dialog is open or the
// Model button isn't shown (GMP: only in the window the user is in, only while the button is visible).
function showHeatLossChoices() {
  const button = $("toolbar").querySelector(':scope > button[data-text="ModelButton"]');
  if (button && !modelPanelOpen() && !document.querySelector("dialog:modal")) openModelPanel(button);
}

// The loads folder's lists (File ▸ Open from loads folder…, Open Project…, F-09): under the menu bar, at most 70 % of the
// window tall and scrolling, with a box on top that filters the entries; Enter opens the first one shown
function listPopup(rows) {
  const p = popup(innerWidth / 2 - 150, $("menus").getBoundingClientRect().bottom + 2, rows, null, "list");
  const q = el("input", { type: "search", class: "filter", placeholder: T("Rd_Search", "Search"), "aria-label": T("Rd_Search", "Search"), autocomplete: "off",
    oninput: () => {
      const t = q.value.trim().toLowerCase();
      for (const b of p.querySelectorAll(":scope > button, :scope > .lrow")) b.hidden = !!t && !(b.querySelector(".text") ?? b).textContent.toLowerCase().includes(t);
      for (const h of p.querySelectorAll(":scope > hr")) h.hidden = !!t;
    },
    onkeydown: e => { if (e.key === "Enter") { e.preventDefault(); e.stopPropagation(); menuItems(p)[0]?.click(); } } });
  p.prepend(q);
  // Delete on a row that can be deleted (the Open list's loads)
  p.addEventListener("keydown", e => {
    // a Mac keyboard's delete key is Backspace
    if (!(e.key === "Delete" || (IS_MAC && e.key === "Backspace")) || e.ctrlKey || e.metaKey || e.altKey || !e.target.del) return;
    e.preventDefault(); e.stopPropagation();
    e.target.del(e.target);
  });
  q.focus();
  return p;
}

// View ▸ Show property fields ▸, the column shares, the theme and the text and toolbar sizes are kept in this browser.
const pref = (k, d) => { try { return localStorage.getItem("gmp." + k) ?? d; } catch { return d; } };
const setPref = (k, v) => { try { localStorage.setItem("gmp." + k, v); } catch { } };
// The results' caution line (GMP 0.1.432, AppShell.CautionLine): there at every start until its ✕, then gone in every tab and
// window. A start here is a page opened anew: sessionStorage keeps the ✕ over a reload, the channel tells the browser's other
// open windows. Not kept on the server, which runs for weeks and for several people.
const cautionChannel = typeof BroadcastChannel === "function" ? new BroadcastChannel("gmp-caution") : null;
function hideCaution() {
  const line = $("caution"), focused = line.contains(document.activeElement);
  line.hidden = true;
  if (focused) $("main").focus({ preventScroll: true });   // the focus doesn't vanish with the button
  try { sessionStorage.setItem("gmp.cautionClosed", "1"); } catch { }
}
try { if (sessionStorage.getItem("gmp.cautionClosed")) $("caution").hidden = true; } catch { }
if (cautionChannel) cautionChannel.onmessage = hideCaution;
$("caution-close").onclick = () => { hideCaution(); cautionChannel?.postMessage("closed"); };
// 07 gap 9 row 68, GMP's DbColumnPrefs (#65, #113): a database list's header has a handle on the right edge of each column; a
// drag changes only that column (the others keep their shown widths, the ones to the right move, the list scrolls when wider)
// and the widths are kept per table ("caliber", "projectile", "propellant") in this browser, as GMP keeps them in its session.
// Kept widths with another column count are not used. A double-click on a handle gives the table its fitted widths back.
const dbCols = (() => { try { const v = JSON.parse(pref("dbcols", "{}")); return v && typeof v === "object" ? v : {}; } catch { return {}; } })();
const DB_MIN_COLUMN = 24;   // GMP's MinColumn
function columnWidths(r, box) {
  const table = box.querySelector("table"), ths = [...box.querySelectorAll("thead th")];
  if (!r.widths || !table || !ths.length) return box;
  const name = table.dataset.widths = r.widths, cols = ths.map(() => el("col"));
  table.prepend(el("colgroup", {}, cols));
  const fix = ws => { ws.forEach((w, i) => cols[i].style.width = w + "px"); table.classList.add("sized"); table.style.tableLayout = "fixed"; table.style.width = ws.reduce((a, b) => a + b, 0) + "px"; };
  const saved = dbCols[name];
  if (Array.isArray(saved) && saved.length === ths.length && saved.every(w => Number.isFinite(w) && w >= DB_MIN_COLUMN)) fix(saved);
  ths.forEach((th, i) => {
    th.append(el("span", { class: "colgrip", "aria-hidden": "true", onclick: e => e.stopPropagation(),
      ondblclick: e => { e.stopPropagation(); delete dbCols[name]; setPref("dbcols", JSON.stringify(dbCols));
        for (const c of cols) c.style.width = ""; table.classList.remove("sized"); table.style.tableLayout = table.style.width = ""; },
      onpointerdown: e => {
        if (e.button !== 0) return;
        e.preventDefault(); e.stopPropagation();
        const x0 = e.clientX, ws = ths.map(t => t.getBoundingClientRect().width), w0 = ws[i], grip = e.currentTarget;
        fix(ws);   // GMP's first move: every column at its shown width, then only this one follows the pointer
        grip.setPointerCapture(e.pointerId);
        grip.onpointermove = m => { ws[i] = Math.max(DB_MIN_COLUMN, Math.round(w0 + m.clientX - x0)); fix(ws); };
        grip.onpointerup = grip.onpointercancel = () => {
          grip.onpointermove = grip.onpointerup = grip.onpointercancel = null;
          dbCols[name] = ws; setPref("dbcols", JSON.stringify(dbCols));
        };
      } }));
  });
  return box;
}
// GMP 1.1.11 (#6): DbWindow's GridSplitter between the list and the selected entry's values. A drag is kept per table (GMP's
// "<table>.split" DbColumnPrefs entry, the two sides' widths as shares) in this browser; the projectile window, with no drawing
// or picture on the right, starts with the list at 7* beside 3*, the others at 3* beside 2*. A double-click (or Home) gives
// the table its starting shares back. A redraw during a drag (the picture asking for its new width) rebuilds the group, so a
// move sets the shares on whichever group of the table is shown now.
const dbSplits = (() => { try { const v = JSON.parse(pref("dbsplit", "{}")); return v && typeof v === "object" ? v : {}; } catch { return {}; } })();
const DB_SPLIT_MIN = 160;
const dbSplitOk = s => Array.isArray(s) && s.length === 2 && s.every(x => Number.isFinite(x) && x > 0);
const dbSplitShares = name => dbSplitOk(dbSplits[name]) ? dbSplits[name] : name === "projectile" ? [7, 3] : [3, 2];
const dbSplitSet = (g, s) => { g.style.setProperty("--dbl", s[0] + "fr"); g.style.setProperty("--dbr", s[1] + "fr"); };
function dbSplitApply(name) {
  for (const g of document.querySelectorAll(`.tgroup.cdb[data-split-table="${name}"]`)) dbSplitSet(g, dbSplitShares(name));
}
function dbSplit(g) {
  const [list, details] = [...g.children].filter(c => c.classList.contains("tpanel"));
  const name = g.querySelector("table[data-widths]")?.dataset.widths;
  if (!list || !details || !name) return;
  g.dataset.splitTable = name;
  dbSplitSet(g, dbSplitShares(name));
  const tip = T("Web_SplitterTip", "Drag to resize; double-click to reset");
  const sp = el("div", { class: "split", title: tip });
  list.after(sp);
  const widths = () => {
    const box = [...document.querySelectorAll(`.tgroup.cdb[data-split-table="${name}"] > .tpanel`)];
    return [box[0] ?? list, box[1] ?? details].map(p => p.getBoundingClientRect().width);
  };
  const save = () => setPref("dbsplit", JSON.stringify(dbSplits));
  const reset = () => { delete dbSplits[name]; save(); dbSplitApply(name); };
  const begin = () => {
    const [a, b] = widths();
    return dx => {
      const d = Math.max(Math.min(DB_SPLIT_MIN, a) - a, Math.min(b - Math.min(DB_SPLIT_MIN, b), dx));
      if (a + d > 0 && b - d > 0) { dbSplits[name] = [Math.round(a + d), Math.round(b - d)]; dbSplitApply(name); }
    };
  };
  sp.ondblclick = reset;
  splitKeys(sp, d => { begin()(d); save(); }, reset, () => { const [a, b] = widths(); return a / (a + b || 1); });
  sp.onpointerdown = e => {
    if (e.button !== 0) return;
    e.preventDefault();
    const start = e.clientX, step = begin();
    const move = ev => step(ev.clientX - start);
    const up = () => {
      window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up);
      sp.classList.remove("dragging"); document.body.classList.remove("splitting");
      save(); splitValue(sp);
    };
    sp.classList.add("dragging"); document.body.classList.add("splitting");
    window.addEventListener("pointermove", move); window.addEventListener("pointerup", up);
  };
}
// GMP's panels (View ▸ Show property fields ▸, its six check items) and its two layouts: Expert mode shows the three
// lists, the drawing and the results; compact (Expert mode off) the compact list and the results, as Gordon's cfg. Each
// mode keeps its own set and column shares (GRT's two arrangement strings), so a panel hidden in one stays in the other.
const PANEL_ITEMS = [["caliber", "Panel_Caliber"], ["projectile", "Panel_Projectile"], ["propellant", "Panel_Propellant"],
  ["drawing", "Panel_CartridgeDrawing"], ["results", "Panel_ResultsDiagram"], ["compact", "Panel_Compact"]];
const LAYOUT = { expert: ["caliber", "projectile", "propellant", "drawing", "results"], compact: ["compact", "results"] };
const compact = () => info.expertMode === false;
const modePref = (k) => (compact() ? "c" : "") + k;
const panelOn = p => pref(modePref("panel." + p), LAYOUT[compact() ? "compact" : "expert"].includes(p) ? "1" : "0") === "1";
function togglePanel(p) { setPref(modePref("panel." + p), panelOn(p) ? "0" : "1"); applyPanels(); }
// GMP 1.1.8's View ▸ Results & diagram ▸ Column on the left / in the middle / on the right (PaneSplits.ResultsAt, kept per
// mode in the "resultsat" / "cresultsat" pref): the four columns left to right as indexes into compact list (0), caliber +
// drawing (1), projectile + propellant (2) and results (3), GMP's PaneSplits.Order. Each column keeps its own share; the
// page places them with CSS order (the splitters between), so the DOM and its tab order stay as they are.
const RESULTS_ORDER = [[3, 0, 1, 2], [0, 1, 3, 2], [0, 1, 2, 3]];   // PaneSplits.ResultsLeft, ResultsMiddle, ResultsRight
const resultsAt = () => { const v = pref(modePref("resultsat"), "2"); return v === "0" ? 0 : v === "1" ? 1 : 2; };
const colOrder = () => RESULTS_ORDER[resultsAt()];
function placeResults(at) { setPref(modePref("resultsat"), String(at)); applyPanels(); }
// The columns like GMP's ApplyPanels: the compact list, caliber over the drawing, projectile over propellant, the results
// (in colOrder's order); a column with both of its panels hidden goes, a splitter sits between each shown pair; a hidden
// column keeps its share.
function applyPanels() {
  for (const [p] of PANEL_ITEMS) for (const e of document.querySelectorAll(".panel-" + p)) e.classList.toggle("off", !panelOn(p));
  const on = [panelOn("compact"), panelOn("caliber") || panelOn("drawing"), panelOn("projectile") || panelOn("propellant"), panelOn("results")];
  const main = $("main"), fr = colShares(), tracks = [], order = colOrder(), cols = [...main.querySelectorAll(":scope > .col")];
  cols.forEach((c, i) => c.classList.toggle("off", !on[i]));
  order.forEach((c, k) => { cols[c].style.order = String(2 * k); });
  // splitter k sits after the column in place k, shown when that column and a later one are
  main.querySelectorAll(":scope > .split").forEach((sp, k) => {
    sp.style.order = String(2 * k + 1);
    sp.classList.toggle("off", !(on[order[k]] && order.slice(k + 1).some(c => on[c])));
  });
  STACKS.forEach(([top, bottom], i) => {   // GMP zeroes the row of a hidden panel and the gutter between: the other panel takes the column
    const both = panelOn(top) && panelOn(bottom);
    stacks()[i].classList.toggle("single", !both);
    main.querySelector(`.vsplit[data-vsplit="${i}"]`).classList.toggle("off", !both);
  });
  order.forEach(i => { if (on[i]) tracks.push(`minmax(calc(${COL_MIN[i]}px * var(--gui)), ${fr[i]}fr)`); });
  main.style.setProperty("--cols", tracks.join(" 8px "));
  dispatchEvent(new Event("resize"));   // the drawing pane fits itself to its width on resize
  updateToolbar();   // the toolbar's Cartridge drawing button shows the pane's state
}
// The column shares as fr values, kept per mode in the "cols" / "ccols" pref: the default is GMP's (the results twice
// an expert list; the compact list two thirds of the results = 40 % of the width, GRT's cfg has 28 %). A drag of the
// divider changes the two shown columns either side; a double-click restores the default; View ▸ Reset Window Positions restores both modes' (GMP's ResetSplits).
const COLS_DEFAULT = [4 / 3, 1, 1, 2], COL_MIN = [280, 280, 280, 380];   // px at GUI text 100 %; the tracks scale them by --gui
function applyCols(c) {
  for (let i = 0; i < 4; i++) $("main").style.setProperty("--c" + (i + 1), c[i] + "fr");
  applyPanels();
}
const colShares = () => [1, 2, 3, 4].map(k => parseFloat($("main").style.getPropertyValue("--c" + k)) || COLS_DEFAULT[k - 1]);
function savedCols() {
  const saved = pref(modePref("cols"), "").split(",").map(Number).filter(n => n > 0);
  return saved.length === 4 ? saved : saved.length === 3 ? [COLS_DEFAULT[0], ...saved] : COLS_DEFAULT.slice();   // 3: the three-column pref of earlier builds
}
function resetCols() { setPref(modePref("cols"), ""); applyCols(COLS_DEFAULT); }
// The row splits of the two stacked columns (GMP's LeftTop / LeftBottom / MiddleTop / MiddleBottom, default half and half)
// as fr values on the column, kept per mode in the "rows" / "crows" pref.
const STACKS = [["caliber", "drawing"], ["projectile", "propellant"]], ROWS_DEFAULT = [1, 1, 1, 1], ROW_MIN = 80;
const stacks = () => [...$("main").querySelectorAll(":scope > .col.stack")];
function applyRows(r) {
  stacks().forEach((c, i) => { c.style.setProperty("--rt", r[2 * i] + "fr"); c.style.setProperty("--rb", r[2 * i + 1] + "fr"); });
}
const rowShares = () => stacks().flatMap(c => ["--rt", "--rb"].map(k => parseFloat(c.style.getPropertyValue(k)) || 1));
function savedRows() {
  const saved = pref(modePref("rows"), "").split(",").map(Number).filter(n => n > 0);
  return saved.length === 4 ? saved : ROWS_DEFAULT.slice();
}
function applySaved() { applyRows(savedRows()); applyCols(savedCols()); }   // the mode's own panels and splits
// View ▸ Reset Window Positions: GMP puts every open window back to its fitted place and size and resets the pane splits of
// both modes. Here: the shares of both modes, the editors the user resized and the windows the user moved.
function resetWindows() {
  for (const k of ["cols", "ccols", "rows", "crows", "resultsat", "cresultsat"]) setPref(k, "");   // the results back on the right too
  applyRows(ROWS_DEFAULT);
  applyCols(COLS_DEFAULT);
  for (const t of document.querySelectorAll("textarea")) t.style.height = "";
  resetWinPlaces();
}
// GMP's windows move by their title bar and resize by their corner (its PromptWindow and TextSizeWindow don't). Every dialog of the
// page (the tool dialogs, the questions, the modeless windows) drags by its header, the windows GMP resizes carry the browser's
// grip; the rectangle is kept per GMP window in the browser prefs like GMP's window rectangles in its session file (so a reload
// opens the windows where they were left, at their size; a tool dialog is keyed by the GMP window it shows), applied again when the
// window opens, the place clamped so the title bar stays in view and the size to the browser window, and Reset Window Positions
// puts the windows back where the stylesheet fits them. A press on a control in the header is no drag.
const winPos = (() => { try { const v = JSON.parse(pref("wins", "{}")); return v && typeof v === "object" ? v : {}; } catch { return {}; } })();
const winKey = dlg => dlg.dataset.win || dlg.id || dlg.className || "dialog";
const RESIZABLE = "dialog.tool, dialog.report, dialog.find, dialog.preview, dialog.translate, dialog.trsearch, dialog.appearance, dialog.dw-zoom, dialog.dbwin";
const saveWins = () => setPref("wins", JSON.stringify(winPos));
function placeWin(dlg, x, y) {
  x = Math.max(60 - dlg.offsetWidth, Math.min(innerWidth - 60, x));
  y = Math.max(0, Math.min(innerHeight - 40, y));
  Object.assign(dlg.style, { position: "fixed", margin: "0", left: x + "px", top: y + "px", right: "auto", bottom: "auto", transform: "none" });
  winPos[winKey(dlg)] = { ...winPos[winKey(dlg)], x, y };
  saveWins();
}
// the size a window was dragged to, clamped to the browser window like GMP's rectangle to the screen
function sizeWin(dlg, w, h) {
  w = Math.max(200, Math.min(innerWidth - 32, w)); h = Math.max(100, Math.min(innerHeight - 40, h));
  Object.assign(dlg.style, { width: w + "px", height: h + "px" });
}
// the kept rectangle of a window that is opening: its place and, when it was resized, its size
function applyWinRect(dlg) {
  const p = winPos[winKey(dlg)];
  if (!p) return;
  if (!dlg.style.left && Number.isFinite(p.x) && Number.isFinite(p.y)) placeWin(dlg, p.x, p.y);
  if (!dlg.style.width && Number.isFinite(p.w) && Number.isFinite(p.h) && dlg.matches(RESIZABLE)) sizeWin(dlg, p.w, p.h);
}
function resetWinPlaces() {
  for (const k of Object.keys(winPos)) delete winPos[k];
  setPref("wins", "");
  for (const d of document.querySelectorAll("dialog")) for (const p of ["position", "margin", "left", "top", "right", "bottom", "transform", "width", "height"]) d.style[p] = "";
}
function hookWinDrag() {
  document.addEventListener("pointerdown", e => {
    if (e.button !== 0) return;
    // a press on the corner grip of a resizable window: the size it is released at is kept (the browser does the resizing)
    const rd = e.target.closest(RESIZABLE);
    if (rd?.open) {
      const r = rd.getBoundingClientRect();
      if (r.right - e.clientX < 24 && r.bottom - e.clientY < 24) {
        const w0 = rd.offsetWidth, h0 = rd.offsetHeight;
        const up = () => {
          removeEventListener("pointerup", up); removeEventListener("pointercancel", up);
          if (rd.offsetWidth === w0 && rd.offsetHeight === h0) return;
          winPos[winKey(rd)] = { ...winPos[winKey(rd)], w: rd.offsetWidth, h: rd.offsetHeight };
          saveWins();
        };
        addEventListener("pointerup", up); addEventListener("pointercancel", up);
        return;
      }
    }
    const bar = e.target.closest("dialog header, dialog .dw-zoom-bar");
    if (!bar || e.target.closest("button, input, select, textarea, a")) return;
    const dlg = bar.closest("dialog");
    if (!dlg?.open || bar !== dlg.querySelector("header, .dw-zoom-bar")) return;   // the window's own title bar only
    const r = dlg.getBoundingClientRect(), dx = e.clientX - r.left, dy = e.clientY - r.top;
    let moved = false;
    const move = ev => {
      if (!moved && Math.abs(ev.clientX - e.clientX) + Math.abs(ev.clientY - e.clientY) < 3) return;
      moved = true;
      placeWin(dlg, ev.clientX - dx, ev.clientY - dy);
    };
    const up = () => {
      removeEventListener("pointermove", move); removeEventListener("pointerup", up); removeEventListener("pointercancel", up);
      document.body.classList.remove("winmoving");
    };
    addEventListener("pointermove", move); addEventListener("pointerup", up); addEventListener("pointercancel", up);
    document.body.classList.add("winmoving");
    e.preventDefault();
  });
  new MutationObserver(ms => { for (const m of ms) if (m.target.open) applyWinRect(m.target); })
    .observe(document.body, { subtree: true, attributes: true, attributeFilter: ["open"] });
  addEventListener("resize", () => {
    for (const d of document.querySelectorAll("dialog[open]")) if (d.style.left) placeWin(d, parseFloat(d.style.left), parseFloat(d.style.top));
  });
}
// 01 W-7: a splitter by keyboard (the WAI-ARIA window splitter): a focusable separator named by its title (GMP Web's
// Web_SplitterTip, set by pageTexts), ←/→ (↑/↓ between rows) move it 16 px, Home resets it like a double-click; its value is the first pane's share in %
function splitKeys(sp, move, reset, share) {
  const rows = sp.classList.contains("vsplit");
  sp.setAttribute("role", "separator"); sp.setAttribute("aria-orientation", rows ? "horizontal" : "vertical");
  sp.setAttribute("aria-valuemin", "0"); sp.setAttribute("aria-valuemax", "100");
  sp.setAttribute("aria-label", sp.title); sp.tabIndex = 0;
  sp.share = share; sp.onfocus = () => splitValue(sp);   // the panes may have moved since (a resize, the mode)
  sp.onkeydown = e => {
    const d = (rows ? { ArrowUp: -16, ArrowDown: 16 } : { ArrowLeft: -16, ArrowRight: 16 })[e.key];
    if (e.key === "Home") reset(); else if (d) move(d); else return;
    e.preventDefault(); splitValue(sp);
  };
  splitValue(sp);
}
function splitValue(sp) { const v = Math.round(100 * (sp.share?.() || 0)); sp.setAttribute("aria-valuenow", String(Number.isFinite(v) ? v : 50)); }
function initSplits() {
  applySaved();
  const main = $("main"), cols = [...main.querySelectorAll(":scope > .col")];
  for (const sp of main.querySelectorAll(".vsplit")) {
    const i = +sp.dataset.vsplit, col = sp.parentElement;
    const saveRows = () => setPref(modePref("rows"), rowShares().join(","));
    sp.ondblclick = () => { const r = rowShares(); r[2 * i] = r[2 * i + 1] = 1; applyRows(r); saveRows(); dispatchEvent(new Event("resize")); };
    // a move from the sizes now: step(d) puts the divider d px lower
    const begin = () => {
      const [top, bottom] = [...col.children].filter(c => c !== sp);
      const h = [top.offsetHeight, bottom.offsetHeight], r = rowShares();
      const pxPerFr = (h[0] + h[1]) / (r[2 * i] + r[2 * i + 1]);   // the two weights keep their sum (PaneSplits.Rescale)
      return dy => {
        const d = Math.max(ROW_MIN - h[0], Math.min(h[1] - ROW_MIN, dy));
        const c = r.slice(); c[2 * i] += d / pxPerFr; c[2 * i + 1] -= d / pxPerFr;
        applyRows(c.map(x => Math.round(x * 1000) / 1000));
        dispatchEvent(new Event("resize"));   // the drawing pane fits itself to its panel
      };
    };
    splitKeys(sp, d => { begin()(d); saveRows(); }, sp.ondblclick, () => { const r = rowShares(); return r[2 * i] / (r[2 * i] + r[2 * i + 1]); });
    sp.onpointerdown = e => {
      if (e.button !== 0) return;
      e.preventDefault();
      const start = e.clientY, step = begin();
      const move = ev => step(ev.clientY - start);
      const up = () => {
        window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up);
        sp.classList.remove("dragging"); document.body.classList.remove("vsplitting");
        saveRows(); splitValue(sp);
      };
      sp.classList.add("dragging"); document.body.classList.add("vsplitting");
      window.addEventListener("pointermove", move); window.addEventListener("pointerup", up);
    };
  }
  for (const sp of main.querySelectorAll(".split")) {
    const i = +sp.dataset.split;
    sp.ondblclick = resetCols;
    // the column left of the divider (in place i of colOrder) is shown (the divider is hidden otherwise); the next shown
    // one is on its right; both as column indexes
    const pair = () => { const o = colOrder(); let b = i + 1; while (b < 3 && cols[o[b]].offsetParent === null) b++; return [o[i], o[b]]; };
    // a move from the sizes now: step(d) puts the divider d px to the right
    const begin = () => {
      const [a, b] = pair(), w = cols.map(c => c.getBoundingClientRect().width), fr = colShares();
      const pxPerFr = (w[a] + w[b]) / (fr[a] + fr[b]);   // the two shown columns' shares (a hidden one between keeps its own)
      return dx => {
        const g = sizes().gui, d = Math.max(COL_MIN[a] * g - w[a], Math.min(w[b] - COL_MIN[b] * g, dx));
        const c = fr.slice(); c[a] += d / pxPerFr; c[b] -= d / pxPerFr;
        for (let k = 0; k < 4; k++) $("main").style.setProperty("--c" + (k + 1), Math.round(c[k] * 1000) / 1000 + "fr");
        applyPanels();
      };
    };
    const saveCols = () => setPref(modePref("cols"), colShares().join(","));
    splitKeys(sp, d => { begin()(d); saveCols(); }, resetCols, () => {
      const [a, b] = pair(), wa = cols[a].getBoundingClientRect().width, wb = cols[b].getBoundingClientRect().width;
      return wa / (wa + wb || 1);
    });
    sp.onpointerdown = e => {
      if (e.button !== 0) return;
      e.preventDefault();
      const start = e.clientX, step = begin();
      const move = ev => step(ev.clientX - start);
      const up = () => {
        window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up);
        sp.classList.remove("dragging"); document.body.classList.remove("splitting");
        saveCols(); splitValue(sp);
      };
      sp.classList.add("dragging"); document.body.classList.add("splitting");
      window.addEventListener("pointermove", move); window.addEventListener("pointerup", up);
    };
  }
}
// GMP's toolbar (MenuModel.Toolbar, the WrapPanel under the menu bar) in GMP's order with GMP's icons and command texts
// as tooltips. A button runs the menu item of its key, looked up when pressed (the features fill theirs after this file
// loads), so it is enabled exactly like the item. A button whose item nobody fills is a GMP button with no counterpart
// here yet (shown disabled, like the menus' listed-but-disabled items). GMP's Model button (MenuKind.ModelPanel, #250 /
// #251: "Model: Gordon's" / "Model: Kolbe's" opening the Model panel) is drawn while GMP's Bnp1Startup.ToolbarShown says
// so (/api/info.bnp1Toolbar); GMP 0.1.389 (#256) puts it first in a group of its own before New, and that group's
// separator (bnp1 too) hides with it like MenuBuilder's; the desktopOnly plug-in buttons are left out.
const toolbarEntries = () => (info?.menus?.toolbar || []).filter(t => !t.desktopOnly && ((!t.bnp1 && t.kind !== "modelPanel") || info.bnp1Toolbar));
// the Model button's words and tip (GMP's ModelButtonText / ModelTip)
const modelText = () => T(info.bnp1 ? "Model_ButtonKolbe" : "Model_ButtonGordons", info.bnp1 ? "Model: Kolbe's" : "Model: Gordon's");
const modelTip = () => T(info.bnp1 ? "Model_TipKolbe" : "Model_TipGordons");
// GMP 0.1.386's Model panel (#251, Views/ModelPanel.cs): the card under the Model button, about 400 px wide, with the
// room below the button as its height (it scrolls in a short window). Top to bottom: the two models as joined segment
// buttons and the running one's note; Kolbe's model options (heat loss, covolume, compare), only while Kolbe's model
// runs (#275); the footnote with GMP's shield. Every segment changes what the keys change (POST /api/model), the one that
// is on stays on when clicked; the keys (Ctrl+B, Ctrl+H, …) work while the focus is in it and it follows them. The only
// place for the model's items since GMP 0.1.411 (#272), no longer in Extras.
// Escape closes it with the focus back on the button, a click outside closes it too.
const SHIELD_ICON = "M12,1.5 L21,5 V11 C21,16.5 17.2,20.6 12,22.5 C6.8,20.6 3,16.5 3,11 V5 Z M12,4 L5,6.6 V11 C5,15.2 7.8,18.6 12,20.3 C16.2,18.6 19,15.2 19,11 V6.6 Z";
const modelPanelOpen = () => !!openPopup?.classList.contains("modelpanel");
function openModelPanel(button) {
  const same = modelPanelOpen();
  closePopup();
  if (same) return;
  button.dataset.menu = "toolbar:ModelButton";
  const r = button.getBoundingClientRect();
  const p = el("div", { class: "popup modelpanel", role: "dialog", "aria-label": T("Model_Panel", "Model"), onclick: e => e.stopPropagation(),
    onkeydown: e => {
      if (e.key !== "Escape" || e.ctrlKey || e.metaKey || e.altKey || e.shiftKey) return;
      e.preventDefault(); e.stopPropagation();
      closePopup();
      button.focus();
    } });
  p.dataset.menu = "toolbar:ModelButton";
  $("page").append(p);
  p.style.left = Math.max(8, Math.min(r.left, innerWidth - p.offsetWidth - 8)) + "px";
  p.style.top = (r.bottom + 2) + "px";
  p.style.maxHeight = Math.max(120, innerHeight - r.bottom - 24) + "px";
  openPopup = p;
  button.setAttribute("aria-expanded", "true");
  drawModelPanel(p);
  p.querySelector('[data-key^="model:"].on')?.focus();
}
function drawModelPanel(p) {
  const had = p.contains(document.activeElement) ? document.activeElement.dataset.key : null;
  const kolbe = !!info.bnp1;
  const heading = text => el("div", { class: "mhead" }, text.toLocaleUpperCase());
  const faint = text => el("div", { class: "mnote" }, text);
  const section = (...parts) => el("div", { class: "msec" }, ...parts);   // GMP 0.1.387's ModelPanel.Row section (#253)
  const row = (name, segs) => el("div", { class: "segs", role: "group", "aria-label": name },
    segs.map(s => el("button", { class: "seg" + (s.on ? " on" : ""), "data-key": s.key, "aria-pressed": String(!!s.on), title: s.tip ?? s.label,
      onclick: () => s.run() }, s.label)));
  const percent = T("Cmd_Bnp1HeatLoss75", "75 %"), pct = n => percent.replace("75", n);
  const hl = info.bnp1HeatLoss ?? 1, covolume = info.bnp1Covolume !== false, compare = !!info.compareGrt;
  const onOff = (key, on, set) => [
    { key: key + ":1", label: T("Model_On", "On"), on, run: () => { if (info.bnp1) setModel({ [set]: true }); } },
    { key: key + ":0", label: T("Model_Off", "Off"), on: !on, run: () => { if (info.bnp1) setModel({ [set]: false }); } },
  ];
  const interior = T("Model_Interior", "Interior ballistics model");
  const heat = T("Model_HeatLoss", "Heat loss"), cov = T("Chart_Bnp1Covolume", "Covolume"), cmp = T("Cmd_CompareGrt");
  const scope = T("Model_AppliesTo", "Model applies to");
  p.replaceChildren(
    section(heading(interior),
      row(interior, [
        { key: "model:grt", label: T("Model_Gordons", "Gordon's Reloading Tool"), on: !kolbe, run: () => useModel(false) },
        { key: "model:bnp1", label: T("Label_Bnp1Model", "Kolbe's model"), on: kolbe, run: () => useModel(true) },
      ]),
      faint(kolbe ? T("Model_NoteKolbe") : T("Model_NoteGordons"))),
    // GMP 0.1.393's ScopeRow (#260): its own row under the model segments, one model for every load tab or each tab its
    // own (UseModelScopeCommand "all" / "tab"); made for the selected load, whose model every tab takes when it goes back
    // to All load tabs
    section(heading(scope), row(scope, [
      { key: "scope:all", label: T("Model_AllTabs", "All load tabs"), on: !info.modelPerTab, run: () => { if (info.modelPerTab) setModel({ scope: "all" }); } },
      { key: "scope:tab", label: T("Model_ThisTab", "This tab only"), on: !!info.modelPerTab, run: () => { if (!info.modelPerTab) setModel({ scope: "tab" }); } },
    ])),
    el("hr"),
    // only while Kolbe's model runs, as in GMP (#275)
    ...(kolbe ? [el("div", { class: "kolbeoptions" },
      el("div", { class: "mtitle" }, T("Menu_Bnp1Options")),
      section(heading(heat),
        row(heat, HEAT_LOSS_STEPS.map(f => ({ key: "hl:" + f, label: pct(String(f * 100)), on: Math.abs(hl - f) < 1e-9,
          tip: f === 1 ? T("Cmd_Bnp1HeatLossFull") : f === 0 ? T("Cmd_Bnp1HeatLossNone") : undefined,
          run: () => { if (info.bnp1) setModel({ bnp1HeatLoss: f }); } }))),
        faint(T("Model_HeatLossNote"))),
      section(heading(cov), row(cov, onOff("cov", covolume, "bnp1Covolume")), faint(T("Model_CovolumeNote"))),
      section(heading(cmp), row(cmp, onOff("cmp", compare, "compareGrt")), faint(T("Model_CompareNote"))))] : []),
    // GMP 0.1.392's "Kolbe powders…" (#259): outside Kolbe's options, so it works under either model; the panel closes and
    // the Kolbe powders list opens (js/extras.js)
    ...(info.bnp1Available ? [el("button", { class: "inpanel", "data-key": "model:powders", title: T("Bnp1List_Title"),
      onclick: () => { closePopup(); GMP.openBnp1Powders?.(); } }, T("Bnp1List_Open"))] : []),
    el("hr"),
    el("div", { class: "mfoot" }, sv("svg", { viewBox: "0 0 24 24", class: "shield", "aria-hidden": "true" }, sv("path", { d: SHIELD_ICON, fill: "currentColor", "fill-rule": "evenodd" })),
      faint(T("Model_Footnote"))));
  // an option that went with Kolbe's model (Ctrl+B) gives the focus to the model that runs now
  if (had) (p.querySelector(`[data-key="${CSS.escape(had)}"]`) ?? p.querySelector('[data-key^="model:"].on'))?.focus();
}
const UNITS_ICON = "M2,8 H22 V16 H2 Z M5,8 V11 H6 V8 Z M9,8 V12 H10 V8 Z M13,8 V11 H14 V8 Z M17,8 V12 H18 V8 Z";
// a toolbar button runs its menu item (GMP's same command), once the page or a feature has filled it
function toolbarItem(t) {
  for (const items of Object.values(builtMenus)) for (const i of items) if (i !== "-" && i.text === t.key && i.run) return i;
  return null;
}
// the page's build stamp (the server's or the static build's "?v=" on the stylesheet): the toolbar icons carry it, so
// the browser keeps them cached for good and a new build's icons come under new URLs (05 H2)
const ASSET_V = (document.querySelector('link[rel="stylesheet"][href*="app.css?v="]')?.getAttribute("href") ?? "").split("?v=")[1] ?? "";
const assetUrl = path => ASSET_V ? `${path}?v=${ASSET_V}` : path;
// drawn once /api/info (its model and texts) is in
function renderToolbar() {
  $("toolbar").replaceChildren(...toolbarEntries().map(t => {
    if (t.kind === "separator") return el("hr");
    // GMP's UpdateButton: "New version … is available!" once a newer version is read (js/update.js)
    if (t.kind === "update") return el("button", { class: "update", hidden: true, onclick: () => GMP.update?.show() });
    // GMP's UnitsButton: Metric <-> Imperial (Default -> Imperial, GMP 0.1.325), the tip names the set in use (UnitsTip)
    if (t.kind === "units") return el("button", { class: "units", "aria-label": T("Web_Units", "Units"), disabled: true, onclick: () => change("units", { key: "cycle" }) },
      sv("svg", { viewBox: "0 0 24 24", class: "ico" }, sv("path", { d: UNITS_ICON, fill: "currentColor" })));   // GMP's IconUnits (Themes/Icons.axaml)
    // GMP's Model button (#250): names the model in use, its tip says a click changes it; a click (Enter, Space) opens
    // the Model panel under it (#251, GMP's Flyout)
    if (t.kind === "modelPanel") return el("button", { class: "bnp1", title: modelTip(), "aria-haspopup": "dialog", "aria-expanded": "false",
        "aria-description": modelTip(), "data-text": t.name,
        onclick: e => { e.stopPropagation(); openModelPanel(e.currentTarget); } }, modelText());
    return el("button", { title: toolbarTip(t), "aria-label": toolbarText(t), hidden: !!toolbarItem(t)?.hidden?.(), "data-text": t.key,
        onclick: () => { const it = toolbarItem(t); if (it) it.run(); } },
      el("span", { class: "ico", style: `--ico: url(${assetUrl(`icons/${t.icon}.png`)}); --mono: url(${assetUrl(`icons/mono/${t.icon}.png`)})` }));
  }));
}
// the button's text: GMP's command text, or what its TipPath names (GMP 1.1.10's DrawingTip: "Chamber drawing" while the
// drawing pane's Chamber tab is picked, js/drawing.js, which calls updateToolbar when the tab changes)
const TIP_PATH = { DrawingTip: () => GMP.drawing?.tip?.() };
const toolbarText = t => TIP_PATH[t.tipPath]?.() || T(t.key);
// the tip with its key (GMP's toolbar tips are its command texts, {l:Str Cmd_…}); the features fill their menu items after
// the toolbar is drawn, so updateToolbar sets it again
function toolbarTip(t) {
  const text = toolbarText(t), key = shownKey(itemKey({ key: webKey(t.gesture), mac: webKey(t.macGesture) }));
  const tip = key ? `${text} (${key})` : text;
  return toolbarItem(t) ? tip : T("Web_NotOnWebYet", "{0} – not on the web page yet").replace("{0}", tip);
}
function updateToolbar() {
  const buttons = $("toolbar").querySelectorAll("button");
  toolbarEntries().filter(t => t.kind !== "separator").forEach((t, i) => {
    const b = buttons[i], it = toolbarItem(t);
    if (!b) return;   // before the toolbar is drawn
    if (t.kind === "update") { const c = GMP.update?.caption() || ""; b.hidden = !c; b.textContent = c; return; }
    if (t.kind === "units") { b.disabled = !state; b.title = state?.unitsTip || T("Web_Units", "Units"); return; }
    if (t.kind === "modelPanel") {
      b.textContent = modelText(); b.title = modelTip(); b.setAttribute("aria-description", modelTip());
      if (modelPanelOpen()) drawModelPanel(openPopup);   // the panel follows the model (its segments, Ctrl+B, Ctrl+H)
      return;
    }
    b.disabled = !it || (it.needsLoad && !state) || (it.enabled && !it.enabled());
    b.title = toolbarTip(t);
    b.setAttribute("aria-label", toolbarText(t));   // 07 row 94: GMP's text, like the tip
    if (it?.check) b.setAttribute("aria-pressed", it.check() ? "true" : "false"); else b.removeAttribute("aria-pressed");
  });
}
// View ▸ Mono icons (GMP's IconSet.Mono): a server pref like GMP's session MonoIcons (/api/info view); the browser keeps a
// copy only to start with the right pictures before the info is in. The stylesheet swaps the toolbar's pictures by the
// root attribute.
const monoIcons = () => info.view ? !!info.view.monoIcons : pref("mono", "0") === "1";
function showMonoIcons(on) {
  setPref("mono", on ? "1" : "0");
  if (on) document.documentElement.dataset.icons = "mono"; else delete document.documentElement.dataset.icons;
}
async function setMonoIcons(on) {
  await setView({ monoIcons: on });
  showMonoIcons(monoIcons());
}
// The theme: the one picked (View ▸ Dark theme), else the system's, followed live: the root attribute is set only for a picked
// one, so the stylesheet's prefers-color-scheme rules apply otherwise, and a system switch draws the server's pictures again.
const darkQuery = matchMedia("(prefers-color-scheme: dark)");
const theme = () => pref("theme", darkQuery.matches ? "dark" : "light");
function setTheme(t) { setPref("theme", t); document.documentElement.dataset.theme = t; }
darkQuery.addEventListener("change", () => { if (!pref("theme", "")) relook(); });
// The look: a count the server-drawn pictures carry in their URLs, so that another colour preset (View ▸ Colors,
// Appearance..) makes every picture fetch again; the watchers re-read what they cache (the drawing's colour variables).
let look = 0;
const lookHooks = [];
function relook() { look++; for (const fn of lookHooks) fn(); refresh(); }
// View ▸ Size of text and toolbar.. (GMP's ViewSizes, 1 = 100 %): the GUI text factor drives the root font size and
// every fixed size in the stylesheet (--gui), the diagram text factor the results chart's text and the server-drawn
// pictures (--dia, sent with their requests), the toolbar factor the header's tool buttons (--tb). A missing or bad
// pref is 1, as GMP reads its session file. The range is GMP's ViewSizes (info.sizes); until /api/info answers, any
// factor above 0 is kept, and the start applies the sizes again with the range.
let sizeRange = null;
const sizeMin = k => sizeRange ? (k === "tb" ? sizeRange.minToolbar : sizeRange.minText) : Number.MIN_VALUE;
const sizeMax = () => sizeRange ? sizeRange.max : Infinity;
const sizeOf = k => { const f = parseFloat(pref(k, "")); return Number.isFinite(f) && f >= sizeMin(k) && f <= sizeMax() ? f : 1; };
const sizes = () => ({ gui: sizeOf("gui"), dia: sizeOf("dia"), tb: sizeOf("tb") });
function setSizes(s) {
  const was = sizes(), next = {};
  for (const k of ["gui", "dia", "tb"]) {
    const f = s[k] ?? was[k];
    next[k] = Math.min(sizeMax(), Math.max(sizeMin(k), Number.isFinite(f) ? f : 0));
    setPref(k, next[k]);
    document.documentElement.style.setProperty("--" + k, next[k]);
  }
  if (next.dia !== was.dia) relook();   // the pictures carry the factor: fetch them again, redraw the chart
  dispatchEvent(new Event("resize"));   // the panes fit their pictures to the new widths
  return next;
}

// View ▸ Expert mode: the server keeps it for every load; each tab re-reads its state (the compact grid comes with it).
async function setExpert(on) {
  try {
    Object.assign(info, await call("POST", "api/expert", { on }));
    applySaved();
    for (const id of tabs.keys()) refresh(id);
  } catch (e) { failed(e); }
}

// View ▸ Inspector / Tool Tips (GMP's Inspector): a server pref like the expert mode; the rows' own tooltips carry the
// help while the line is off.
async function setInspector(on) {
  try {
    Object.assign(info, await call("POST", "api/inspector", { on }));
    clearInfo();
    render();
  } catch (e) { failed(e); }
}

// GMP's View flags kept in its session (/api/view: Dimensioning, Values table, 3D effect, Glow, Propellant graph, Mono
// icons, the diagram axis): for every browser; the answer is the flags as saved.
async function setView(flags) {
  try { info.view = await call("POST", "api/view", flags); } catch (e) { failed(e); }
  return info.view || {};
}

// A change of the shown load that GMP makes for every open tab (the diagram axis, the ladder order): the other tabs are
// read again once it is in.
function changeAll(path, body) {
  const id = state?.id;
  return change(path, body).then(() => { for (const t of tabs.keys()) if (t !== id) refresh(t); });
}

// View ▸ Results & diagram ▸ p/l | p/t and the diagram's axis buttons (GMP's DiagramMode): every open load's, kept in the
// prefs; without a load the menu still sets it, as GMP's does.
const diagramAxis = () => state?.chart?.axis || info.view?.diagramAxis || "Travel";
function setAxis(key) {
  if (state) return changeAll("axis", { key }).then(() => { if (info.view) info.view.diagramAxis = key; });
  return setView({ axis: key });
}

// The Model panel's model, heat loss, covolume and Compare with Gordon's Reloading Tool (GMP's Bnp1Model, CompareGrt, …).
// GMP 0.1.393 (#260): the change is made for the selected load (id, GMP's CurrentTab), so with "Model applies to: This tab
// only" it is that load's alone; the scope ("all" / "tab") is GMP's UseModelScopeCommand.
async function setModel(m) {
  try {
    Object.assign(info, await call("POST", "api/model", { ...m, id: state?.id }));
    for (const id of tabs.keys()) refresh(id);
    updateToolbar();   // the BNP1 toggle's pressed state, with or without a load
  } catch (e) { failed(e); }
}
// GMP 0.1.393's AppShell.ShowTab (#260): with This tab only the Model button and panel show the selected load's own model
// (state.model); the menus' ticks read the same values
function followTabModel() {
  const m = info?.modelPerTab && state?.model;
  if (!m) return;
  const keys = ["bnp1", "compareGrt", "bnp1HeatLoss", "bnp1Covolume"];
  if (keys.every(k => info[k] === m[k])) return;
  for (const k of keys) info[k] = m[k];
  updateToolbar();
}

// View ▸ Choose the window arrangement at start-up (GMP's ArrangementAtStartup): a server pref like the mode it sets.
async function setArrangementAtStartup(on) {
  try { Object.assign(info, await call("POST", "api/arrangement", { on })); } catch (e) { failed(e); }
}

async function listLoads() {
  try {
    const names = await call("GET", "api/loads");
    $("loads").replaceChildren(el("option", { value: "" }, names.length ? "Choose a load…" : "(loads folder is empty)"),
      ...names.map(n => el("option", { value: n }, n.replace(/\.(grtload|gmpload)$/i, ""))));
    return names;
  } catch (e) { failed(e); return []; }
}

function newLoad() { openWith(call("POST", "api/open", {})); }

// again: after a delete, the list comes back with its search text and the focus on the row where the deleted one was
async function openFromFolder(again) {
  const names = await listLoads();
  const projects = await call("GET", "api/projects").catch(() => []);
  if (!names.length && !projects.length) return notice("The loads folder is empty. Upload a .grtload file or save one here.");
  let p = null;
  // where a delete leaves the list: its search text and the focused row's place
  const at = row => ({ filter: p?.querySelector(":scope > input.filter")?.value ?? "", row: menuItems(p).indexOf(row) });
  const rows = names.map(n => ({ label: n.replace(/\.(grtload|gmpload)$/i, ""), run: () => openWith(call("POST", "api/open", { file: n })),
    del: row => deleteLoads([n], at(row)) }));
  // GMP's recovery copies ("<name>.recovered.grtload", in Recovered/ for a load never saved): all at once
  const recovered = names.filter(isRecoveredCopy);
  if (recovered.length) rows.push("-", { label: T("Web_DeleteRecovered", "Delete all recovered copies ({0})…").replace("{0}", recovered.length),
    run: () => deleteLoads(recovered, { filter: "", row: -1 }) });
  if (names.length && projects.length) rows.push("-");
  rows.push(...projects.map(n => ({ label: n.replace(/\.grtproject$/i, "") + " (project)", run: () => openProject(n) })));
  p = listPopup(rows);
  if (again) {
    const q = p.querySelector(":scope > input.filter");
    if (again.filter) { q.value = again.filter; q.dispatchEvent(new Event("input")); }
    const items = menuItems(p);
    if (again.row >= 0 && items.length) items[Math.min(again.row, items.length - 1)].focus();
  }
}
const isRecoveredCopy = n => /(^|\/)Recovered\//i.test(n) || /\.recovered\.(grtload|gmpload)$/i.test(n);

// The Open list's Delete (Charlie, 2026-12-23: unsaved tabs come back as recovered copies, and there was no way to delete
// them): asks first, naming the file (one) or listing them (several); the server deletes only loads in the loads folder and
// refuses one that is open in a tab (its unsaved changes are never lost to a delete). The list comes back after.
async function deleteLoads(names, again) {
  const yes = T("Leak_DeleteYes", "Delete"), cancel = info?.cancel || "Cancel", title = prompts().title;
  const sure = names.length === 1
    ? await ask(title, T("Leak_DeleteConfirm", "Delete {0}?").replace("{0}", names[0]), [yes, cancel]) === 0
    : (await askTool({ title, text: T("Web_DeleteRecoveredAsk", "Delete these {0} recovered copies? This can't be undone.").replace("{0}", names.length),
        list: names.join("\n"), buttons: [{ name: "yes", label: yes }, { name: "no", label: cancel }] })).name === "yes";
  if (sure) {
    for (const file of names)
      try { await call("POST", "api/loads/delete", { file }); } catch (e) { notice(e.message, true); }
    await loadRecent();   // a deleted file leaves Last opened..
    render();
  }
  await openFromFolder(again);
}

// File ▸ Loads folder…: the folder's full path in a box (empty = Documents/GMP Web loads); the server remembers it and
// uses it from the next start, as --loads in the start script would
async function chooseLoadsFolder() {
  let f;
  try { f = await call("GET", "api/loads-folder"); } catch (e) { return failed(e); }
  const message = `Now: ${f.current}. Type or paste the full path of the folder for your loads. GMP Web uses it from its next start; leave the box empty for ${f.defaultFolder}.`
    + (f.given ? " The start script names a folder with --loads; that one is used while it is there." : "");
  const folder = await editText("Loads folder", f.remembered ?? f.current, false, { message });
  if (folder === null) return;
  try {
    const r = await call("POST", "api/loads-folder", { folder });
    notice(r.now ? `GMP Web already uses ${r.next}.` : `GMP Web uses ${r.next} from its next start. Close GMP Web and start it again to use it now.`);
  } catch (e) { failed(e); }
}

// ---------- GMP's projects (MainWindowViewModel.Projects.cs): a .grtproject lists the window's saved loads ----------

const projectStyle = el("style");
document.head.append(projectStyle);

function projectTitle() { return project?.open ? ` – {${T("Title_Project", "PROJECT")} ${project.name}}` : ""; }

// The project as the server has it; GMP's project tab colours from the active preset become CSS variables.
function applyProject(p) {
  project = p;
  if (p?.colours) {
    const vars = c => `--proj-bg: ${c.bg}; --proj-inactive: ${c.inactive}; --proj-border: ${c.border}; --proj-text: ${c.text || "var(--ink)"};`;
    projectStyle.textContent = `:root { ${vars(p.colours.light)} }
@media (prefers-color-scheme: dark) { :root:not([data-theme="light"]) { ${vars(p.colours.dark)} } }
:root[data-theme="dark"] { ${vars(p.colours.dark)} }`;
  }
  render();
}

async function refreshProject() {
  try { applyProject(await call("GET", "api/project")); } catch (e) { failed(e); }
}

// File ▸ Open Project.. (Alt+O): the loads folder's projects as a list, then the project's loads open as tabs (one already
// open is kept) and its active load is shown; GMP's open errors are notices.
async function openProject(file, recentKey) {
  if (!file && !recentKey) {
    const names = await call("GET", "api/projects").catch(e => { failed(e); return []; });
    if (!names.length) return notice("The loads folder has no project yet. Use File ▸ Save this window as Project… first.");
    listPopup(names.map(n => ({ label: n.replace(/\.grtproject$/i, ""), run: () => openProject(n) })));
    return;
  }
  try {
    // a Recently used projects entry goes by its key (GMP's OpenRecentProjectAsync), a picked one by its loads-folder name
    const r = recentKey ? await call("POST", "api/recent-projects/open", { path: recentKey }) : await call("POST", "api/project/open", { file });
    const kept = new Map(tabs);
    tabs.clear();
    for (const s of r.sessions) tabs.set(s.id, kept.get(s.id) || { header: s.header, changed: s.changed, loadsFile: s.loadsFile, modelTag: !!s.modelTag });
    applyProject(r.project);
    if (r.active && tabs.has(r.active)) pickTab(r.active); else render();
    for (const n of r.notices) notice(n, true);
    if (r.verifyNote) tellVerify(r.verifyNote);
  } catch (e) { failed(e); }
  loadRecent();   // the project is on top of Recently used projects now; a gone one from the list has left it
}

// File ▸ Save Project changes (Alt+S) / Save this window as Project.. (Shift+Alt+S): the open loads with a file and the
// active tab into the project file; a new one is named like a load (GMP suggests the active load's caption) in a name box
// under the item's own title that stands in for GMP's file dialog, another file's Replace question like the dialog's.
// The page's focused box sends what was typed (its change, as on leaving it) before a save: GMP's LostFocus binding writes
// before a Save gesture runs. Resolves when the changes made so far are done.
function commitFocused() {
  const a = document.activeElement;
  if (a && a !== document.body && a.dataset?.key && !a.closest("dialog")) a.blur();
  return queue;
}

async function saveProject(as) {
  await commitFocused();
  const fresh = as || !project?.open;
  const p = prompts();
  const current = project?.open ? project.name.replace(/\.grtproject$/i, "") : (state?.header || "Project");
  const name = fresh ? (await editText(as ? p.saveAsProject : p.saveProject, current, false))?.trim() : null;
  if (fresh && !name) return false;
  const body = { name, overwrite: false, active: state?.id };
  try { applyProject(await call("POST", "api/project/save", body)); }
  catch (e) {
    if (e.status !== 409) { failed(e); return false; }
    if (await ask(p.title, e.message, [p.replace, p.cancel]) !== 0) return false;
    try { applyProject(await call("POST", "api/project/save", { ...body, overwrite: true })); } catch (e2) { failed(e2); return false; }
  }
  loadRecent();
  notice("Project saved.");
  return true;
}

// File ▸ Close Project: a changed project asks GMP's Save / Don't save / Cancel; the loads stay open.
async function closeProject() {
  if (!project?.open) return;
  try { applyProject(await call("POST", "api/project/close", { confirm: false })); return; }
  catch (e) {
    if (e.status !== 409) return failed(e);
    const p = prompts();
    const a = await ask(p.title, e.message, [p.save, p.dontSave, p.cancel]);
    if (a !== 0 && a !== 1) return;
    if (a === 0 && !await saveProject(false)) return;
  }
  try { applyProject(await call("POST", "api/project/close", { confirm: true })); } catch (e) { failed(e); }
}

function openDbFor(table, q) {
  const row = state && [state.grids.left, state.grids.projectile, state.grids.propellant, state.grids.compact || []].flat().find(r => r.type === "search" && r.table === table);
  if (row) openDb(row, undefined, q);
}

// File ▸ Save (Ctrl+S) / Save as… like GMP's SaveAsync: a load without a file or Save as… asks the name in a box under GMP's
// item title (GMP's file dialog), a name another file has GMP's Replace question; resolves true once the load was saved.
async function save(as, id = state?.id) {
  const t = id && tabs.get(id);
  if (!t) return false;
  commitFocused();   // queued before the save below
  const p = prompts();
  // the server puts the load's own extension back (.grtload or .gmpload, GMP 0.1.294) unless one is typed
  const current = (t.loadsFile || (t.header || "Load") + ".grtload").replace(/\.(grtload|gmpload)$/i, "");
  const name = as || !t.loadsFile ? (await editText(p.saveAs, current, false))?.trim() : current;
  if (!name) return false;
  const done = queue.then(async () => {
    const body = { name, overwrite: !as && !!t.loadsFile };
    try { show(await call("POST", `api/s/${id}/save`, body)); }
    catch (e) {
      if (e.status !== 409) { failed(e); return false; }
      if (await ask(p.title, e.message, [p.replace, p.cancel]) !== 0) return false;
      try { show(await call("POST", `api/s/${id}/save`, { ...body, overwrite: true })); } catch (e2) { failed(e2); return false; }
    }
    listLoads();
    loadRecent();
    if (project?.open) refreshProject();
    notice("Saved.");
    storedNotice();
    return true;
  });
  queue = done.then(() => {}, () => {});
  return done;
}

// The static build's first save in this browser says once where the load is kept (GMP's Web_StoredHere and, from GMP
// 1.1.19, Web_OtherDevice): only in this browser on this device, another one starts empty, clearing the site's data
// deletes it. Never again in this browser once shown.
function storedNotice() {
  if (!window.__gmpBoot || pref("storedNotice")) return;
  setPref("storedNotice", "1");
  ask("GMP Web", [T("Web_StoredHere", ""), T("Web_OtherDevice", "")].filter(Boolean).join(" "), [info?.ok || "OK"]);
}

// File ▸ Refresh (GMP's RefreshAsync): the load as last saved, in the same tab; unsaved changes are asked about first
// (the server answers 409 with GMP's Refresh_Confirm question, asked with GMP's Reload button).
function refreshLoad() {
  if (!state?.loadsFile) return;
  const id = state.id;
  queue = queue.then(async () => {
    try { show(await call("POST", `api/s/${id}/refresh`, { confirm: false })); }
    catch (e) {
      if (e.status !== 409) return failed(e);
      const p = prompts();
      if (await ask(p.title, e.message, [p.refreshYes, p.cancel]) !== 0) return;
      try { show(await call("POST", `api/s/${id}/refresh`, { confirm: true })); } catch (e2) { failed(e2); }
    }
  });
}

// Load Data ▸ Show caliber datasheet (GMP's DatasheetViewer): the sheet in a new tab, fetched by the server (cache or
// CIP download); opened right in the click so the browser allows the tab.
function showDatasheet() { if (state?.datasheet) window.open(`api/s/${state.id}/datasheet`); }

$("open").onclick = () => {
  const file = $("loads").value;
  if (!file) return notice("Choose a load from the list first.");
  openWith(call("POST", "api/open", { file }));
};
$("loads").ondblclick = $("open").onclick;
$("new").onclick = newLoad;
function uploadLoad(f) {
  const form = new FormData();
  form.append("file", f);
  return openWith(call("POST", "api/upload", form));
}
// the names of the files GMP Web opens as a load (Open from this device, a drop)
const LOAD_FILE = /\.(grtload|gmpload|dat)$/i;
// the picker has no accept filter (phones grey out types they don't know), so the name is checked once picked
$("upload").onchange = e => {
  const f = e.target.files[0];
  e.target.value = "";
  if (!f) return;
  if (!LOAD_FILE.test(f.name)) return notice(T("Error_NotALoad").replace("{0}", () => f.name), true);
  uploadLoad(f);
};

// The open load as a file, as the server (or the static build's GMP) writes it, under the name it gives
async function loadAsFile() {
  const id = state.id, header = state.header;
  await queue;   // changes on their way first
  const url = `api/s/${id}/download`;
  const r = await direct(url) ?? await fetch(url);
  if (!r.ok) {
    let error;
    try { error = (await r.json()).error; } catch { }
    throw Object.assign(new Error(error || `${r.status} ${r.statusText}`), { status: r.status });
  }
  const named = r.headers.get("content-disposition")?.match(/filename\*=UTF-8''([^;]+)/i);
  return new File([await r.blob()], named ? decodeURIComponent(named[1]) : `${header}.grtload`, { type: "application/octet-stream" });
}
async function saveToDevice() {
  try { const f = await loadAsFile(); tool.save({ name: f.name, type: f.type, text: f }); } catch (e) { failed(e); }
}
function canShareFiles() {
  try { return !!navigator.canShare?.({ files: [new File(["x"], "x.grtload", { type: "application/octet-stream" })] }); }
  catch { return false; }
}
async function shareLoad() {
  let file;
  try { file = await loadAsFile(); } catch (e) { return failed(e); }
  // a share needs a fresh tap: when the file took too long to come, ask for one
  const tapped = navigator.userActivation?.isActive;
  const send = () => navigator.share({ files: [file] });
  // a browser may say it can share a file and then refuse this type (Chromium on Android, with a .grtload): the file is
  // saved as Save a copy does, to be shared from the device's Files app. AbortError: the user cancelled
  const refused = e => {
    if (e.name === "AbortError") return;
    tool.save({ name: file.name, type: file.type, text: file });
    notice(T("Web_SharedSaved"));
  };
  try { await send(); }
  catch (e) {
    if (e.name !== "NotAllowedError" || tapped) return refused(e);
    if (await ask(T("Web_Share"), file.name, [T("Web_Share"), prompts().cancel]) === 0) await send().catch(refused);
  }
}
// GMP's OnFileDrop: .grtload / .gmpload files (and QuickLOAD .dat loads, GMP 1.1.29) dragged onto the window open like
// File ▸ Open, in order; a part that takes drops itself (the gallery) keeps them, other files are left alone (a .grtproject
// too: the page's projects live in the loads folder)
const dragHasFiles = e => [...(e.dataTransfer?.types || [])].includes("Files");
document.addEventListener("dragover", e => { if (e.defaultPrevented || !dragHasFiles(e)) return; e.preventDefault(); e.dataTransfer.dropEffect = "copy"; });
document.addEventListener("drop", async e => {
  if (e.defaultPrevented || !dragHasFiles(e)) return;
  e.preventDefault();
  const files = [...e.dataTransfer.files].filter(f => LOAD_FILE.test(f.name));
  const held = verifyHold = {};
  try { for (const f of files) await uploadLoad(f); }
  finally { if (verifyHold === held) verifyHold = null; }
  if (held.note) tellVerify(held.note);
});
$("undo").onclick = () => change("undo");
$("redo").onclick = () => change("redo");
$("axis-travel").onclick = () => setAxis("Travel");
$("axis-time").onclick = () => setAxis("Time");
window.addEventListener("beforeunload", e => { if ([...tabs.values()].some(t => t.changed)) e.preventDefault(); });
// a box the browser's own text undo works in
const editable = a => !!a && (a.isContentEditable || ((a.tagName === "TEXTAREA" || (a.tagName === "INPUT" &&
  !/^(checkbox|radio|button|submit|reset|range|color|file|image)$/i.test(a.type))) && !a.readOnly && !a.disabled));
document.addEventListener("keydown", e => {
  // a window (the shot groups tool, the designer, Save as…) has its own undo and keys, and a modal one keeps the load's
  // keys (save, new, open, refresh) from the load behind it
  const inWindow = !!e.target?.closest?.("dialog");
  const inDialog = inWindow || !!document.querySelector("dialog:modal");
  if (e.key === "F5" && !e.ctrlKey && !e.metaKey && !e.altKey && state?.loadsFile && !inDialog) { e.preventDefault(); refreshLoad(); return; }
  if (e.altKey && !e.ctrlKey && !e.metaKey && !/^(input|textarea|select)$/i.test(document.activeElement?.tagName)) {
    if (inDialog) return;
    if (e.code === "KeyO" && !e.shiftKey) { e.preventDefault(); openProject(); }
    else if (e.code === "KeyS") { e.preventDefault(); saveProject(e.shiftKey); }
    return;
  }
  if ((e.ctrlKey || e.metaKey) && !e.altKey) {
    const k = e.key.toLowerCase();
    const typing = editable(document.activeElement);   // Ctrl+Z / Ctrl+Y in a box undo its text, not the load
    if (k === "s") { e.preventDefault(); if (!inDialog) save(e.shiftKey); return; }   // never the browser's Save page
    if ((k === "z" || k === "y") && (typing || inDialog)) return;   // not the menu's Ctrl+Shift+Z either
    if (k === "z") { e.preventDefault(); change(e.shiftKey ? "redo" : "undo"); return; }
    if (k === "y") { e.preventDefault(); change("redo"); return; }
    // Ctrl / Cmd with + and - stay the browser's zoom (they used to change the GUI factor, so the browsers drifted apart)
  }
  // GMP's Help.Install: F1 in any window opens the help on the window's own topic (Help.Topic: the tool's help page, the
  // report window's doku:report, the start page for a window without one); the help window itself takes none
  if (e.key === "F1" && !e.ctrlKey && !e.metaKey && !e.altKey && !e.shiftKey && inWindow) {
    e.preventDefault();
    const d = e.target.closest("dialog");
    if (d.id === "report") { const t = GMP.report.helpTopic(); if (t) GMP.report.open("help", t); return; }
    GMP.report.open("help", d.tool?.help || null);
    return;
  }
  // GMP's menu KeyBindings (MainWindow.axaml): the rest of the keys run the menu item that carries the gesture, enabled as
  // the item is; a GMP window of its own (a dialog here) doesn't see the main window's bindings
  if (inDialog) return;
  const it = itemForKey(e);
  if (it) { e.preventDefault(); it.run(); }
});

// GMP's gesture texts on the menu items ("Ctrl+Shift+K", "Ctrl+F4", "Shift+F1", "Alt+O"): Ctrl is Ctrl or Cmd, letters and digits
// match the physical key (e.code), so Ctrl+Shift+1 works whatever character Shift+1 gives on the layout
function keyMatches(key, e) {
  const parts = key.split("+"), main = parts.pop();
  if (parts.includes("Ctrl") !== (e.ctrlKey || e.metaKey) || parts.includes("Shift") !== e.shiftKey || parts.includes("Alt") !== e.altKey) return false;
  if (/^F\d+$/.test(main)) return e.key === main;
  if (/^[A-Z]$/.test(main)) return e.code === "Key" + main;
  if (/^\d$/.test(main)) return e.code === "Digit" + main;
  return e.key === main;
}
// the menu item (of any menu, or a key with no item: keysOnly) whose key is the event's and that could be clicked now, else null
function itemForKey(e) {
  for (const items of [...Object.values(builtMenus), keysOnly])
    for (const it of items)
      if (it !== "-" && it.run && !it.native && shownKey(itemKey(it)) && keyMatches(itemKey(it), e) && !it.hidden?.() && !(it.needsLoad && !state) && !(it.enabled && !it.enabled())) return it;
  return null;
}

// ---------- GMP's dialog windows, drawn from the server's description (Tools.cs) ----------

// SVG markup (or an svg element) drawn on a canvas at `scale` times its size: a PNG data URL. GMP's picture exports and
// the dialogs' "Save to Pictures" go through here.
async function rasterize(svg, scale = 2) {
  let text = typeof svg === "string" ? svg : new XMLSerializer().serializeToString(svg);
  // a picture drawn as an image can't fetch the server's pictures (the shot group's target): inline them first
  for (const href of new Set([...text.matchAll(/<image[^>]*\shref="(\/[^"]+)"/g)].map(m => m[1]))) {
    const blob = await (await fetch(href)).blob();
    const data = await new Promise((res, rej) => { const r = new FileReader(); r.onload = () => res(r.result); r.onerror = rej; r.readAsDataURL(blob); });
    text = text.split(`href="${href}"`).join(`href="${data}"`);
  }
  const m = /<svg[^>]*\swidth="([\d.]+)"[^>]*\sheight="([\d.]+)"/.exec(text);
  const W = m ? +m[1] : (svg.getBoundingClientRect?.().width || 800), H = m ? +m[2] : (svg.getBoundingClientRect?.().height || 600);
  const url = URL.createObjectURL(new Blob([text], { type: "image/svg+xml" }));
  return new Promise((resolve, reject) => {
    const im = new Image();
    im.onload = () => {
      URL.revokeObjectURL(url);
      const c = el("canvas", { width: Math.round(W * scale), height: Math.round(H * scale) }), g = c.getContext("2d");
      try { g.scale(scale, scale); g.drawImage(im, 0, 0); resolve(c.toDataURL("image/png")); }
      catch (e) { reject(new Error("The picture could not be drawn: " + e.message)); }   // a too-large canvas, a tainted one
    };
    im.onerror = () => { URL.revokeObjectURL(url); reject(new Error("The picture could not be drawn.")); };
    im.src = url;
  });
}

const tool = {
  // Opens the tool named `name` for the shown load (or none) and draws it. Resolves when the dialog closes, with the
  // closing answer's data (the diagram export's choice) or null.
  // onNotify: a GMP callback of the window's to its opener (the Report Designer's Changed / Moved to the report window).
  async open(name, args = {}, { session = state?.id ?? null, onClose, onNotify } = {}) {
    let view;
    // G-10: the control this dialog is opened from (taken before the server answers: the opener's dialog redraws meanwhile)
    const from = document.activeElement, fromKey = from?.dataset?.key, fromDlg = from?.closest?.("dialog");
    // GMP's windows take ViewLook.Current: the page's theme and the Diagram text factor go with every open unless the caller chose
    args = { theme: theme(), text: sizes().dia, ...args };
    try { view = await call("POST", `api/tool/${name}`, { session, args }); }
    catch (e) { return failed(e); }
    // a tool that ended as it opened (Add to DB's command failed at once): its message, no dialog
    if (view.close) { if (view.message) notice(view.message); if (view.reload) refresh(session || undefined); onClose?.(); return view.data ?? null; }
    // a tool opened over an open one (the drawing export from the Cartridge Designer) takes the next free dialog; with all
    // three in use it doesn't open (the third keeps its tool and its server side)
    const dlg = tool.free();
    if (!dlg) { call("DELETE", `api/tool/${view.id}`).catch(() => {}); onClose?.(); return null; }
    let closed = false, result = null;
    // the dialog's Sets, Dos and re-reads go one at a time in the order made, so an action sees the value typed before it
    // and a later answer never draws over an earlier one's
    let chain = Promise.resolve();
    const serial = f => { const p = chain.then(f); chain = p.then(() => {}, () => {}); return p; };
    const done = () => { if (closed) return; closed = true; call("DELETE", `api/tool/${view.id}`).catch(() => {}); onClose?.(); };
    let shown = "";   // the drawn view as JSON: a re-read that brings the same is not drawn again (F-6)
    const seen = v => JSON.stringify({ ...v, revs: undefined });   // the view as drawn (a poll's row revisions aside)
    const draw = (polled = false) => { shown = seen(view); tool.draw(dlg, view, onSet, onDo, polled); poll(); };
    // GMP's background run (the powder search's StartAsync): while the tool says it is busy the dialog is re-read every
    // 400 ms, so the progress text, the growing result list and the Start / Cancel caption follow the run as GMP's bindings
    // do; a text box being typed in waits for the next tick, and so does a list box (a native select's open list would close
    // with its element, F-6)
    let polling = false;
    const poll = () => {
      if (polling || closed || !view.tool?.busy) return;
      polling = true;
      setTimeout(async () => {
        polling = false;
        if (closed || !dlg.open) return;
        const a = document.activeElement;
        if (dlg.contains(a) && /^(input|textarea|select)$/i.test(a.tagName) && a.type !== "checkbox") { poll(); return; }
        await redraw(true);
      }, 400);
    };
    // the dialog re-read from the server (a dialog opened over this one closed and may have changed it); it may close this one or
    // reload the load, as an action's answer does (the Gun Database after "Add to DB"'s editor)
    const redraw = (polled = false) => serial(async () => {
      if (closed) return;
      // a poll sends the row revisions it has (05 L13): rows still the same come back as null and are kept from this view
      try {
        if (polled !== true) { handle(await call("GET", `api/tool/${view.id}`)); return; }
        const r = await call("GET", `api/tool/${view.id}?rows=${encodeURIComponent(view.revs?.join(",") || "-")}`);
        if (r.revs && r.tool?.rows) r.tool.rows = r.tool.rows.map((x, i) => x ?? view.tool.rows[i]);
        handle(r, true);
      }
      catch (e) { failed(e); }
    });
    // a tool's answer (an action's, a re-read's, the open's): a download, a message, a dialog over this one, the close
    // polled: the busy run's re-read (poll), drawn only when it changed and without bringing the selected row into view
    function handle(r, polled = false) {
      if (r.download) tool.save(r.download);
      if (r.message) notice(r.message);
      if (r.notify) onNotify?.(r.notify);
      // GMP's PromptWindow question the command asked before going on (the powder search's "more than 20 powders"): asked
      // over the dialog, Yes sends the action again with "yes", Cancel / ✕ / Escape leave it
      if (r.ask) askTool(r.ask).then(({ name, checked, text }) => { if (name && dlg.open) onDo(name, r.ask.input != null ? text : r.ask.check ? String(checked) : "yes"); });
      // "db:<table>": the page's own database picker; the pick comes back as the action "db" with "<index>[ stored]".
      // "load-db:<table>": the load's picker for that section searching r.data (Add to DB's "Show similar" = GMP's SearchSimilar).
      // Another tool over this one (the Cartridge Designer's drawing export, Add to DB's entry editor): it gets this dialog's
      // id as argument "tool" and this dialog is re-read when it closes.
      if (r.open?.startsWith("db:")) { const table = r.open.slice(3); openDb({ table, group: table }, (n, stored) => onDo("db", `${n}${stored ? " stored" : ""}`)); }
      else if (r.open?.startsWith("load-db:")) openDbFor(r.open.slice(8), r.data || "");
      else if (r.open?.startsWith("report:")) GMP.report.showDesign(r.open.slice(7));   // the Report Designer's Show (js/reports.js)
      else if (r.open) tool.open(r.open, { tool: view.id }, { session: view.session, onClose: redraw });
      if (r.close) { closed = true; result = r.data ?? null; dlg.close(); if (r.reload) refresh(view.session || undefined); onClose?.(); return; }
      const same = polled && seen(r) === shown;
      view = r;
      if (same) poll(); else draw(polled);
      if (r.reload) refresh(view.session || undefined);
    }
    // live: a slider still moving (GMP's Slider binding recomputes on every move): the answer patches the shown values and
    // pictures in place instead of redrawing, so the drag goes on; the release sends the value again and redraws
    function onSet(key, input, live = false) {
      return serial(async () => {
        try { view = await call("POST", `api/tool/${view.id}/set`, { key, ...input }); if (live) tool.patch(dlg, view, onSet); else draw(); return view; }
        catch (e) { failed(e); return null; }
      });
    }
    function onDo(action, data, picture = false) {
      return serial(async () => { try {
        // a file or several (an upload action) go as a form to the upload route; anything else as JSON
        let r;
        if (Array.isArray(data?.folder)) {
          // a folder pick: each file under its relative path, its write time beside (GMP's BringBack compares them)
          const form = new FormData(); form.append("action", action);
          for (const p of data.folder) form.append("files", p.file, p.path);
          form.append("times", data.folder.map(p => p.file.lastModified || 0).join(","));
          r = await call("POST", `api/tool/${view.id}/upload`, form);
        } else if (data instanceof File || (Array.isArray(data) && data[0] instanceof File)) {
          const form = new FormData(); form.append("action", action);
          for (const f of [data].flat()) form.append("files", f, f.name);
          r = await call("POST", `api/tool/${view.id}/upload`, form);
        } else if (picture) {
          // 05 M9: a drawn picture goes as a file, not as a data URL in the JSON
          const bin = atob(data.slice(data.indexOf(",") + 1)), bytes = new Uint8Array(bin.length);
          for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
          const form = new FormData(); form.append("action", action);
          form.append("files", new Blob([bytes], { type: "image/png" }), "picture.png");
          r = await call("POST", `api/tool/${view.id}/picture`, form);
        } else r = await call("POST", `api/tool/${view.id}/do`, { action, data });
        handle(r);
        return r;   // tool.run's copy action reads the answer's copy text
      } catch (e) { failed(e); } });
    }
    draw();
    dlg.classList.toggle("wide", !!view.tool?.wide);
    // G-10: closed, the focus goes back to that control, found again by its key; one the opener's dialog has disabled until
    // it is re-read (the database's New while its editor is open) is focused by that dialog's next draw. Tried again after
    // the next frame: the browser's own focus fixup for the closed dialog may run after the first try and move the focus away
    const back = () => {
      const a = document.activeElement;   // still the closed dialog's control until that fixup runs
      if (a && a !== document.body && !dlg.contains(a)) return;
      const root = fromDlg ? (fromDlg.open ? fromDlg : null) : document;
      const b = (fromKey && root && visibleKey(root, fromKey)) || (from.isConnected ? from : null);   // the shown copy, not a hidden tab's
      b?.focus();
      if (document.activeElement !== b && fromKey && fromDlg?.open) fromDlg.dataset.refocus = fromKey;
    };
    if (!dlg.open && from && from !== document.body)
      dlg.addEventListener("close", () => { setTimeout(back); requestAnimationFrame(() => setTimeout(back)); }, { once: true });
    // the dialog is keyed by the GMP window it shows: the last window's rectangle goes, this one's kept rectangle is applied on open
    if (!dlg.open) { dlg.dataset.win = "tool:" + name; dlg.removeAttribute("style"); dlg.showModal(); tool.showSelected(dlg, view.id); }
    // the tool asked for a dialog over this one as it opened (Add to DB: GMP's entry editor at once; the burn rate chart's note)
    if (view.open || view.ask) handle(view);
    return new Promise(res => dlg.addEventListener("close", () => { done(); res(result); }, { once: true }));
  },

  // The dialog a tool opens in: the first one not open (three stack: the gun database, its editor, the editor's leakage).
  free() { return [$("tool"), $("tool2"), $("tool3")].find(d => !d.open) || null; },

  // polled: a busy run's re-read (F-6): the selected row isn't brought into view, so a list scrolled away from it stays put
  draw(dlg, view, onSet, onDo, polled = false) {
    const t = view.tool;
    dlg.tool = t;
    const focus = keepFocus();
    const scroll = tool.keepScroll(dlg);
    tool.prefix = dlg.id;   // the rows' button keys (G-10) carry the dialog, so keepFocus finds the button of this dialog
    const rows = tool.rows(t.rows, onSet, onDo);
    dlg.setAttribute("aria-labelledby", dlg.id + "-title");   // G-11
    dlg.replaceChildren(el("div", { class: "tbody" },
      // ✕ and Escape run the tool's close action when it has one (GMP's window Closing with its unsaved question), else close at once
      el("header", {}, el("strong", { id: dlg.id + "-title" }, t.title), el("button", { class: "flat", "aria-label": closeText(), onclick: () => t.close ? closeAction() : dlg.close() }, "✕")),
      // GMP's window menu bar (ShotGroupWindow's File / Edit): each menu opens the page's popup with the items in GMP's order,
      // their gestures at the right, enabled as the server has them; an item runs like a footer button
      t.menus && el("nav", { class: "tmenus", role: "menubar", onkeydown: menubarKeys }, t.menus.map((m, i) => el("button", { class: "menu", role: "menuitem",
        "aria-haspopup": "menu", "aria-expanded": "false", tabindex: i ? "-1" : "0", "data-menu": "tool:" + m.label, onclick: e => { e.stopPropagation();
        openMenu(e.currentTarget, "tool:" + m.label, m.items.map(a => a.name === "-" ? "-" : { label: a.label, key: a.key, enabled: () => a.enabled, run: () => tool.run(a, onDo, dlg) }), !e.detail); } }, m.label))),
      el("div", { class: "trows" }, rows),
      view.error && el("div", { class: "terror", role: "alert" }, view.error),
      // a check action is GMP's CheckBox on the window's button row (the powder search's Live diagram beside Start): its change is a Set of its name
      t.actions.length > 0 && el("footer", {}, t.actions.map(a => a.check != null
        ? el("label", { class: "tcheck", title: shownKey(a.key) }, el("input", { type: "checkbox", checked: a.check, disabled: !a.enabled, "data-key": dlg.id + ":act:" + a.name, onchange: e => onSet(a.name, { checked: e.target.checked }) }), a.label)
        // a footer button with a menu is GMP's Button.Flyout there (the Ballistic calculator's Columns…, GMP 1.1.0): its items open
        // as a popup, a ticked one (check) as a menu checkbox
        : a.menu ? el("button", { disabled: !a.enabled, title: actionTip(a), "data-key": dlg.id + ":act:" + a.name, "aria-haspopup": "menu", "aria-expanded": "false",
            onclick: e => { e.stopPropagation(); openMenu(e.currentTarget, "tool:" + a.name, toolMenuItems(a.menu, onDo, dlg), !e.detail); } }, a.label, el("span", { class: "caret" }, " ▾"))
        : el("button", { class: a.primary ? "primary" : null, disabled: !a.enabled, title: actionTip(a), "data-key": dlg.id + ":act:" + a.name, onclick: () => tool.run(a, onDo, dlg) }, a.label)))));
    // GMP's window keys (DbWindow / GunDbWindow's KeyBindings: Ctrl+N New, Ctrl+Shift+N Copy, Ctrl+Shift+E Edit, Ctrl+I Import,
    // Ctrl+E Export): an action with a key runs on it, Ctrl or Cmd; Escape closes an open context menu before the dialog
    // GMP's window Closing (✕ / Escape) with the caret still in a box: the box's change is sent first, so GMP's unsaved
    // question sees the typed text (GMP's bindings are live)
    const closeAction = () => {
      if (dlg._closing) return;   // a second ✕ / Escape while the first one's answer is on its way
      const a = document.activeElement;
      if (dlg.contains(a) && /^(input|textarea)$/i.test(a.tagName) && a.dataset.key && !/^(checkbox|radio|range)$/.test(a.type)) a.blur();
      dlg._closing = Promise.resolve(a?._pending).then(() => { if (dlg.open) return onDo(t.close); }).finally(() => { dlg._closing = null; });
    };
    dlg.oncancel = e => { if (t.close) { e.preventDefault(); closeAction(); } };
    // GMP's window DragDrop (ToolBody.Drop: the powder calibration's .grtload files): a drop anywhere on the dialog sends the
    // files with the action's extensions one by one; the page's own drop (a .grtload opens as a load) stays out of it
    if (t.drop) {
      const exts = t.drop.upload.split(",").map(x => x.trim().toLowerCase()).filter(Boolean);
      dlg.ondragover = e => { if (!dragHasFiles(e)) return; e.preventDefault(); e.stopPropagation(); e.dataTransfer.dropEffect = t.drop.enabled ? "copy" : "none"; };
      dlg.ondrop = async e => {
        if (!dragHasFiles(e)) return;
        e.preventDefault(); e.stopPropagation();
        if (!t.drop.enabled) return;
        for (const f of [...e.dataTransfer.files].filter(f => exts.some(x => f.name.toLowerCase().endsWith(x)))) await onDo(t.drop.name, f);
      };
    } else dlg.ondragover = dlg.ondrop = null;
    dlg.onkeydown = e => {
      if (e.key === "Escape" && openPopup) { closePopup(); e.preventDefault(); e.stopPropagation(); return; }
      // Escape with a close action: taken on the keydown, so the browser makes no close request. Chrome doesn't let a second
      // cancel be prevented without a user activation between, and a quick second Escape would close the dialog past GMP's
      // unsaved question (F-7); oncancel stays for a close request that comes another way
      if (e.key === "Escape" && t.close && !e.defaultPrevented) { e.preventDefault(); e.stopPropagation(); closeAction(); return; }
      // Enter runs GMP's IsDefault button (the picker's Select, an assistant's Apply, the editors' Save / OK) unless a control
      // takes it: a multi-line box, a button, a select, an open menu; a text box's own change is sent first (its Enter dispatched it)
      if (e.key === "Enter" && !e.ctrlKey && !e.metaKey && !e.altKey && !e.shiftKey && !openPopup
          && !/^(textarea|button|select)$/i.test(e.target.tagName) && !e.target.isContentEditable) {
        const pending = e.target._pending;
        const a = tool.all(dlg.tool ?? t).find(a => a.default && a.enabled);
        if (!a) return;
        e.preventDefault(); e.stopPropagation();
        Promise.resolve(pending).then(() => { const b = tool.all(dlg.tool ?? t).find(b => b.name === a.name); if (b?.enabled && dlg.open) tool.run(b, onDo, dlg); });
        return;
      }
      if (!(e.ctrlKey || e.metaKey) || e.altKey || e.key.length !== 1) return;
      // a text box keeps its own Ctrl+A / C / V / X / Z (select all, copy, paste, cut, undo) like GMP's TextBox (#167)
      if (!e.shiftKey && "ACVXZ".includes(e.key.toUpperCase()) && /^(input|textarea)$/i.test(e.target.tagName) && !/^(checkbox|radio|range)$/.test(e.target.type)) return;
      const a = tool.all(t).find(a => shownKey(a.key) && a.key === "Ctrl+" + (e.shiftKey ? "Shift+" : "") + e.key.toUpperCase());
      if (!a) return;
      // a page-run item may decline its key (the shot groups' Paste picture on Ctrl+V: the browser's paste event, which the
      // target handles, reads the clipboard without a permission question), then the key stays the browser's
      if (a.page) { const h = a.enabled && tool.pageAction(dlg, a.name); if (!h || h(onDo, e) === false) return; }
      e.preventDefault(); e.stopPropagation();
      if (a.enabled && !a.page) tool.run(a, onDo, dlg);
    };
    reopenFilter(dlg);   // a column filter's open panel went with the old rows
    scroll();
    focus();
    const back = dlg.dataset.refocus;   // G-10: the opener of a dialog that closed over this one
    if (back) { delete dlg.dataset.refocus; if (!document.activeElement || document.activeElement === document.body) dlg.querySelector(`[data-key="${CSS.escape(back)}"]`)?.focus(); }
    if (!polled) dlg.querySelector(".trow.sel")?.scrollIntoView({ block: "nearest" });
    if (dlg.dataset.focusSel) {   // after a picked dimension (the svg row's click)
      delete dlg.dataset.focusSel;
      const box = dlg.querySelector(".trow.sel input[type=text]");
      if (box && !box.readOnly) { box.focus(); box.select(); }
    }
    // a focused list keeps its selected row in view as the arrow keys move it
    if (!polled && document.activeElement?.classList.contains("ttable")) (document.activeElement.querySelector("tr.lead") ?? document.activeElement.querySelector("tr.selected"))?.scrollIntoView({ block: "nearest" });
    if (!polled && dlg.open) tool.showSelected(dlg, view.id);
  },

  // GMP's lists scroll to their selected row when the selection moves, and as the window opens (the Kolbe powders list opened at
  // a load's powder). Only the list itself scrolls, and only when the selected row is another one than at the last draw, so a
  // list scrolled away from its row stays put. On opening this runs after showModal: a closed dialog has no heights.
  // A list with data-middle (the burn rate chart's, GMP's ScrollRequested) brings its selected row to the middle when that
  // number changes, also the same row again.
  showSelected(dlg, id) {
    const last = dlg.shownRows?.id === id ? dlg.shownRows.rows : {}, rows = {};
    for (const box of dlg.querySelectorAll(".ttable[data-key]")) {
      const tr = box.querySelector("tr.lead") ?? box.querySelector("tr.selected"), mid = box.dataset.key + ":middle";   // lead: the last clicked of several
      if (last[mid]) rows[mid] = last[mid];
      if (!tr) continue;
      rows[box.dataset.key] = tr.id;
      const middle = box.dataset.middle && box.dataset.middle !== last[mid];
      if ((last[box.dataset.key] === tr.id && !middle) || !box.clientHeight) continue;
      const b = box.getBoundingClientRect(), r = tr.getBoundingClientRect(), head = box.querySelector("thead")?.offsetHeight ?? 0;
      const top = b.top + box.clientTop + head, bottom = b.top + box.clientTop + box.clientHeight;
      if (middle) { rows[mid] = box.dataset.middle; box.scrollTop += (r.top + r.bottom - top - bottom) / 2; }
      else if (r.top < top) box.scrollTop -= top - r.top;
      else if (r.bottom > bottom) box.scrollTop += r.bottom - bottom;
    }
    dlg.shownRows = { id, rows };
  },

  // F-6: the dialog's scrolled boxes (the rows pane, a panel, a result table or list, a long text, the dialog itself) before a
  // rebuild; the function returned scrolls them back, each found again by its key or by its place among the boxes of its kind
  keepScroll(dlg) {
    const kind = n => n.dataset.key ? "k:" + n.dataset.key : n.tagName + "." + n.className;
    const walk = f => { const seen = new Map(); for (const n of [dlg, ...dlg.querySelectorAll("*")]) { const k = kind(n), i = seen.get(k) ?? 0; seen.set(k, i + 1); f(n, k + "#" + i); } };
    const was = new Map();
    walk((n, id) => { if (n.scrollTop || n.scrollLeft) was.set(id, [n.scrollTop, n.scrollLeft]); });
    return () => { if (was.size) walk((n, id) => { const p = was.get(id); if (p) [n.scrollTop, n.scrollLeft] = p; }); };
  },

  // Patches an open dialog from a new view without redrawing it (a slider still moving): the text boxes not being edited take
  // their values and the keyed pictures their markup, with the chart handles bound again. Buttons and lists wait for the redraw.
  patch(dlg, view, onSet) {
    const walk = list => { for (const r of list ?? []) { one(r); walk(r.rows); } };
    const one = r => {
      if (r.kind === "text" && r.key) {
        const box = dlg.querySelector(`input[type=text][data-key="${CSS.escape(r.key)}"]`);
        if (box && box !== document.activeElement && box.value !== (r.text ?? "")) { box.value = r.text ?? ""; box.dataset.orig = r.text ?? ""; }
      } else if (r.kind === "svg" && r.key) {
        const d = dlg.querySelector(`.tsvg[data-key="${CSS.escape(r.key)}"]`);
        if (d && d.innerHTML !== r.text) { d.innerHTML = r.text; tool.handles(d, r.key, onSet); }
      }
    };
    walk(view.tool.rows);
  },

  // the dialog's actions with its menus' items (GMP's window menu): the keys and the default button are looked up over both
  all(t) { return [...(t?.actions ?? []), ...(t?.menus ?? []).flatMap(m => m.items)]; },
  // a page-run action (ToolAction.Page): an element of the dialog marked data-page-actions holds the handlers by action name
  // (the shot groups' target: Fit on its view box, Paste picture from the browser's clipboard); a handler given the key event
  // may return false to decline it
  pageAction(dlg, name) {
    for (const n of dlg?.querySelectorAll("[data-page-actions]") ?? []) if (n.pageActions?.[name]) return n.pageActions[name];
    return null;
  },

  // Runs a dialog action (a footer button, a menu item, its key or a list's context menu item). An action with a picture (SVG) sends
  // it as a PNG: the server stores what the page drew; one with an upload (accepted extensions) asks the browser for the file and
  // sends it; a page-run one goes to the dialog's handler (pageAction).
  async run(a, onDo, dlg) {
    if (a.page) return tool.pageAction(dlg, a.name)?.(onDo);
    // the caret's box sends what was typed first (its Set), as on leaving it; the dialog's queue runs the action after it
    const box = document.activeElement;
    if (box?.closest?.("dialog.tool") && /^(input|textarea)$/i.test(box.tagName) && box.dataset.key && !/^(checkbox|radio|range)$/.test(box.type)) box.blur();
    if (a.folder) {
      // folder: GMP's OpenFolderAsync (Bring back changes…): the browser's folder pick, its files with their relative paths;
      // the tool's filter (GMP.folderFilters by the dialog's tool name, js/extras.js) leaves what the server doesn't read at home
      const input = el("input", { type: "file", onchange: async () => {
        const files = [...input.files];
        if (!files.length) return;
        const filter = GMP.folderFilters?.[(dlg?.dataset.win || "").replace(/^tool:/, "")];
        let folder;
        try { folder = filter ? await filter(files) : files.map(f => ({ file: f, path: f.webkitRelativePath || f.name })); }
        catch (e) { failed(e); return; }
        onDo(a.name, { folder });
      } });
      input.webkitdirectory = true;
      return input.click();
    }
    if (a.upload) {
      // multiple: GMP's AllowMultiple dialog (the database windows' Import.., #188), every picked file in one upload
      const input = el("input", { type: "file", accept: a.upload, multiple: !!a.multiple,
        onchange: () => { if (input.files.length) onDo(a.name, a.multiple ? [...input.files] : input.files[0]); } });
      return input.click();
    }
    // copy: the answer's text goes on the browser's clipboard (the Ballistic calculator's Copy table = GMP's CopyText, which
    // says nothing when the clipboard can't be used); the write starts here in the click, as Safari wants, and waits for it
    if (a.copy) return tool.copy(Promise.resolve(box?._pending).then(() => onDo(a.name)).then(r => r?.copy ?? Promise.reject()));
    await box?._pending;
    if (!a.picture) return onDo(a.name);
    try { onDo(a.name, await rasterize(a.picture, a.scale ?? 2), true); } catch (e) { failed(e); }
  },

  // Text on the browser's clipboard, from a promise: a ClipboardItem that waits for it where the browser has one, else writeText
  // once it comes; a refusal or no text leaves the clipboard as it was, without a message (GMP's CopyAsync)
  copy(text) {
    try {
      if (window.ClipboardItem && navigator.clipboard?.write)
        return navigator.clipboard.write([new ClipboardItem({ "text/plain": text.then(t => new Blob([t], { type: "text/plain" })) })]).catch(() => {});
    } catch { /* a ClipboardItem that takes no promise: writeText below */ }
    return text.then(t => navigator.clipboard?.writeText(t)).catch(() => {});
  },

  // A file in a Do answer (the Cartridge Designer's Save as..): saved through the browser's download. Binary files
  // (the shot group picture) come base64 encoded.
  save(f) {
    const type = f.type || "application/octet-stream";
    const bytes = f.base64 ? fromBase64(f.text) : f.text;
    const url = URL.createObjectURL(new Blob([bytes], { type }));
    // GMP's "Show exported file" opens the file in the system's viewer; here a new tab, when the browser can show the type.
    // A file meant only to be shown (download: false, the powder search's Show items) is downloaded when the tab is blocked.
    const show = f.show && /^(image\/|text\/|application\/(json|xml|pdf))/.test(type) && window.open(url, "_blank");
    if (f.download !== false || !show) {
      const a = el("a", { href: url, download: f.name });
      document.body.append(a); a.click(); a.remove();
    }
    setTimeout(() => URL.revokeObjectURL(url), show ? 60000 : 1000);
  },

  // the rows as nodes; rows with the same group side by side in a grid ("name:4" asks for four fixed columns)
  rows(list, onSet, onDo) {
    const rows = [], groups = new Map();
    for (const r of list) {
      const node = tool.row(r, onSet, onDo);
      if (!r.group) { rows.push(node); continue; }
      if (!groups.has(r.group)) {
        const cols = r.group.split(":")[1];
        const g = el("div", { class: "tgroup" + (cols ? ` c${cols}` : "") }); groups.set(r.group, g); rows.push(g);
      }
      groups.get(r.group).append(node);
    }
    for (const g of groups.values()) if (g.classList.contains("cdb")) dbSplit(g);   // a database window's divider (GMP 1.1.11)
    return rows;
  },
  row(r, onSet, onDo) {
    const key = r.key, pre = (tool.prefix || "t") + ":" + (key ?? "");
    const id = uid();   // the row's control; id-l its label, id-e its error (G-03, G-19)
    // GMP's "…" after a box (CaliberRowViewModel.EditTextCommand = EditTextAsync in a larger window): the editor opens on
    // the box's current text and its OK sends the row's value
    // GMP's PropertyGrid buttons on a row: ★ assistant (Assist_Mc_Tip), ◇ info window (Info_Tip), ✎ editor (Field_Edit)
    const rowButtons = (r, onDo) => [
      r.action && glyph({ class: "assist", title: info?.assistTip || "Assistant", "data-key": pre + ":assist", onclick: () => onDo(r.action) }, "★"),
      r.info && glyph({ class: "assist", title: info?.infoTip || "Information", "data-key": pre + ":info", onclick: () => onDo(r.info) }, "ⓘ"),
      r.edit && glyph({ class: "assist", title: info?.editTip || "Edit", "data-key": pre + ":edit", onclick: () => onDo(r.edit) }, "✎"),
    ].filter(Boolean);
    const editorButton = (r, get, set, lines) => el("button", { class: "assist dots", title: r.editor, "aria-label": r.editor, "data-key": pre + ":editor", disabled: !!r.readOnly,
      onclick: async () => { const t = await editText(r.label, get(), lines); if (t != null && t !== get()) set(t); } }, "…");
    switch (r.kind) {
      case "heading": return el("div", { class: "theading" }, r.label);
      case "progress": return el("progress", { class: "tprogress", max: "1", value: String(r.value ?? 0) });   // GMP's ProgressBar (the calibration's fit)
      case "note": return el("p", { class: "tnote " + (r.tone || "") }, r.text);
      // a keyed info row is clickable (GMP's ListBox selection: the database window's detail rows frame their dimension)
      case "info": return el("div", { class: "trow" + (r.tone ? " " + r.tone : "") + (r.key ? " pick" : ""), onclick: r.key ? () => onSet(r.key, {}) : null },
        el("span", { class: "label" }, r.label), el("span", { class: "text" }, r.text), el("span", { class: "unit" }, r.unit || ""));
      case "text": {
        // a live row (GMP's TextBox binding, the picture picker's Filter) is sent after a short rest in the typing; Enter / blur
        // send only what the typing has not sent yet
        let typing = null;
        const box = el("input", { type: "text", value: r.text ?? "", readOnly: !!r.readOnly, "data-key": key, "data-orig": r.text ?? "", title: r.tip || null, spellcheck: "false",
          id, "aria-invalid": r.error ? "true" : null, "aria-describedby": r.error ? id + "-e" : null,
          ...(r.placeholder ? { placeholder: r.placeholder } : {}),   // GMP's PlaceholderText (the burn rate chart's search)
          ...(r.maxLength ? { maxlength: String(r.maxLength) } : {}),   // GMP's TextBox MaxLength
          oninput: r.live ? e => { clearTimeout(typing); typing = setTimeout(() => { typing = null; if (e.target.value !== e.target.dataset.orig) onSet(key, { text: e.target.value }); }, 150); } : null,
          onchange: e => { if (typing) { clearTimeout(typing); typing = null; } if (!r.live || e.target.value !== e.target.dataset.orig) e.target._pending = onSet(key, { text: e.target.value }); },
          onkeydown: e => { if (e.key === "Enter") { if (r.fieldKeys) enterCommit(e); else { e.preventDefault(); e.target.dispatchEvent(new Event("change")); } } } });
        if (r.fieldKeys) selectOnClick(box);   // GMP's FieldKeys.SelectOnClick (the calibration window's boxes)
        const row = el("div", { class: "trow" + (r.error ? " bad" : "") + (r.strong ? " strong" : "") + (r.tone ? " " + r.tone : "") + (r.min != null ? " tslide" : "") + (r.buttonLabel ? " tbtn" : "")
          // GMP 0.1.378 (#244): a text row with its … editor and no unit (the designer's Datasheet URL) spans the unit column
          + (r.editor && !r.unit && !r.buttonLabel && !(r.action || r.info || r.edit) && r.min == null ? " teditor" : "") },
          el("label", { class: "label", title: r.tip || null, for: id, id: id + "-l" }, r.label), box,
          r.buttonLabel ? el("span", { class: "unit tassist" }, r.unit || "", el("button", { disabled: !r.buttonAction, onclick: () => onDo(r.buttonAction) }, r.buttonLabel))   // GMP's button docked beside the box
          : r.action || r.info || r.edit ? el("span", { class: "unit tassist" }, r.unit || "", ...rowButtons(r, onDo))
          : r.editor ? el("span", { class: "unit tassist" }, r.unit || "", editorButton(r, () => box.value, t => { box.value = t; onSet(key, { text: t }); }, false))
          // GMP's ruler after the unit (the Cartridge Designer's rows, #207): cycles the row's unit; Tab skips it like GMP's IsTabStop="False"
          : r.ruler ? el("span", { class: "unit tassist" }, r.unit || "", glyph({ class: "ruler", title: r.unitTip || "Change unit",
              tabindex: "-1", "data-key": pre + ":ruler", disabled: !!r.readOnly, onclick: () => onDo(r.ruler) }, "⇄"))
          // GMP's unit ComboBox in the unit column (the calibration window's pc / pcd, #185): a pick sends the unit key's choice
          : r.unitKey ? el("span", { class: "unit" }, el("select", { "data-key": r.unitKey, title: r.unitTip || null, "aria-label": r.unitTip || null,
              disabled: !!r.readOnly, onchange: e => onSet(r.unitKey, { choice: +e.target.value }) },
              (r.choices || []).map((c, i) => el("option", { value: String(i), selected: i === r.choice }, c))))
          : el("span", { class: "unit" }, r.unit || ""));
        // GMP's Slider under the box (Powder Calibration's parameters): the box follows while it moves, the release sends the value
        if (r.min != null) {
          // GMP's Slider recomputes while it moves: every move goes to the server, one request in flight, the newest value waiting
          let busy = false, next = null;
          const live = async v => {
            if (busy) { next = v; return; }
            busy = true;
            try { do { const x = next ?? v; next = null; await onSet(r.sliderKey || key, { text: x }, true); } while (next != null); }
            finally { busy = false; }
          };
          row.append(el("input", { type: "range", min: String(r.min), max: String(r.max), step: String(r.step), value: String(r.value), disabled: !!r.readOnly, title: r.tip || null,
            "aria-labelledby": id + "-l",
            oninput: e => { box.value = String(Number((+e.target.value).toPrecision(6))); live(e.target.value); },
            onchange: e => onSet(r.sliderKey || key, { text: e.target.value }) }));
        }
        // G-19: the server's reason under the box, not only in a tooltip
        if (r.error) row.append(el("div", { class: "terror", id: id + "-e" }, r.error));
        return row;
      }
      case "textarea": {
        const area = el("textarea", { "data-key": key, id, spellcheck: "false", rows: "8", onchange: e => { e.target._pending = onSet(key, { text: e.target.value }); } }, r.text ?? "");
        return el("div", { class: "trow tarea" }, el("label", { class: "label", for: id }, r.label), area,
          r.editor ? el("span", { class: "unit tassist" }, editorButton(r, () => area.value, t => { area.value = t; onSet(key, { text: t }); }, true)) : el("span", { class: "unit" }));
      }
      case "select": return el("div", { class: "trow" }, el("label", { class: "label", for: id }, r.label),
        el("select", { "data-key": key, id, disabled: !!r.readOnly, onchange: e => onSet(key, { choice: +e.target.value }) },
          r.choices.map((c, i) => el("option", { value: String(i), selected: i === r.choice }, c))),
        r.action ? el("span", { class: "unit tassist" }, ...rowButtons(r, onDo)) : el("span", { class: "unit" }));
      case "check": return el("label", { class: "trow tcheck", title: r.tip || null }, el("span", { class: "label" }, r.label),
        el("input", { type: "checkbox", checked: !!r.checked, disabled: !!r.readOnly, "data-key": key, onchange: e => onSet(key, { checked: e.target.checked }) }), el("span"));
      // G-13: a pickable table is a grid of rows, the selected row its active descendant
      // 01 W-11: a table to read only is a named, focusable region, so the keyboard scrolls it (a wide one on a phone)
      case "table": {
        // selected: GMP's SelectionMode="Multiple" (the database windows, #278): the rows selected together; choice is the one the
        // details show, lead the one the last click or key was on. A click with Shift held goes as "range", with Ctrl / Cmd as "add"
        const multi = r.selected ? new Set(r.selected) : null, many = multi?.size > 1, lead = r.lead ?? r.choice ?? -1;
        const isSel = i => multi ? multi.has(i) : r.choice === i;
        const held = e => !!multi && (e.shiftKey || e.ctrlKey || e.metaKey || e.altKey);
        const how = e => e.shiftKey ? "range" : e.ctrlKey || e.metaKey ? "add" : "select";
        return columnWidths(r, el("div", { class: "ttable" + (r.cols?.length >= 4 ? " wide" : ""), tabindex: 0, "data-key": r.pick ? key : null,
        ...(r.pick ? { role: "grid", "aria-label": r.label || null, "aria-multiselectable": multi ? "true" : null, "aria-activedescendant": lead >= 0 && lead < r.cells.length ? id + "-" + lead : null }
          : { role: "region", "aria-label": r.label || r.cols?.filter(Boolean).join(", ") || null }),
        // GMP's ListBox keys: Up / Down move the selection (a tree's group row is selected, not opened), on a tree's selected
        // group Enter / Space toggle it, Right opens it, Left closes it (DbWindow.OnListKeyDown)
        onkeydown: r.pick ? e => {
          const i = r.choice ?? -1, n = r.cells.length;
          if (e.key === "ArrowDown" || e.key === "ArrowUp") {
            const j = Math.max(0, Math.min(n - 1, lead +(e.key === "ArrowDown" ? 1 : -1))), range = multi && e.shiftKey;
            if (j !== lead || (many && !range)) onSet(key, r.tree ? { choice: j, text: range ? "range" : "select" } : { choice: j });
          }
          else if (multi && n && (e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && e.key.toLowerCase() === "a") onSet(key, { choice: Math.max(0, i), text: "all" });   // GMP's ListBox: select all
          else if (many || held(e)) return;   // the keys below are one row's, without a modifier (DbWindow.OnListKeyDown)
          else if (r.tree && i >= 0 && (e.key === "Enter" || e.key === " ")) onSet(key, { choice: i, text: "toggle" });
          else if (r.tree && i >= 0 && (e.key === "ArrowRight" || e.key === "ArrowLeft")) onSet(key, { choice: i, text: e.key === "ArrowRight" ? "open" : "close" });
          else if (r.delete && i >= 0 && e.key === "Delete") onDo(r.delete);   // GMP's Delete on a list = its Remove button
          else if (r.action && !r.tree && i >= 0 && e.key === "Enter") onDo(r.action, String(i));   // a row's double-click action by Enter (the Kolbe list's Use in the load)
          else return;
          e.preventDefault(); e.stopPropagation();
        } : null }, el("table", r.pick ? { role: "presentation" } : {},
        r.cols && el("thead", r.pick ? { role: "rowgroup" } : {}, el("tr", r.pick ? { role: "row" } : {}, r.checks && el("th", r.pick ? { role: "columnheader" } : {}, r.label || null), r.cols.map((c, i) => r.sort?.[i]
          ? el("th", { class: "sort", title: T("Web_Sort", "Sort"), role: r.pick ? "columnheader" : null, onclick: () => onSet(key, { text: r.sort[i] }) }, c) : el("th", r.pick ? { role: "columnheader" } : {}, c)))),
        el("tbody", r.pick ? { role: "rowgroup" } : {}, r.cells.map((cells, i) => el("tr", { class: (r.pick ? "pick" : "") + (isSel(i) ? " selected" : "") + (multi && lead === i ? " lead" : "") + (r.bold?.includes(i) ? " bold" : "") + (r.dim?.includes(i) ? " dim" : "") + (r.rowButtons?.[i] ? " rbtn rbtn-" + r.rowButtons[i] : ""),
          ...(r.pick ? { role: "row", id: id + "-" + i, "aria-selected": String(isSel(i)) } : {}),
          // Shift+click selects rows, not the page's text; the list still takes the focus for its keys
          onmousedown: multi ? e => { if (e.shiftKey && e.button === 0) { e.preventDefault(); e.currentTarget.closest(".ttable").focus({ preventScroll: true }); } } : null,
          onclick: r.pick ? e => onSet(key, held(e) ? { choice: i, text: how(e) } : { choice: i }) : null,
          ondblclick: r.action ? e => { if (!held(e)) onDo(r.action, String(i)); } : null,   // quick Ctrl+clicks only select
          // GMP's list ContextMenu: a right-click selects the row (a tree's group row too, without opening it) and shows the
          // table's menu actions, enabled as the server has them after the selection
          oncontextmenu: r.menu ? async e => {
            e.preventDefault(); e.stopPropagation();
            let menu = r.menu;
            if (!isSel(i)) {   // on one of several selected rows the menu is for them all
              const v = await onSet(key, r.tree ? { choice: i, text: "select" } : { choice: i });
              const find = list => list?.find(x => x.key === key && x.kind === "table") ?? list?.map(x => find(x.rows)).find(Boolean);
              menu = find(v?.tool?.rows)?.menu ?? menu;
            }
            // a "-" item is GMP's Separator (the database windows' Gordon's side group, #193)
            popup(e.clientX, e.clientY, menu.map(a => a.name === "-" ? "-" : { label: a.label, title: a.key, enabled: () => a.enabled, run: () => tool.run(a, onDo) }));
          } : null },
          r.checks && el("td", { class: "tick", role: r.pick ? "gridcell" : null }, r.checks[i] == null ? null : el("input", { type: "checkbox", checked: r.checks[i], onclick: e => e.stopPropagation(),
            onchange: e => onSet(key, { choice: i, checked: e.target.checked }) })),
          cells.map(c => el("td", r.pick ? { role: "gridcell" } : {}, c))))))));
      }
      case "list": {   // GMP's templated ListBox (the powder search's ResultList): a title over a wrap of toned cells, the pressure mark right
        const n = r.items.length;
        const menuFor = async (e, i) => {
          e.preventDefault(); e.stopPropagation();
          let menu = r.menu;
          if (r.choice !== i) {
            const v = await onSet(key, { choice: i });
            const find = list => list?.find(x => x.key === key && x.kind === "list") ?? list?.map(x => find(x.rows)).find(Boolean);
            menu = find(v?.tool?.rows)?.menu ?? menu;
          }
          popup(e.clientX, e.clientY, menu.map(a => ({ label: a.label, title: a.key, enabled: () => a.enabled, run: () => tool.run(a, onDo) })));
        };
        return el("div", { class: "tlist", tabindex: 0, "data-key": key, role: "listbox", "aria-label": r.label || null,   // G-13
          "aria-activedescendant": r.choice >= 0 && r.choice < n ? id + "-" + r.choice : null, onkeydown: e => {
          const i = r.choice ?? -1;
          if (e.key === "ArrowDown" || e.key === "ArrowUp") {
            const j = Math.max(0, Math.min(n - 1, i + (e.key === "ArrowDown" ? 1 : -1)));
            if (j !== i) onSet(key, { choice: j });
          }
          else if (r.delete && i >= 0 && e.key === "Delete") onDo(r.delete);
          else return;
          e.preventDefault(); e.stopPropagation();
        } }, r.items.map((it, i) => el("div", { class: "titem" + (r.choice === i ? " selected" : ""), role: "option", id: id + "-" + i, "aria-selected": String(r.choice === i), onclick: () => onSet(key, { choice: i }),
          oncontextmenu: r.menu ? e => menuFor(e, i) : null },
          el("div", { class: "tmain" }, el("div", { class: "ttitle" }, it.title),
            el("div", { class: "tcells" }, it.cells.map(c => el("span", { class: "tcell" + (c.bold ? " bold" : "") + (c.tone === -2 ? " out" : c.tone >= 0 ? " band" + c.tone : "") }, c.text)))),
          it.mark ? pressureMark(it.mark, 26) : el("span", { class: "tmark" }))));
      }
      case "svg": {
        const d = el("div", { class: "tsvg", "data-key": key || null, onclick: e => {
          // a propellant's picture (data-show: GMP's ShowCommand on the image's Tapped, which opens it in the system
          // viewer): its JPEG in a new tab under GMP's name for it, downloaded when the tab is blocked
          const shown = e.target.closest("img[data-show]");
          if (shown) { tool.save({ name: shown.dataset.show, text: shown.src.slice(shown.src.indexOf(",") + 1), type: "image/jpeg", base64: true, show: true, download: false }); return; }
          if (!key) return;
          const p = e.target.closest("[data-pick]");
          // a picked dimension: the redraw focuses the selected row's box with its value selected (the Cartridge Designer's
          // OnDimensionClicked: Focus + SelectAll, #183)
          if (p) { const dlg = d.closest("dialog"); if (dlg) dlg.dataset.focusSel = "1"; onSet(key, { choice: +p.dataset.pick }); }
          else { const c = e.target.closest("[data-col]"); if (c) onSet(key, { text: c.dataset.col }); }   // a drawing's dimension (GMP's DimensionClicked)
        } });
        d.innerHTML = r.text;
        if (r.fit) {   // GMP's control fills its column (DbWindow's drawing / vivacity chart): a picture drawn for another width asks for one at the box's width
          const svg = d.querySelector("svg");
          const drawn = +(svg?.getAttribute("width") ?? 0), min = +(svg?.dataset.fitMin ?? 0);   // a picture at its MinWidth scrolls in a narrower box (Chrono vs Sim)
          const ro = new ResizeObserver(() => {
            const w = Math.round((d.querySelector(".tpic") ?? d).clientWidth);
            if (w > 0 && Math.abs(w - drawn) > 4 && !(w < drawn && drawn <= min)) { ro.disconnect(); onSet(r.fit, { text: String(w) }); }
          });
          ro.observe(d);
        }
        if (key) tool.handles(d, key, onSet);
        GMP.shotgroups?.(d, key, onSet, onDo);   // the shot groups window's target (js/shotgroups.js)
        GMP.bpgraphs?.(d);                       // the black powder graphs' pointer (js/bpgraphs.js)
        GMP.burnrate?.(d, key, onSet);           // the burn rate chart's ranked list: its keys (js/extras.js)
        return d;
      }
      case "chart": {   // GMP's ChartView in a dialog (the powder search's results diagram): the page's own chart at a fixed aspect
        const d = el("div", { class: "tchart", "data-key": key || null });
        const readout = el("div", { class: "treadout" });   // GMP's Readout TextBlock on the ChartView's toolbar line (#139)
        const svg = chart(r.chart, { w: 600, h: 330 }, { readout });
        d.append(readout, svg ?? el("p", { class: "dim" }, "No curve yet."));
        return d;
      }
      case "button": return el("div", { class: "trow" }, el("span", { class: "label" }, r.text ?? ""), el("button", { disabled: !r.action, "data-key": pre + ":button:" + r.label, onclick: () => onDo(r.action) }, r.label), el("span"));
      // GMP's row of dialog buttons (the powder search's Sort by / Results: Text / Results: HTML): a button with a menu opens
      // its items as a popup like GMP's Button.Flyout, the others run like the footer's
      case "buttons": return el("div", { class: "tbuttons" }, r.buttons.map(a => {
        const b = el("button", { disabled: !a.enabled, title: shownKey(a.key), "data-key": pre + ":btn:" + a.label, "aria-haspopup": a.menu ? "menu" : null, onclick: e => { e.stopPropagation();
          if (a.menu) openMenu(b, "tool:" + a.label, toolMenuItems(a.menu, onDo, null));
          else tool.run(a, onDo, null); } }, a.label, a.menu ? el("span", { class: "caret" }, " ▾") : null);
        return b; }));
      // GMP 0.1.417's column filters over the caliber list, and how many calibers are listed
      case "filters": return el("div", { class: "tbuttons filters" }, filterButtons(pre, r.filters, (i, group, on) => onSet(key, { choice: i, text: group, checked: on })),
        el("span", { class: "dim" }, r.text));
      // the tabs pattern (G-10): one tab stop, Left / Right / Home / End pick the next tab; the keys keep the focus over the redraw
      case "tabs": return el("div", { class: "ttabs", role: "tablist", onkeydown: e => {
        const n = r.choices.length, i = r.choice ?? 0;
        const j = e.key === "ArrowRight" ? (i + 1) % n : e.key === "ArrowLeft" ? (i - 1 + n) % n : e.key === "Home" ? 0 : e.key === "End" ? n - 1 : null;
        if (j == null || e.ctrlKey || e.metaKey || e.altKey) return;
        e.preventDefault(); e.stopPropagation();
        e.currentTarget.children[j]?.focus();
        if (j !== i) onSet(key, { choice: j });
      } }, r.choices.map((c, i) =>
        el("button", { class: "atab" + (i === r.choice ? " on" : ""), role: "tab", "aria-selected": String(i === r.choice), tabindex: i === (r.choice ?? 0) ? "0" : "-1",
          "data-key": pre + ":tab:" + i, onclick: () => onSet(key, { choice: i }) }, c)));
      case "panel": return el("div", { class: "tpanel" }, tool.rows(r.rows, onSet, onDo));
      default: return el("div", { class: "tnote dim" }, `(${r.kind})`);
    }
  },
  // Drag handles on a server picture (Powder Calibration's Ba / z1 / z2 dots): the svg carries its plot box and y scale
  // (data-plot "x y w h", data-yperba), each handle a data-handle name. The dot follows the pointer inside the plot and
  // the release sends "name:z:y:shift" in chart units, as GMP's chart view reports a drag.
  handles(d, key, onSet) {
    const svg = d.querySelector("svg[data-plot]");
    if (!svg) return;
    const [px, py, pw, ph] = svg.dataset.plot.split(" ").map(Number), yPerBa = +svg.dataset.yperba;
    const vb = svg.viewBox.baseVal;
    const toSvg = e => { const b = svg.getBoundingClientRect(); return [vb.x + (e.clientX - b.left) * vb.width / b.width, vb.y + (e.clientY - b.top) * vb.height / b.height]; };
    svg.querySelectorAll("[data-handle]").forEach(h => {
      const name = h.dataset.handle, dot = svg.querySelector(`[data-dot="${name}"]`);
      let at = null;
      h.onpointerdown = e => {
        if (e.button !== 0) return;
        e.preventDefault(); h.setPointerCapture(e.pointerId); at = null; h.classList.add("drag");
      };
      h.onpointermove = e => {
        if (!h.hasPointerCapture(e.pointerId)) return;
        let [x, y] = toSvg(e);
        x = name === "Ba" ? px : Math.min(Math.max(x, px), px + pw);
        y = Math.min(Math.max(y, py), py + ph);
        at = [x, y];
        for (const c of [h, dot]) if (c) { c.setAttribute("cx", x); c.setAttribute("cy", y); }
      };
      h.onpointerup = e => {
        if (!h.hasPointerCapture(e.pointerId)) return;
        h.releasePointerCapture(e.pointerId); h.classList.remove("drag");
        if (!at) return;
        const z = (at[0] - px) / pw, ba = (py + ph - at[1]) / yPerBa;
        onSet(key, { text: `${name}:${z.toFixed(4)}:${ba.toFixed(4)}:${e.shiftKey ? 1 : 0}` });
      };
    });
  },
};

window.GMP = { $, el, sv, T, closeText, call, change, save, notice, failed, refresh, restartPage, show, ask, editText, menu, popup, tool, rasterize, num, openWith, openDb, openDbFor, pref, setPref, theme, setTheme, sizes, setSizes, setExpert, setArrangementAtStartup, setView,
  look: () => look, relook, onLook: fn => lookHooks.push(fn),
  chartSvg: (c, opts) => chart(c, { w: c.layout?.w, h: c.layout?.h }, opts), chartData,
  winRect: applyWinRect, state: () => state, info: () => info, tabs, onRender: fn => renderHooks.push(fn), keepFocus, visibleKey, idle: () => queue, toolbar: updateToolbar,
  wait, changing: id => changing.includes(id) };

// settled once the start below has opened its windows (the arrangement question), so js/update.js asks after them
let startDone;
GMP.started = new Promise(r => { startDone = r; });
(async function start() {
  try { await startPage(); } finally { startDone(); }
})();
async function startPage() {
  if (pref("theme", "")) document.documentElement.dataset.theme = theme(); else delete document.documentElement.dataset.theme;
  // the old "text" pref (the root font size in px) becomes the GUI text factor
  const oldText = parseFloat(pref("text", ""));
  if (Number.isFinite(oldText)) { try { localStorage.removeItem("gmp.text"); } catch { } }
  const startSizes = Number.isFinite(oldText) ? { gui: oldText / 13 } : {};
  setSizes(startSizes);
  initSplits();
  hookWinDrag();
  showMonoIcons(monoIcons());
  render();
  listLoads();
  loadRecent();
  loadLanguages();
  try {
    info = await call("GET", "api/info");
    if (info.sizes) { sizeRange = info.sizes; setSizes(startSizes); }   // GMP's ViewSizes range: an old or bad factor is clamped or 1
    if (info.skipToContent) $("skip").textContent = info.skipToContent;   // GMP's Web_SkipToContent
    pageTexts();
    $("skip").onclick = e => { e.preventDefault(); if (!$("main").hidden) $("main").focus(); };   // no #main in the address (the #open window uses the hash)
    showMonoIcons(monoIcons());   // the server's View ▸ Mono icons
    applySaved();   // the panels and splits depend on the mode (View ▸ Expert mode)
    buildMenus();   // GMP's menus as data (info.menus), their texts (info.texts) in the GUI language
    renderMenus();
    renderToolbar();
    updateToolbar();
    $("main").addEventListener("pointermove", infoPointerMoved);
    $("main").addEventListener("pointerleave", clearInfo);
    if (!info.dbAvailable) { $("dbwarn").hidden = false; $("dbwarn").textContent = info.texts?.Db_Unavailable   // GMP's DbReason text (01 W-4)
      ? T("Db_Unavailable").replace("{0}", info.dbReason || "") : `The Gordon's Reloading Tool database is not available: ${info.dbReason || "unknown reason"}. Loads still calculate; the database lists are empty.`; }
    for (const s of await call("GET", "api/sessions")) tabs.set(s.id, { header: s.header, changed: s.changed, loadsFile: s.loadsFile, modelTag: !!s.modelTag });
    hookTabDrag();
    hookTabScroll();
    $("addtab").onclick = newLoad;
    $("tabs").addEventListener("keydown", tabKeys);
    project = await call("GET", "api/project");
    applyProject(project);
    GMP.onLook(refreshProject);
    for (const n of info.startNotices || []) notice(n, true);   // GMP's start-up boxes: recovered copies, missing session loads
  } catch (e) { failed(e); }
  const id = location.hash.slice(1);
  if (id === "open") { history.replaceState(null, "", location.pathname); render(); openFromFolder(); }
  else if (id && tabs.has(id)) pickTab(id);
  else if (info?.onTop && tabs.has(info.onTop)) pickTab(info.onTop);   // the last session's tab on top
  else if (tabs.size) pickTab([...tabs.keys()].pop());
  else render();
  // GMP asks for the arrangement at start-up, once per program start (here: the first page after a server start); not in
  // a second window of the same page
  if (id !== "open" && info.arrangementAtStartup !== false) {
    try { if ((await call("POST", "api/arrangement/ask")).ask) GMP.chooseArrangement?.(); } catch (e) { failed(e); }
  }
}
