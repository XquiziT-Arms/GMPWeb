// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// GMP's cartridge drawing pane (Cartridge | Chamber, dimension lines, values table), its large drawing window and the appendix
// tabs under the results (notes, measurements, pictures, shot groups). The server lays out and paints the drawing
// (Features/Drawing.cs); this file places it, and sends the tab edits back.
(() => {
  const { $, el, sv, call, change, notice, popup, onRender, menu } = GMP;
  const pref = (k, d) => { try { return localStorage.getItem("gmp." + k) ?? d; } catch { return d; } };
  const setPref = (k, v) => { try { localStorage.setItem("gmp." + k, v); } catch { } };

  // ---------- GMP's preset drawing colours, as CSS variables for the SVG's fills ----------
  // (read again when the Appearance window applies another preset: GMP.relook)
  const colourStyle = el("style");
  document.head.append(colourStyle);
  function loadColours() {
    return call("GET", "api/drawing/colours").then(c => {
      const vars = set => Object.entries(set).map(([k, v]) => `--dw-${k}: ${v};`).join(" ");
      colourStyle.textContent = `:root { ${vars(c.light)} }
@media (prefers-color-scheme: dark) { :root:not([data-theme="light"]) { ${vars(c.dark)} } }
:root[data-theme="dark"] { ${vars(c.dark)} }`;
    }).catch(() => { });
  }
  loadColours();
  GMP.onLook(loadColours);

  // GMP's View menu drawing entries, kept by the server like GMP's session (/api/info view; Dimensioning and Values table
  // on, 3D-effect and Glow off by default as in GMP; Glow draws only with 3D)
  const DEFAULTS = { dimensioning: true, valuesTable: true, effect3D: false, glow: false };
  const flag = k => GMP.info().view?.[k] ?? DEFAULTS[k];
  const flip = k => GMP.setView({ [k]: !flag(k) }).then(redraw);
  for (const [text, k] of [["Cmd_Dimensioning", "dimensioning"], ["Cmd_ValuesTable", "valuesTable"], ["Cmd_Effect3D", "effect3D"], ["Cmd_EffectGlow", "glow"]])
    menu("Menu_View", { text, run: () => flip(k), check: () => flag(k) });

  // the 3D marks are shaded server-side from the preset the page shows, so the theme goes with the request
  const theme = () => document.documentElement.dataset.theme || (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
  const query = (extra) => `dims=${flag("dimensioning")}&table=${flag("valuesTable")}&effect3d=${flag("effect3D")}&glow=${flag("glow")}&theme=${theme()}&look=${GMP.look()}&text=${GMP.sizes().dia}&${extra}`;
  new MutationObserver(() => { lastTag = ""; redraw(); }).observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
  matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => { lastTag = ""; redraw(); });

  // ---------- the pane: GMP's Cartridge | Chamber tab strip over the drawing ----------
  let kind = pref("drawing.kind", "cartridge");   // cartridge | chamber
  let seq = 0, lastTag = "";   // the shown picture's tag: the server answers "same" for it instead of sending it again (05 M5)
  const box = $("drawing");
  const head = el("div", { class: "tabstrip dw-head" });
  const pic = el("div", { class: "dw-pic" });
  box.append(head, pic);

  // The picture fills its panel: on a wide screen the panel's height is its row of the column (the vertical slider),
  // on a narrow one the panel grows with the picture and the width decides. Measured when the panel's size changes
  // (05 M5: not read straight after a render, which forced a layout on every edit); a new size draws again.
  let size = null;
  function measure() {
    const w = Math.max(240, box.clientWidth - 22);
    const fixed = getComputedStyle(box.parentElement).display === "grid";
    const h = fixed ? Math.max(120, box.clientHeight - head.offsetHeight - 22) : Math.round(Math.min(420, Math.max(220, w * 0.78)));
    return [w, h];
  }
  new ResizeObserver(() => {
    if (!size || !box.clientWidth) return;   // the first draw measures; a hidden panel keeps its size
    const now = measure();
    if (now[0] === size[0] && now[1] === size[1]) return;
    size = now;
    redraw();
  }).observe(box);

  function redraw() { if (GMP.state()) drawAll(GMP.state()); }

  async function draw(s) {
    box.hidden = false;
    head.replaceChildren(...[["cartridge", GMP.T("Cd_TabCartridge", "Cartridge")], ["chamber", GMP.T("Cd_TabChamber", "Chamber")]]   // GMP's DocumentView tab texts (01 W-4)
      .map(([k, label]) =>
      el("button", { class: "atab" + (kind === k ? " on" : ""), "aria-pressed": String(kind === k), "data-key": "drawing-" + k,   // G-21
        onclick: () => { kind = k; setPref("drawing.kind", k); lastTag = ""; redraw(); GMP.toolbar(); } }, el("span", { class: "t" }, label))));
    if (box.classList.contains("off")) return;
    if (GMP.changing(s.id)) { ++seq; return; }   // more changes are out: their answer's render reads the picture, not this stale state
    const [w, h] = size ?? (size = measure());
    const my = ++seq;
    try {
      const d = await call("GET", `api/s/${s.id}/drawing?kind=${kind}&w=${w}&h=${h}&${query("zoom=true&export=true")}&have=${lastTag}`);
      if (my !== seq || GMP.state()?.id !== s.id) return;
      if (d.same || d.tag === lastTag) return;
      lastTag = d.tag;
      pic.innerHTML = d.svg;
      wire(pic, s);
      markSelected();
    } catch (e) { if (my === seq) { lastTag = ""; pic.replaceChildren(el("p", { class: "dim" }, e.message)); } }
  }
  // the open large window follows the pane: its kind, the load's changes, the View menu's effects and the theme
  const drawAll = s => { draw(s); drawWin(s); };

  // Clicking a dimension line selects it (GMP's main window frames it; the designer and DB windows also pick its column).
  let selected = "";
  function wire(root, s) {
    for (const g of root.querySelectorAll("g.dim")) g.addEventListener("click", () => { selected = selected === g.dataset.col ? "" : g.dataset.col; markSelected(); });
    root.querySelector("g.dw-zoom")?.addEventListener("click", () => zoom(s));
    root.querySelector("g.dw-export")?.addEventListener("click", () => GMP.tool.open("exportdrawing", {}, { session: s.id }));   // GMP's image export window
  }

  function markSelected() {
    for (const g of document.querySelectorAll("#drawing g.dim, #dw-zoom g.dim")) g.classList.toggle("sel", !!selected && g.dataset.col === selected);
  }

  // ---------- GMP's large drawing window (CartridgeDrawingWindow): GRT's CAD sheet with GRT's zoom, pan and navigator ----------
  // The server lays the sheet out at the view's size × zoom (DrawingZoom: steps of 1.5 up to 7680 px, the scroll kept
  // under the pointer); the page shifts it by −scroll, drags it when zoomed, paints GRT's navigator (the sheet at a
  // tenth top right, the visible part in it, draggable), resets on Ctrl/Cmd-click, and takes GMP's keys. The window
  // follows the pane's Cartridge | Chamber tab, the load's changes and the View menu's effects, and closes with the last load.
  const STEP = 1.5, MAX_PX = 7680;
  const zm = { zoom: 1, x: 0, y: 0 };
  let win = null, view = null, sheet = null, navArea = null, navDraft = null, winTitle = null, winSeq = 0, winSvg = "", grab = null, navGrab = null, moved = false;
  const trunc = Math.trunc;
  const viewSize = () => [view.clientWidth, view.clientHeight];
  const maxZoom = (w, h) => Math.max(1, MAX_PX / Math.max(w, h));
  function clampScroll(z, x, y, w, h) {
    if (z <= 1) return [0, 0];
    return [Math.min(Math.max(x, -0.8 * w), z * w - 0.2 * w), Math.min(Math.max(y, -0.8 * h), z * h - 0.2 * h)];
  }
  function wheelZoom(delta, ax, ay) {   // DrawingZoom.Wheel
    const [w, h] = viewSize();
    if (w < 1 || h < 1 || !delta || Number.isNaN(delta)) return;
    const z = Math.min(Math.max(zm.zoom * Math.pow(STEP, Math.min(Math.max(delta, -1), 1)), 1), maxZoom(w, h));
    const keep = (scroll, at, len) => { const px = Math.min(Math.max(scroll + at, 0), zm.zoom * len); return scroll + px / (zm.zoom * len) * (z * len) - px; };
    const [x, y] = clampScroll(z, keep(zm.x, ax, w), keep(zm.y, ay, h), w, h);
    const re = z !== zm.zoom;
    zm.zoom = z; zm.x = x; zm.y = y;
    if (re) drawWin(GMP.state()); else place();
  }
  function scrollTo(x, y) { const [w, h] = viewSize(); [zm.x, zm.y] = clampScroll(zm.zoom, x, y, w, h); place(); }
  function resetZoom() { const re = zm.zoom !== 1; zm.zoom = 1; zm.x = zm.y = 0; if (re) drawWin(GMP.state()); else place(); }
  // GRT's mzarea and mzdraft (CartridgeDrawingView.NavigatorRects), in whole pixels; null at zoom 1
  function navigator() {
    const [w, h] = viewSize();
    if (!(zm.zoom > 1)) return null;
    const area = { x: w - 10 - trunc(w / 10), y: 10, w: trunc(w / 10), h: trunc(h / 10) };
    const draft = { x: trunc(area.x + zm.x / zm.zoom / 10), y: trunc(10 + zm.y / zm.zoom / 10), w: trunc(w / zm.zoom / 10), h: trunc(h / zm.zoom / 10) };
    return [area, draft];
  }
  const inRect = (r, x, y) => x >= r.x && x < r.x + r.w && y >= r.y && y < r.y + r.h;
  function place() {
    if (!sheet) return;
    sheet.style.transform = `translate(${-zm.x}px, ${-zm.y}px)`;
    const nav = navigator();
    navArea.hidden = navDraft.hidden = !nav;
    if (!nav) return;
    const put = (d, r) => { d.style.left = r.x + "px"; d.style.top = r.y + "px"; d.style.width = r.w + "px"; d.style.height = r.h + "px"; };
    put(navArea, nav[0]); put(navDraft, nav[1]);
  }
  function keyZoom(e) {   // DrawingZoom.Key
    const [w, h] = viewSize();
    switch (e.key) {
      case "Escape": case "Home": resetZoom(); break;
      case "ArrowLeft": scrollTo(zm.x - w / 8, zm.y); break;
      case "ArrowRight": scrollTo(zm.x + w / 8, zm.y); break;
      case "ArrowUp": scrollTo(zm.x, zm.y - h / 8); break;
      case "ArrowDown": scrollTo(zm.x, zm.y + h / 8); break;
      case "PageUp": scrollTo(zm.x, zm.y - h); break;
      case "PageDown": scrollTo(zm.x, zm.y + h); break;
      case "+": case "=": wheelZoom(1, w / 2, h / 2); break;
      case "-": wheelZoom(-1, w / 2, h / 2); break;
      default: return;
    }
    e.preventDefault();
  }
  function makeWin() {
    const at = e => { const r = view.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
    view = el("div", { class: "dw-view", tabindex: "0" });
    navArea = el("div", { class: "dw-nav-area", hidden: true });
    navDraft = el("div", { class: "dw-nav-draft", hidden: true });
    view.append(navArea, navDraft);
    view.addEventListener("wheel", e => {
      e.preventDefault();
      const d = e.deltaMode === 0 ? -e.deltaY / 100 : -Math.sign(e.deltaY);   // a wheel notch ≈ one step, a trackpad a part of one
      wheelZoom(d, ...at(e));
    }, { passive: false });
    view.addEventListener("pointerdown", e => {
      if (e.button !== 0) return;
      const [ax, ay] = at(e);
      const nav = navigator();
      moved = false;
      if (nav && inRect(nav[0], ax, ay)) {
        // GRT: a press on the visible part drags it; elsewhere in the navigator it does nothing
        if (inRect(nav[1], ax, ay)) { navGrab = [ax - nav[1].x, ay - nav[1].y]; view.setPointerCapture(e.pointerId); }
        e.preventDefault();
      } else if (e.ctrlKey || e.metaKey) { resetZoom(); e.preventDefault(); }
      else if (zm.zoom > 1) { grab = [zm.x + ax, zm.y + ay]; view.classList.add("grab"); view.setPointerCapture(e.pointerId); e.preventDefault(); }
    });
    view.addEventListener("pointermove", e => {
      const [ax, ay] = at(e);
      if (navGrab) {
        const [area] = navigator() ?? [{ x: 0, y: 0 }];
        const f = zm.zoom * 10;
        moved = true;
        scrollTo(Math.round(f * (ax - area.x - navGrab[0])), Math.round(f * (ay - area.y - navGrab[1])));
      } else if (grab) {
        const [x, y] = [grab[0] - ax, grab[1] - ay];
        if (Math.abs(x - zm.x) + Math.abs(y - zm.y) > 2) moved = true;
        scrollTo(x, y);
      }
    });
    const release = () => { grab = navGrab = null; view.classList.remove("grab"); };
    view.addEventListener("pointerup", release);
    view.addEventListener("pointercancel", release);
    view.addEventListener("click", e => { if (moved) { e.stopPropagation(); moved = false; } }, true);   // a pan is not a dimension click
    view.addEventListener("keydown", keyZoom);
    winTitle = el("span");
    win = el("dialog", { id: "dw-zoom", class: "dw-zoom" },
      el("div", { class: "dw-zoom-bar" }, winTitle, el("button", { class: "flat", title: GMP.closeText(), "aria-label": GMP.closeText(), onclick: () => closeWin() }, "✕")), view);
    win.addEventListener("keydown", e => { if (e.key === "Escape") { e.preventDefault(); keyZoom(e); } });   // GMP's Escape resets the zoom
    new ResizeObserver(() => { if (win.open) drawWin(GMP.state()); }).observe(view);
    document.body.append(win);
  }
  function closeWin() { if (win?.open) win.close(); }
  // GMP's OpenCartridgeDrawing: the window of the selected load, brought to the front when open; a new one starts at zoom 1
  function openWin() {
    const s = GMP.state();
    if (!s) return;
    if (!win) makeWin();
    if (!win.open) {
      zm.zoom = 1; zm.x = zm.y = 0; winSvg = "";
      win.show();
      GMP.winRect(win);   // the kept place and size (GMP's _drawingSize) before the first draw measures the view
      drawWin(s);
    }
    view.focus();
  }
  async function drawWin(s) {
    if (!win?.open) return;
    if (!s) { closeWin(); return; }
    const [w, h] = viewSize();
    if (w < 40 || h < 40) return;
    const my = ++winSeq;
    try {
      const d = await call("GET", `api/s/${s.id}/drawing/sheet?kind=${kind}&w=${w * zm.zoom}&h=${h * zm.zoom}&${query("")}`);
      if (my !== winSeq || !win.open) return;
      winTitle.textContent = d.title;
      if (d.svg === winSvg) { place(); return; }
      winSvg = d.svg;
      sheet?.remove();
      sheet = el("div", { class: "dw-sheet" });
      sheet.innerHTML = d.svg;
      view.prepend(sheet);
      wire(sheet, s);
      markSelected();
      place();
    } catch (e) { if (my === winSeq) notice(e.message, true); }
  }
  const zoom = () => openWin();
  // GMP 1.1.10's DrawingTip: the toolbar's drawing button opens what the pane shows, so its tip names that
  GMP.drawing = { window: openWin, tip: () => kind === "chamber" ? GMP.T("Drawing_Chamber", "Chamber drawing") : null };

  addEventListener("resize", () => { lastTag = ""; size = null; redraw(); });

  // ---------- the appendix: Results | tabs… | + ----------
  const app = $("appendix");
  const results = document.querySelector(".results");
  // GMP's "+" menu (Tab_Add* strings; the fallback when the server's menu can't be read, see addMenu): a kind adds an empty tab, a device entry [device, label, accept, folder] imports
  // files from this computer into a new Measurement tab (Features/Imports.cs); accept = GMP's file filter for the device
  const CSV = ".csv", XLS = ".csv,.xls,.xlsx";
  const KINDS = [["note", "Add Note"], ["report", "Add a report (in place of the standard one)"], ["pictures", "Add Pictures/Files"], "-",
    ["shotgroup", "New shot group (calculator)…"], "-", ["measurement", "Add measurement results (universal)"],
    ["Caldwell", "Import Caldwell readings (*.csv)…", CSV], ["LabradarFile", "Import Labradar file (*.csv)…", CSV],
    ["LabradarFolder", "Import Labradar folder (with radar tracking data)…", "", true],
    ["MagnetoSpeed", "Import MagnetoSpeed readings (*.csv)…", CSV], ["ProChrono", "Import ProChrono readings…", CSV],
    ["GarminXero", "Add Garmin Xero measurements (*.csv, *.xls, *.xlsx)…", XLS], ["FxConnect", "Add FX Chronograph measurements (*.csv)…", CSV],
    ["Athlon", "Add Athlon Rangecraft measurements (*.xlsx)…", XLS], "-", ["GRTrace", "Add GRTrace measurements", ".grtrace"],
    ["PressureTrace", "Import PressureTrace II readings", ".ptc"]];
  const kindsMenu = () => KINDS.map(k => k === "-" ? "-" : ({ label: k[1], run: () => k.length > 2 ? importFiles(k[0], k[2], k[3]) : tab("add", { kind: k[0] }) }));
  // GMP's "+" menu read as it opens like ResultsView.FillAddMenu (GET /api/s/{id}/addmenu = DocumentViewModel.AddMenuItems
  // in GMP's texts): kind = an empty tab, device = Browse… (the browser's picker with KINDS' accept list) or, with gallery,
  // that file of the load's Pictures/Files tabs (#220), items = a submenu (a device's Browse… / Open a file from the gallery ▸)
  const addMenuItems = list => list.map(m => m == null ? "-" : ({
    label: m.label, enabled: () => m.enabled,
    sub: m.items ? () => addMenuItems(m.items) : undefined,
    run: () => {
      if (m.kind) return tab("add", { kind: m.kind }, guessAdd(m.kind, m.label));
      if (!m.device) return;
      if (m.gallery != null) return sendImport(m.device, [], null, null, null, [m.gallery, m.label]);
      const k = KINDS.find(x => x[0] === m.device) || [];
      importFiles(m.device, k[2] || "", k[3]);
    },
  }));
  async function addMenu(s, x, y) {
    let items;
    const done = GMP.wait();
    try { items = addMenuItems(await call("GET", `api/s/${s.id}/addmenu`)); } catch { items = kindsMenu(); } finally { done(); }
    popup(x, y, items);
  }

  // The device items: the browser's file (or folder) picker in place of GMP's dialog, then one upload. GMP's questions
  // after the pick (ProChrono's units, a Garmin file labelled FPS) come back with a token for the files; the page asks
  // with GMP's texts and posts the answer. The new tab, undo step and problem message are GMP's (state notices).
  // into = a Measurement tab's id: its row menu's Import ▸ (GMP 0.1.349, #221) adds below its charges instead of a new tab
  function importFiles(device, accept, folder, into) {
    const inp = el("input", { type: "file", accept, multiple: !folder, hidden: true, "data-import": device });
    if (folder) inp.webkitdirectory = true;
    inp.onchange = () => {
      let files = [...inp.files]; inp.remove();
      if (!files.length) return;
      if (!folder) return sendImport(device, files, null, null, null, null, into);
      // the picked folder's name = the first segment of the relative paths (the browser gives every file one)
      const name = (files[0].webkitRelativePath || "").split("/").filter(Boolean)[0] || "";
      const keep = new Set(labradarPick(files.map(f => f.webkitRelativePath || f.name)));
      files = files.filter(f => keep.has(f.webkitRelativePath || f.name));
      sendImport(device, files, null, null, name, null, into);
    };
    document.body.append(inp);
    inp.click();
  }
  // GMP reads only the LabRadar reports and their tracks from a picked folder (LabradarImport.FindReports = the *.csv
  // files of the folder and its direct subfolders whose base name's second space-separated word is "Report", or since
  // GMP 1.1.57 a Labradar LX series file "Series9.csv"; MeasurementImport.TrackTexts = the report's folder's TRK/*.csv,
  // or for an LX series file in a folder without TRK the Shot<n>.csv beside it); a folder pick uploads those files and
  // leaves the rest (the .lbr, pictures, other folders) at home. Pure over the relative paths, so the check can call it.
  function labradarPick(paths) {
    const split = paths.map(p => p.split("/").filter(Boolean));
    const top = split.every(s => s.length > 1) ? 1 : 0;
    const csv = s => /\.csv$/i.test(s[s.length - 1] || "");
    const base = s => s[s.length - 1].replace(/\.[^.]*$/, "");
    const lx = s => csv(s) && /^series ?\d+$/i.test(base(s));
    const isReport = s => csv(s) && s.length - top >= 1 && s.length - top <= 2 && (/^report$/i.test(base(s).split(" ")[1] || "") || lx(s));
    const dir = s => s.slice(0, -1).join("/");
    const reports = split.filter(isReport);
    const dirs = new Set(reports.map(dir));
    const withTrk = new Set(split.filter(s => s.length >= 2 && /^trk$/i.test(s[s.length - 2])).map(s => s.slice(0, -2).join("/")));
    const lxDirs = new Set(reports.filter(lx).map(dir).filter(d => !withTrk.has(d)));
    const isTrack = s => csv(s) && s.length >= 2 && /^trk$/i.test(s[s.length - 2]) && dirs.has(s.slice(0, -2).join("/"));
    const isShot = s => csv(s) && /^shot ?\d+$/i.test(base(s)) && lxDirs.has(dir(s));
    return paths.filter((p, i) => isReport(split[i]) || isTrack(split[i]) || isShot(split[i]));
  }
  GMP.importFilter = labradarPick;
  // gallery = [index, name]: a file of the load's gallery (GMP's Open a file from the gallery ▸, #220) instead of an upload
  async function sendImport(device, files, token, answer, folder, gallery, into) {
    const s = GMP.state();
    if (!s) return;
    const fd = new FormData();
    fd.append("device", device);
    if (into != null) fd.append("tab", String(into));
    if (token) { fd.append("token", token); if (answer) fd.append(answer[0], answer[1]); }
    else if (gallery) { fd.append("gallery", String(gallery[0])); fd.append("name", gallery[1]); }
    else { for (const f of files) fd.append("files", f, f.webkitRelativePath || f.name); if (folder != null) fd.append("folder", folder); }
    let r;
    try { r = await call("POST", `api/s/${s.id}/import`, fd); } catch (e) { return GMP.failed(e); }
    if (!r.question) return GMP.show(r);
    const pick = await GMP.ask(r.title, r.text, r.options);
    if (pick == null) { const c = new FormData(); c.append("device", device); c.append("token", r.token); c.append("cancel", "1");
      try { GMP.show(await call("POST", `api/s/${s.id}/import`, c)); } catch (e) { GMP.failed(e); } return; }
    // Metric / Imperial = GMP's true / false; Garmin: "Speeds are m/s" = true, "as the file says" = false
    await sendImport(device, [], r.token, [r.question, pick === 0 ? "1" : "0"], null, null, into);
  }
  // GMP's tab icons (Themes/Icons.axaml), 24-unit paths
  const ICONS = {
    note: "M5,3 H19 V21 H5 Z M8,7 H16 V8.5 H8 Z M8,11 H16 V12.5 H8 Z M8,15 H13 V16.5 H8 Z",
    measurement: "M3,3 H4.5 V19.5 H21 V21 H3 Z M6,16 L10,10 L13,13 L19,5 L20.2,5.9 L13.2,15.2 L10.2,12.2 L7.2,16.8 Z",
    gallery: "M3,5 H21 V19 H3 Z M4.5,6.5 V15 L9,10.5 L13,14.5 L15.5,12 L19.5,16 V6.5 Z M16,8 A1.5,1.5 0 1 1 16,11 A1.5,1.5 0 1 1 16,8 Z",
    shotgroup: "M12,2 A10,10 0 1 1 12,22 A10,10 0 1 1 12,2 Z M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4 Z M12,8 A4,4 0 1 1 12,16 A4,4 0 1 1 12,8 Z",
    placeholder: "M6,2 H14 L20,8 V22 H6 Z M14,3.5 V8 H18.5 Z",
  };
  const icon = kind => sv("svg", { viewBox: "0 0 24 24", class: "ticon", "aria-hidden": "true" }, sv("path", { d: ICONS[kind] || ICONS.placeholder, "fill-rule": "evenodd" }));
  // actions that leave the results as they are: no dimmed "working" look while they are out
  const QUIET = new Set(["select", "move", "add", "close", "title", "report", "note", "toggle", "showshots", "showsummary", "content", "toggleall", "collapseall", "expandall", "chartmode", "chartfocus", "sgview"]);
  const tab = (action, body, predict) => change("tab", { action, ...body }, { recalc: !QUIET.has(action), predict });

  // The strip's guesses (GMP.change's predict), drawn at once and over each render until the answer is shown: they change
  // the drawn strip only, the server's answer then draws it as GMP has it.
  const tabEl = id => id == null ? app.querySelector('.atab[data-key="appendix-results"]') : id === "guess" ? app.querySelector(".atab.guess")
    : app.querySelector(`.atab[data-id="${id}"]`);
  // the results' parts (not the strip) dimmed as a page being left
  const leaving = on => { for (const k of results.children) if (!k.classList.contains("appendix")) k.classList.toggle("leaving", on); };
  // the tab picked: its strip line, Results shown at once (its results are the load's), another tab's page dimmed until it comes
  const guessPick = id => {
    const on = tabEl(id);
    if (!on) return;
    for (const a of app.querySelectorAll('.atablist [role="tab"]')) { a.classList.toggle("on", a === on); a.setAttribute("aria-selected", String(a === on)); }
    const page = app.querySelector(".tabpage");
    if (id == null) { page?.remove(); results.classList.remove("tab-open"); leaving(false); }
    else if (page?.dataset.tab !== String(id)) page ? page.classList.add("leaving") : leaving(true);
  };
  // GMP after a close (SyncTabs): the selection stays on its tab, or goes to the tab before the closed one (Results first)
  const guessClose = id => {
    const gone = tabEl(id);
    if (!gone) return;
    if (gone.classList.contains("on")) {
      const before = gone.previousElementSibling;
      app.querySelector(".tabpage")?.remove();
      gone.remove();
      guessPick(before?.dataset.id ?? null);
    } else gone.remove();
  };
  // a new tab goes last and is selected: a stand-in with its icon and the menu's label until the answer draws it
  const guessAdd = (kind, label) => () => {
    const list = app.querySelector(".atablist");
    if (!list || list.querySelector(".atab.guess")) return;
    list.append(el("div", { class: "atab guess", role: "tab", "aria-selected": "true" }, icon(ADDED[kind] || kind), el("span", { class: "t" }, label)));
    guessPick("guess");
  };
  const ADDED = { report: "note", pictures: "gallery" };
  // a dragged tab takes the dropped-on tab's place and is selected (GMP's press picked it)
  const guessMove = (id, to) => () => {
    const m = tabEl(id), k = tabEl(to);
    if (!m || !k || m === k) return;
    const kids = [...m.parentElement.children];
    if (kids.indexOf(m) < kids.indexOf(k)) k.after(m); else k.before(m);
    guessPick(id);
  };
  // GMP's "Close Tab?" (DocumentViewModel.CloseTab → PromptWindow.Confirm with Tab_Close*): Yes closes, Back / ✕ / Escape keep the tab
  const closeTab = async t => {
    const q = GMP.info().tabClose || { title: "Close Tab?", question: 'Do you really want to close the tab "{0}"?', yes: "Yes", back: "Back" };
    if (await GMP.ask(q.title, q.question.replace("{0}", t.title), [q.yes, q.back]) === 0) tab("close", { tab: t.id }, () => guessClose(t.id));
  };

  function appendix(s) {
    const t = s.tabs;
    const open = t.selected > 0 ? t.list[t.selected - 1] : null;
    results.classList.toggle("tab-open", !!open);
    leaving(false);   // a picked tab's guess (guessPick): drawn again over this render while still out
    // GMP's strip: Results, one tab per appendix entry (icon, shortened title, ✕), the green "+"; the selected tab
    // has the accent line under it
    // G-25: the WAI-ARIA tabs pattern: one tab stop (the selected tab), Left / Right / Home / End move along the strip, Enter /
    // Space pick, Delete closes an appendix tab; the ✕ stays a pointer target outside the tab order (no control inside a tab,
    // 01 W-2: a plain span, not a button); the tab list holds the tabs only, the green "+" is its neighbour in the strip
    const list = el("div", { class: "atablist", role: "tablist", onkeydown: e => {
      const items = [...list.querySelectorAll('[role="tab"]')], at = e.target.closest('[role="tab"]');
      if (!at || e.ctrlKey || e.metaKey || e.altKey) return;
      const i = items.indexOf(at), move = n => { for (const x of items) x.tabIndex = x === n ? 0 : -1; n.focus(); };
      if (e.key === "ArrowRight" || e.key === "ArrowLeft") move(items[(i + (e.key === "ArrowRight" ? 1 : -1) + items.length) % items.length]);
      else if (e.key === "Home" || e.key === "End") move(items[e.key === "Home" ? 0 : items.length - 1]);
      else if (e.key === "Enter" || e.key === " ") at.click();
      else if (e.key === "Delete" && at.dataset.id && !t.locked) closeTab(t.list.find(x => String(x.id) === at.dataset.id));
      else return;
      e.preventDefault(); e.stopPropagation();
    } },
      el("button", { class: "atab" + (open ? "" : " on"), role: "tab", "aria-selected": String(!open), tabindex: open ? "-1" : "0", "data-key": "appendix-results",
        onclick: () => tab("select", { tab: null }, () => guessPick(null)) }, GMP.T("Tab_Results", "Results")),   // GMP's Tab_Results (01 W-4)
      t.list.map(x => el("div", { class: "atab" + (open?.id === x.id ? " on" : ""), title: x.title, role: "tab", "aria-selected": String(open?.id === x.id),
          tabindex: open?.id === x.id ? "0" : "-1", "data-id": String(x.id), "data-key": "appendix-" + x.id,
          onclick: () => tab("select", { tab: x.id }, () => guessPick(x.id)) },
        icon(x.kind), el("span", { class: "t" }, x.shortTitle || x.title),
        !t.locked && el("span", { class: "x", "aria-hidden": "true", onclick: e => { e.stopPropagation(); closeTab(x); } }, "✕"))));
    const strip = el("div", { class: "tabstrip" }, list,
      el("button", { class: "atab add", title: GMP.T("Web_AddTab", "Add a tab"), "aria-label": GMP.T("Web_AddTab", "Add a tab"), "aria-haspopup": "menu", disabled: !!t.locked, onclick: e => {
        e.stopPropagation();
        const r = e.currentTarget.getBoundingClientRect();
        addMenu(s, r.left, r.bottom + 2);
      } }, "+"));
    // GMP's TabSlideDrag on the strip (ResultsView): an appendix tab dragged along it takes the dropped-on tab's place as one undo
    // step; Results and "+" stay put, a locked load drags nothing
    GMP.tabDrag(list, { item: ".atab[data-id]", canDrag: () => !t.locked, move: (m, k) => tab("move", { tab: +m.dataset.id, to: +k.dataset.id }, guessMove(m.dataset.id, k.dataset.id)) });
    app.replaceChildren(strip, open ? page(s, open, t.tab) : "");
  }

  // GMP's tab header band: the bold title box, the gallery's item count, "Show in report"
  // The title box is GMP's AppendixTitleBox (every appendix tab, the Shot group tab's too since GMP 1.1.28): Enter or
  // leaving the box writes the title (change), Esc puts the stored one back
  function page(s, t, d) {
    const bar = el("div", { class: "tabbar" },
      el("input", { type: "text", value: t.title, class: "title", "aria-label": GMP.T("Web_TabTitle", "Tab title"), disabled: !!s.tabs.locked,
        onchange: e => tab("title", { tab: t.id, text: e.target.value }),
        onkeydown: e => { if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); e.target.value = t.title; e.target.blur(); } } }),
      d?.kind === "gallery" ? el("span", { class: "count", title: GMP.T("Web_TabItems", "Items in this tab") }, String(d.cards.length)) : null,
      el("label", {}, el("input", { type: "checkbox", checked: t.showInReport, onchange: e => tab("report", { tab: t.id, on: e.target.checked }) }), " Show in report"),
      // GMP 1.1.37's MeasurementTabView ToggleAllButton: every charge collapsed to its name line while any is open, else all
      // expanded, one undo step; the arrow points the way the lines will go (▾ expand, ▴ collapse), its tip is GMP's ToggleAllTip
      d?.kind === "measurement" ? el("span", { class: "folds" },
        el("button", { class: "flat fold", title: d.toggleAllTip, "aria-label": d.toggleAllTip, onclick: () => tab("toggleall", { tab: t.id }) },
          el("span", { "aria-hidden": "true" }, d.allCollapsed ? "▾" : "▴"))) : null,
      // GMP's NoteTabView button (Appendix_ShowAsDoku): the note as a doku page in the preview window (js/dokuwin.js)
      d?.kind === "note" ? el("button", { class: "doku", onclick: e => GMP.notePreview?.open(t.id, t.title, e.target.closest(".tabpage").querySelector("textarea.note")?.value ?? d.text ?? "") }, "Open as a help page") : null);
    if (d?.kind === "note") GMP.notePreview?.follow(t.id, t.title, d.text ?? "", true);   // the saved text (an undo, another browser) into the open preview
    const body = !d ? "" : d.kind === "note" ? note(t, d) : d.kind === "measurement" ? measurement(t, d, s)
      : d.kind === "gallery" ? gallery(s, t, d) : d.kind === "shotgroup" ? shotGroup(s, t, d) : el("p", { class: "dim" }, d.message || "");
    return el("div", { class: "tabpage k-" + (d?.kind || ""), "data-tab": String(t.id) }, bar, body);
  }

  // GMP's NoteNumberColorizer: every number of the note (NoteNumbers.Find = [0-9]+(\.[0-9]+)?) in the number colour, one with a
  // decimal part in the decimal colour. The box's own text is transparent over a mirror layer that carries the colours.
  // A web link or mail address (AvaloniaEdit's LinkElementGenerator / MailLinkElementGenerator) shows in GMP's GrtLink colour,
  // underlined, and its digits keep that colour (GMP 0.1.304, #202).
  const NUMBERS = /[0-9]+(\.[0-9]+)?/g;
  const LINKS = /\b(?:https?:\/\/|ftp:\/\/|www\.)[\p{L}\p{N}_.\/\-~%@()+:?&=#!]*[\p{L}\p{N}_\/]|\b[\p{L}\p{N}_.\-]+@[\p{L}\p{N}_.\-]+\.[a-z]{2,6}\b/gu;
  const colourNumbers = (layer, text) => {
    const parts = [];
    const numbers = (from, to) => {
      const s = text.slice(from, to);
      let last = 0;
      for (const m of s.matchAll(NUMBERS)) {
        if (m.index > last) parts.push(s.slice(last, m.index));
        parts.push(el("span", { class: m[1] ? "dec" : "num" }, m[0]));
        last = m.index + m[0].length;
      }
      if (last < s.length) parts.push(s.slice(last));
    };
    let last = 0;
    for (const m of text.matchAll(LINKS)) {
      numbers(last, m.index);
      parts.push(el("span", { class: "link" }, m[0]));
      last = m.index + m[0].length;
    }
    numbers(last, text.length);
    parts.push("\n");   // the extra line keeps a trailing newline's height like the box
    layer.replaceChildren(...parts);
  };
  // GMP 0.1.308 (#204): a plain left click on a link opens it in the browser (a drag or Shift-click that selects doesn't), and a
  // right-click on one offers Open link. The link under the pointer is the mirror layer's link span whose line boxes hold the point.
  // The address is AvaloniaEdit's NavigateUri: "www." gets http://, a mail address mailto:.
  const linkAt = (layer, x, y) => {
    for (const s of layer.querySelectorAll(".link"))
      for (const r of s.getClientRects()) if (x >= r.left && x < r.right && y >= r.top && y < r.bottom) return s.textContent;
    return null;
  };
  const linkUri = text => /^(?:https?|ftp):\/\//i.test(text) ? text : /^www\./i.test(text) ? "http://" + text : "mailto:" + text;
  const openLink = text => {
    const url = linkUri(text);
    if (!window.open(url, "_blank", "noopener"))
      notice((GMP.info()?.popupBlocked || "The browser blocked opening {0}. Allow pop-ups for this page.").replace("{0}", url), "error");   // GMP's Web_PopupBlocked
  };
  const note = (t, d) => {
    const layer = el("pre", { class: "note-hl", "aria-hidden": "true" });
    const box = el("textarea", { class: "note", "data-key": "note:" + t.id, readOnly: !d.canEdit, spellcheck: "false", placeholder: "Notes about this load…",
      onmouseup: e => {
        if (e.button !== 0 || e.shiftKey || e.ctrlKey || e.metaKey || e.altKey || e.target.selectionStart !== e.target.selectionEnd) return;
        const link = linkAt(layer, e.clientX, e.clientY);
        if (link) openLink(link);
      },
      // GMP's menu item; with a selection, or off a link, the browser's own menu stays (it has Cut / Copy / Paste)
      oncontextmenu: e => {
        if (e.target.selectionStart !== e.target.selectionEnd) return;
        const link = linkAt(layer, e.clientX, e.clientY);
        if (!link) return;
        e.preventDefault(); e.stopPropagation();
        popup(e.clientX, e.clientY, [{ label: GMP.info()?.noteOpenLink || "Open link", run: () => openLink(link) }]);
      },
      oninput: e => { colourNumbers(layer, e.target.value); GMP.notePreview?.follow(t.id, t.title, e.target.value); },   // the open preview follows the typing
      onscroll: e => { layer.scrollTop = e.target.scrollTop; layer.scrollLeft = e.target.scrollLeft; },
      onchange: e => { colourNumbers(layer, e.target.value); tab("note", { tab: t.id, text: e.target.value }); } }, d.text ?? "");   // the text as content: a textarea ignores a value attribute
    colourNumbers(layer, d.text ?? "");
    return el("div", { class: "notebox" }, layer, box);
  };

  // GMP's measurement table: charges with their shots, statistics, tracks; edits go through the same checks.
  // The Chart sub-tab is GMP's MeasurementChart (js/measurement-chart.js).
  let subTab = "table";
  let rangeFrom = null;   // { tab, row }: the line a plain click opened without telling the server (Shift+click's start)
  // a right-click on a measurement text box that isn't being edited opens GMP's menu, as GMP's cells do (Charlie,
  // 2026-12-28: Chrome showed its own menu and saved passwords on a charge name); the box keeps the browser's menu
  // (copy, paste) only while it is being edited. Read before the press moves the focus; the press doesn't focus the box.
  let focusedAtPress = null;
  document.addEventListener("mousedown", e => {
    if (e.button !== 2) return;
    focusedAtPress = document.activeElement;
    const box = e.target.closest?.(".measure input[type=text]");
    if (box && box !== focusedAtPress) e.preventDefault();
  }, true);
  const guessCell = (id, row, field, v) => {
    const inp = app.querySelector(`.tabpage[data-tab="${id}"] input[data-cell="${row}:${field}"]`);
    if (!inp) return;
    inp.dataset.sent = v;
    if (document.activeElement !== inp) inp.value = v;
    inp.closest("td")?.classList.add("sent");
    inp.closest("td")?.classList.remove("awaiting");
  };
  function measurement(t, d, s) {
    const sub = el("div", { class: "subtabs" },
      [["table", "Table"], ["chart", "Chart"]].map(([k, label]) => el("button", { class: "stab" + (subTab === k ? " on" : ""), onclick: () => { subTab = k; GMP.refresh(); } }, label)),
      el("button", { class: "flat menu", title: "GMP's right-click menu of this table", onclick: e => { e.stopPropagation(); const r = e.currentTarget.getBoundingClientRect(); rowMenu(s, t, r.left, r.bottom + 2, null, d.menu); } }, "Menu ▾"));
    if (subTab === "chart") return el("div", { class: "measure" }, sub, GMP.measurementChart(t, d, s));
    // GMP's ContextMenu on the table's scroller: a right-click on a row opens that row's menu, on empty space the table's
    // (MenuFor(null)); a text box keeps the browser's own menu
    const context = row => e => {
      if (e.ctrlKey && e.button === 0) { e.preventDefault(); return; }   // a Mac's Ctrl+click: the selection's (pick), not the menu
      const box = e.target.closest("input, select, textarea");
      if (box && (box.tagName !== "INPUT" || box === focusedAtPress)) return;   // being edited: the browser's menu
      e.preventDefault(); e.stopPropagation();
      rowMenu(s, t, e.clientX, e.clientY, row, row == null ? d.menu : d.rows[row]?.menu);
    };
    const pen = () => el("span", { class: "pen", "aria-hidden": "true" }, "✎");
    const cell = (r, field, text, cls, ...before) => {
      const editable = r.editable.includes(field);
      const kids = [...before];
      // shown with its unit as GMP's cell; the bare edit text appears while the cell is being edited
      // a sent edit (data-sent) keeps the typed text shown, not the old cell text, until the answer draws the table again
      if (editable) kids.push(pen(), el("input", { type: "text", value: text ?? "", "data-orig": r.editText[field] ?? "", "data-cell": `${r.i}:${field}`, spellcheck: "false", autocomplete: "off", title: text || null,
        onfocus: e => { e.target.value = e.target.dataset.orig; e.target.select(); },
        onblur: e => { if (e.target.dataset.sent == null) e.target.value = text ?? ""; },
        onchange: e => { const v = e.target.value; tab("cell", { tab: t.id, row: r.i, field, text: v }, () => guessCell(t.id, r.i, field, v)); },
        onkeydown: e => { if (e.key === "Escape") { e.target.value = e.target.dataset.orig; e.target.blur(); } } }));
      else kids.push(el("span", { class: "txt", title: text || null }, text ?? ""));
      if (r.rulers.includes(field)) kids.push(el("button", { class: "flat ruler", title: "Change the unit", onclick: () => tab("ruler", { tab: t.id, row: r.i, field }) }, "⇄"));
      // GMP's "…" at the end of a charge's and a shot's note (HasNoteButton → EditNote): the editor window titled "Edit value: <row>"
      if (field === "Note" && r.noteButton) kids.push(el("button", { class: "flat dots", title: GMP.info().editValue || "Edit Value", onclick: async e => {
        e.stopPropagation();
        const title = (GMP.info().editValueTitle || "Edit value: {0}").replace("{0}", r.property);
        const v = await GMP.editText(title, r.editText[field] ?? "", true);
        if (v != null && v !== (r.editText[field] ?? "")) tab("cell", { tab: t.id, row: r.i, field, text: v });
      } }, "…"));
      return el("td", { class: cls || null }, el("div", { class: "cell" }, kids));
    };
    // GMP 0.1.310 (#205, CellEditor.OnPointerPressed): Ctrl/Cmd+click puts a charge or a shot into the selection or takes it
    // out (one kind; nothing opens); the right-click menu's Cut / Copy / Paste / Delete / Leave out of the summary then act on
    // all of them. A plain click while lines are selected selects that line alone, as GMP's first click does (no cell opens).
    // GMP 1.1.30: Shift+click selects every charge, or every shot, from the line last clicked to this one (SelectRange); the
    // line a plain click opened unsent (nothing was selected) goes along as the range's start (to), the server knows the others
    const picked = d.rows.filter(r => r.selected);
    const press = r => e => {
      if (e.button !== 0 || e.target.closest("button, select")) return;
      if (e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey) {
        if (!r.selectable) return;
        e.preventDefault(); document.activeElement?.blur?.();
        const from = rangeFrom?.tab === t.id ? rangeFrom.row : null;
        rangeFrom = null;
        tab("pick", { tab: t.id, row: r.i, kind: "range", to: from });
      } else if (e.ctrlKey || e.metaKey) {
        if (!r.selectable) return;
        e.preventDefault(); document.activeElement?.blur?.();
        rangeFrom = null;
        tab("pick", { tab: t.id, row: r.i, on: true });
      } else if (picked.length > 1 || (picked.length === 1 && !r.selected)) {
        e.preventDefault(); document.activeElement?.blur?.();
        rangeFrom = null;
        tab("pick", { tab: t.id, row: r.i });
      } else if (r.selectable && !picked.length) rangeFrom = { tab: t.id, row: r.i };
    };
    const add = (label, title, onclick, enabled) => el("button", { class: "add", title, disabled: !enabled, onclick }, "+ " + label);
    const rows = d.rows.map(r => {
      const kind = r.kind.toLowerCase();
      const cls = ["m-" + kind, (kind === "shot" || kind === "track") && "m-part", r.indented && "indent", r.odd && "odd", r.excluded && "excluded", r.massMissing && "missing", r.selected && "msel"].filter(Boolean).join(" ");
      const menuBtn = el("td", { class: "menu" }, r.menu && el("button", { class: "flat", title: "Row menu", onclick: e => {
        e.stopPropagation(); const b = e.currentTarget.getBoundingClientRect(); rowMenu(s, t, b.left, b.bottom + 2, r.i, r.menu); } }, "⋯"));
      const tr = (...kids) => el("tr", { class: cls, oncontextmenu: context(r.i), onmousedown: press(r) }, ...kids);
      if (r.kind === "Header")   // GMP's title row: the name, then "+ Charge" in the value column
        return tr(el("td", { class: "prop" }, el("div", { class: "cell" }, el("span", { class: "txt" }, r.property))),
          el("td", {}, el("div", { class: "cell" }, add("Charge", "Add a charge", () => tab("addcharge", { tab: t.id }), d.canEdit))), el("td"), el("td"), menuBtn);
      if (r.kind === "Diagram")   // GMP's tracking diagram across the table, 300 px tall (js/track-diagram.js)
        return tr(el("td", { colspan: 4, class: "diag" }, GMP.trackRow(s, t, r)), menuBtn);
      // the row menu's "Show shots" and "Show summary" as two chips under the charge's name (the menu alone is easily missed)
      const chip = (what, on, label, tip) => el("button", { class: "chip", "data-key": `chip:${t.id}:${r.i}:${what}`, "data-chip": what, "aria-pressed": String(on), title: tip,
        onclick: () => tab(what, { tab: t.id, row: r.i }) }, label);
      const c = r.chips;
      const chips = c && el("div", { class: "chips" }, chip("showshots", c.shots, GMP.T("Sg_Shots", "Shots"), c.shotsTip), chip("showsummary", c.summary, GMP.T("Web_Summary", "Summary"), c.summaryTip));
      const name = el("td", { class: "prop" }, el("div", { class: "cell" },
        r.toggle ? el("button", { class: "flat tog", title: r.toggleTip || null, "aria-label": r.toggleTip || null, onclick: () => tab("toggle", { tab: t.id, row: r.i }) }, r.expanded ? "▴" : "▾")   /* GMP 1.1.37: the way the lines will go */ : el("span", { class: "tog" }),
        // GMP 1.1.62: the charge's content button (the desktop's table icon made a button): a table = shots and summary,
        // a shot mark = shots only, Σ = summary only, a faint table = neither (a file saved so); a click shows the next
        r.content && el("button", { class: "flat content " + r.content.toLowerCase(), title: r.contentTip, "aria-label": r.contentTip,
          onclick: () => tab("content", { tab: t.id, row: r.i }) }, el("span", { "aria-hidden": "true" },
          r.content === "ShotsOnly" ? el("i", { class: "shotmark" }) : r.content === "SummaryOnly" ? "Σ" : "▦")),
        kind === "shot" && el("i", { class: "shotmark", title: r.excluded ? "Excluded shot" : "Shot" }),
        r.menuItems ? el("select", { onchange: e => tab("column", { tab: t.id, row: r.i, column: e.target.value }) },
            r.menuItems.map(m => el("option", { value: m, selected: m === r.menuValue }, m)))
          : r.editable.includes("Name") ? [pen(), el("input", { type: "text", value: r.editText.Name ?? r.property, spellcheck: "false", autocomplete: "off", title: r.property || null,
              onchange: e => tab("cell", { tab: t.id, row: r.i, field: "Name", text: e.target.value }) })]
          : el("span", { class: "txt", title: r.property || null }, r.property)), chips);
      // GMP: "+ Shot" sits at the left of the charge row's pressure column
      const shot = r.canAddShot ? add("Shot", "Add a shot", () => tab("addshot", { tab: t.id, row: r.i }), d.canEdit) : null;
      return tr(name, cell(r, "Value", r.value, "num"), cell(r, "Pressure", r.pressure, "num", shot), cell(r, "Note", r.note, "note"), menuBtn);
    });
    return el("div", { class: "measure", oncontextmenu: context(null) }, sub,
      el("table", {}, el("colgroup", {}, ["prop", "val", "press", "note", "menu"].map(c => el("col", { class: "c-" + c }))),
        el("thead", {}, el("tr", {}, ["Property", "Value", "Pressure", "Note", ""].map(h => el("th", {}, h)))), el("tbody", {}, rows)));
  }

  // GMP builds the menu as it opens (OnMenuOpening): the server's current items, the state's table menu as the fallback when
  // the read fails
  const rowMenu = async (s, t, x, y, row, fallback) => {
    let items = Array.isArray(fallback) ? fallback : null;   // a row's state has no items (menu: true), the table's has
    const done = GMP.wait();
    try { items = await call("GET", `api/s/${s.id}/tabs/${t.id}/menu` + (row == null ? "" : `?row=${row}`)); } catch { /* the fallback */ } finally { done(); }
    if (items) popup(x, y, menuItems(t, items, row));
  };
  // the server's flat list (depth per item) as GMP's nested MenuItems: an item's deeper followers are its submenu
  const nest = (items, depth, at) => {
    const out = [];
    while (at.i < items.length && (items[at.i].depth || 0) >= depth) {
      const m = items[at.i++];
      const kids = at.i < items.length && (items[at.i].depth || 0) > depth ? nest(items, depth + 1, at) : null;
      out.push([m, kids]);
    }
    return out;
  };
  const menuItems = (t, items, row) => menuTree(t, nest(items, 0, { i: 0 }), row);
  // the row goes with the item: GMP's MenuFor(row) items carry the row as their command parameter
  const menuTree = (t, tree, row) => tree.map(([m, kids]) => m.label === "-" ? "-" : ({
    label: m.label, enabled: () => m.enabled,
    check: m.isChecked == null ? null : () => m.isChecked,
    sub: m.sub ? () => menuTree(t, kids || [], row) : undefined,
    run: async () => {
      if (m.tool) return GMP.tool.open(m.tool, { tab: t.id, theme: GMP.theme(), text: GMP.sizes().dia });   // GMP's window as a web dialog
      // Import ▸ (GMP 0.1.349, #221): Browse… = the browser's picker, a gallery file by its index; both add into this tab
      if (m.device) {
        if (m.gallery != null) return sendImport(m.device, [], null, null, null, [m.gallery, m.label], t.id);
        const k = KINDS.find(x => x[0] === m.device) || [];
        return importFiles(m.device, k[2] || "", k[3], t.id);
      }
      // GMP's ConfirmAsync before a charge is deleted ("Delete {0} and its {1} shots?" / Delete): the server hands the question
      // back as a 409 with its yes word, the page asks it like GMP's PromptWindow and runs the item again with the answer
      const body = { tab: t.id, item: m.item, row };
      try { await change("tab", { action: "menu", ...body }, { ask: true }); }
      catch (e) {
        const p = GMP.info().prompt || {};
        if (await GMP.ask(p.title || "GRTMultiPlatform", e.message, [e.data?.yes || "Yes", GMP.info().cancel || "Cancel"]) === 0) tab("menu", { ...body, on: true });
      }
    },
  }));

  // GMP's gallery (GalleryTabView): one card per row, as wide as the pane, the header above the picture (a file shows
  // its extension). A click selects a card, Ctrl/Cmd-click adds or takes it out, a double-click shows it, a right-click
  // or the Menu button opens GMP's menu for the clicked card. Files dropped or pasted on the gallery are uploaded and
  // added as GMP adds a drop (pictures as pictures, the rest as files); Add.. picks any files through the browser
  // and GMP adds them the same way (GMP 0.1.382, #246).
  const GALLERY_EMPTY = 'Add files & images by drag & drop, from the clipboard or in the context menu by right clicking -> "Add".';
  const SHOW_BLOCKED = name => `"${name}" is not a picture or document, so it is not opened from the gallery (it could be a program). Use Save as.. to look at it.`;
  function gallery(s, t, d) {
    // the picture's stamp (v) in its URL: a delete, paste or rotate gives a card another picture, so another URL
    const url = c => `api/s/${s.id}/gallery/${t.id}/${c.index}${c.v ? "?v=" + c.v : ""}`;
    const g = (action, body) => tab(action, { tab: t.id, ...body });
    const fresh = () => { const nd = GMP.state()?.tabs?.tab; return nd?.kind === "gallery" ? nd : null; };
    const single = nd => { const sel = nd.cards.filter(c => c.selected); return sel.length === 1 ? sel[0] : null; };

    const upload = (files, dropped) => {
      if (!d.canEdit || !files?.length) return;
      const fd = new FormData();
      for (const f of files) {
        // a picture pasted from the clipboard has no name of its own: GMP's "noname"
        const name = dropped && /^image\.\w+$/i.test(f.name) ? "noname" + f.name.slice(5) : f.name;
        fd.append("files", f, name);
      }
      fd.append("dropped", dropped ? "1" : "0");
      return call("POST", `api/s/${s.id}/gallery/${t.id}/add`, fd).then(GMP.show).catch(GMP.failed);
    };
    const pick = () => {   // GMP's "Add files.." dialog opens on All files (GMP 0.1.382, #246): no accept list
      const input = el("input", { type: "file", multiple: true, hidden: true,
        "data-gallery": t.id, onchange: e => { upload(e.target.files, false); input.remove(); } });
      document.body.append(input);
      input.click();
    };
    const showItem = c => {
      if (!c) return;
      if (!c.canShow) return notice(SHOW_BLOCKED(c.name), true);
      window.open(url(c) + (c.v ? "&" : "?") + "show=1", "_blank");
    };
    const download = () => { const a = el("a", { href: `api/s/${s.id}/gallery/${t.id}/saveas`, download: "" }); document.body.append(a); a.click(); a.remove(); };
    const run = async (key, nd) => {
      switch (key) {
        case "show": return showItem(single(nd));
        case "add": return pick();
        case "saveas": return download();
        case "rename": {
          const c = single(nd);
          if (!c) return;
          const name = await askText("Change Name/Description…", c.name);
          if (name == null || name.trim() === "" || name === c.name) return;
          return g("gmenu", { field: "rename", text: name });
        }
        default: return g("gmenu", { field: key });
      }
    };
    // GMP's menu for the selection as it is after the right-click's own selection
    const menuAt = async (x, y, card) => {
      if (card && !card.selected) await g("gclick", { row: card.index, on: false });
      const nd = fresh();
      if (!nd) return;
      popup(x, y, nd.menu.map(m => m == null ? "-" : ({ label: m.label, enabled: () => m.enabled, run: () => run(m.key, nd) })));
    };

    const cards = d.cards.map(c => el("figure", { class: c.selected ? "on" : "", "data-index": c.index, tabindex: "-1",
        onclick: e => { e.preventDefault(); g("gclick", { row: c.index, on: e.ctrlKey || e.metaKey }); },
        ondblclick: e => { e.preventDefault(); showItem(c); },
        oncontextmenu: e => { e.preventDefault(); e.stopPropagation(); menuAt(e.clientX, e.clientY, c); } },
      el("figcaption", {}, c.header),
      c.picture ? el("img", { src: url(c), alt: c.name, loading: "lazy", draggable: "false" })
        : el("div", { class: "file" }, icon("placeholder"), el("span", {}, c.ext || c.name))));

    const bar = el("div", { class: "subtabs gbar" },
      el("button", { class: "flat menu", title: "GMP's right-click menu of this tab", onclick: e => { e.stopPropagation(); const r = e.currentTarget.getBoundingClientRect(); menuAt(r.left, r.bottom + 2, null); } }, "Menu ▾"));

    const box = el("div", { class: "gallery", tabindex: "0", "aria-label": "Pictures and files",
      oncontextmenu: e => { e.preventDefault(); menuAt(e.clientX, e.clientY, null); },
      onkeydown: e => {
        if (/^(input|textarea|select)$/i.test(e.target.tagName)) return;
        const cmd = e.ctrlKey || e.metaKey, k = e.key.toLowerCase();
        const key = e.key === "Delete" || e.key === "Backspace" ? "delete" : cmd && k === "x" ? "cut" : cmd && k === "c" ? "copy" : cmd && k === "a" ? "selectall" : null;
        if (!key) return;   // Ctrl+V comes as the paste event below, with the clipboard's files
        e.preventDefault();
        const nd = fresh();
        const m = nd?.menu.find(m => m?.key === key);
        if (m?.enabled) run(key, nd);
      },
      onpaste: e => {
        const files = [...(e.clipboardData?.files || [])];
        e.preventDefault();
        if (files.length) upload(files, true);
        else if (fresh()?.menu.find(m => m?.key === "paste")?.enabled) g("gmenu", { field: "paste" });
      },
      ondragover: e => { if (d.canEdit && [...e.dataTransfer.types].includes("Files")) { e.preventDefault(); e.dataTransfer.dropEffect = "copy"; box.classList.add("drop"); } },
      ondragleave: e => { if (!box.contains(e.relatedTarget)) box.classList.remove("drop"); },
      ondrop: e => { e.preventDefault(); box.classList.remove("drop"); upload(e.dataTransfer.files, true); } },
      cards.length ? cards : el("p", { class: "dim hint" }, GALLERY_EMPTY));
    return el("div", { class: "gallerypane" }, bar, box);
  }

  // GMP's one-line text question (AskTextAsync): the name in a box, OK / Cancel; null when cancelled
  function askText(title, value) {
    return new Promise(resolve => {
      let answer = null;
      const input = el("input", { type: "text", value, "aria-label": title });
      const dlg = el("dialog", { class: "ask", onclose: () => { dlg.remove(); resolve(answer); } },
        el("header", {}, el("strong", {}, title), el("button", { class: "flat", type: "button", "aria-label": GMP.closeText(), onclick: () => dlg.close() }, "✕")),
        el("form", { method: "dialog", onsubmit: () => { answer = input.value; } }, input,
          el("div", { class: "buttons" }, el("button", { class: "primary" }, "OK"), el("button", { type: "button", onclick: () => dlg.close() }, "Cancel"))));
      document.body.append(dlg);
      dlg.showModal();
      input.select();
    });
  }

  // ---------- GMP's Shot group tab (ShotGroupTabView): the shot groups calculator inside the tab ----------
  // The panel and the target are the Calculate shot groups window's rows (GMP.tool.row + js/shotgroups.js), drawn
  // from the tab's own view model on the server; every edit is sent as a tab change and lands in the load as one
  // undo step. GMP's picture menu opens by right-click on the target or the Menu ▾ button; its Edit Note window is
  // a dialog over the page (d.note while it is open).
  const SG_ACCEPT = "image/png,image/jpeg,image/bmp,image/gif,image/webp,.png,.jpg,.jpeg,.jpe,.bmp,.gif,.webp";
  function shotGroup(s, t, d) {
    const sg = (action, body) => tab(action, { tab: t.id, ...body });
    const url = part => `api/s/${s.id}/shotgroup/${t.id}/${part}`;
    const fresh = () => { const nd = GMP.state()?.tabs?.tab; return nd?.kind === "shotgroup" ? nd : null; };
    const onSet = (key, input) => sg("sgset", { field: key, text: input.text, row: input.choice, on: input.checked });
    const upload = file => {
      if (!d.canEdit || !file) return;
      const fd = new FormData(); fd.append("file", file, file.name);
      return call("POST", url("openimage"), fd).then(GMP.show).catch(GMP.failed);
    };
    const pickImage = () => {   // GMP's Open image.. dialog
      const input = el("input", { type: "file", hidden: true, accept: SG_ACCEPT, "data-sgopen": t.id, onchange: e => { upload(e.target.files[0]); input.remove(); } });
      document.body.append(input); input.click();
    };
    // a file from the server, saved through the browser's download (an error answers as JSON: shown as a notice)
    const download = async (part, init) => {
      try {
        const r = await fetch(url(part), init);
        if (!r.ok) throw new Error((await r.json().catch(() => null))?.error || `${r.status} ${r.statusText}`);
        const name = /filename\*?=(?:UTF-8'')?"?([^";]+)/i.exec(r.headers.get("content-disposition") || "")?.[1];
        const href = URL.createObjectURL(await r.blob());
        const a = el("a", { href, download: name ? decodeURIComponent(name) : "" }); document.body.append(a); a.click(); a.remove();
        setTimeout(() => URL.revokeObjectURL(href), 1000);
      } catch (e) { GMP.failed(e); }
    };
    // Save the group image as.. like GMP's ShotGroupView.WriteView / WriteZoomed: the view = the target box as shown
    // (its size in screen pixels, the field colour behind the picture), the zoom = the whole picture at the shown scale
    const savePic = async which => {
      const svg = body.querySelector("svg[data-shots]"), v = svg?.sgView?.();
      if (!v) return;
      const copy = svg.cloneNode(true), ns = "http://www.w3.org/2000/svg";
      let box, w;
      if (which === "view") { box = { x: v.x + v.left / v.k, y: v.y + v.top / v.k, w: v.width / v.k, h: v.height / v.k }; w = Math.round(v.width); }
      else { box = { x: 0, y: 0, w: v.W, h: v.H }; w = Math.max(1, Math.round(v.W * v.k)); }
      copy.setAttribute("viewBox", `${box.x} ${box.y} ${box.w} ${box.h}`);
      copy.setAttribute("width", String(box.w)); copy.setAttribute("height", String(box.h));
      const back = document.createElementNS(ns, "rect");
      for (const [k, val] of Object.entries({ x: box.x, y: box.y, width: box.w, height: box.h, fill: getComputedStyle(svg).backgroundColor || "#fff" })) back.setAttribute(k, String(val));
      copy.prepend(back);
      try {
        const png = await GMP.rasterize(copy, w / box.w);
        const bytes = fromBase64(png.split(",")[1]);
        const fd = new FormData(); fd.append("which", which); fd.append("file", new Blob([bytes], { type: "image/png" }), "shotgroup.png");
        await download("savepic", { method: "POST", body: fd });
      } catch (e) { GMP.failed(e); }
    };
    const run = async m => {
      switch (m.key) {
        case "openimage": return pickImage();
        case "saveoriginal": return download("saveoriginal");
        case "saveview": return savePic("view");
        case "savezoom": return savePic("zoom");
        case "gallery": return sg("sgdo", { field: "gallery", item: m.item });
        case "delpic": {   // GMP's "Delete Image" question first
          const a = fresh()?.ask ?? d.ask;
          if (await GMP.ask(a.title, a.text, [a.yes, a.cancel]) !== 0) return;
          return sg("sgdo", { field: "delpic", on: true });
        }
        default: return sg("sgdo", { field: m.key });
      }
    };
    // GMP's RefreshMenu before the menu shows: the view's size and zoom for the save items' headers, what is enabled
    const menuAt = async (x, y) => {
      const v = body.querySelector("svg[data-shots]")?.sgView?.();
      try { await sg("sgmenu", { text: v ? `${Math.round(v.width)}:${Math.round(v.height)}:${v.k}` : "" }); } catch { return; }
      const nd = fresh(); if (!nd) return;
      const item = m => ({ label: m.label, enabled: () => m.enabled, run: () => run(m), sub: m.items ? () => m.items.map(item) : undefined });
      popup(x, y, nd.menu.map(m => m == null ? "-" : item(m)));
    };
    const onDo = (action, data) => {
      if (action === "undo") return;   // Ctrl+Z on the page is the load's undo already (app.js)
      if (action === "loadpic") return upload(data);
      if (action === "view") return sg("sgview", { text: data }).catch(() => {});   // GMP 1.1.45: the kept zoom / pan (js/shotgroups.js)
      if (action === "editnoteat") return sg("sgdo", { field: action, text: String(data) });
      return sg("sgdo", { field: action });
    };
    const body = el("div", { class: "tgroup csg sgtab" }, d.rows.map(r => GMP.tool.row(r, onSet, onDo)));
    const target = body.querySelector(".tsvg");
    if (target) {
      target.addEventListener("contextmenu", e => { e.preventDefault(); e.stopPropagation(); menuAt(e.clientX, e.clientY); });
      target.append(el("button", { class: "flat menu sgmenu", title: "GMP's right-click menu of the target", onclick: e => {
        e.stopPropagation(); const r = e.currentTarget.getBoundingClientRect(); menuAt(r.left, r.bottom + 2); } }, "Menu ▾"));
    }
    noteWindow(s, t, d);
    return body;
  }

  // GMP's Edit Note window over the tab: drawn in the tool dialog from the state's note rows while it is open; OK and
  // Cancel are tab actions, ✕ / Escape cancel too. Closing because the server has no note any more sends nothing.
  let noteOpen = null;   // { tab, dlg } while the window shows
  function noteWindow(s, t, d) {
    const dlg = noteOpen?.dlg ?? GMP.tool.free();
    if (!d.note) {
      if (noteOpen) { const o = noteOpen; noteOpen = null; if (o.dlg.open) o.dlg.close(); }
      return;
    }
    if (!dlg) return;   // all three tool dialogs in use
    const onSet = (key, input) => tab("sgnset", { tab: t.id, field: key, text: input.text, row: input.choice, on: input.checked });
    const onDo = action => tab("sgndo", { tab: t.id, field: action });
    GMP.tool.draw(dlg, { tool: { title: d.note.title, help: "doku:shotgroup", rows: d.note.rows, actions: [
      { name: "n-ok", label: "OK", primary: true, enabled: true }, { name: "n-cancel", label: "Cancel", enabled: true }] } }, onSet, onDo);
    dlg.classList.remove("wide");
    if (!noteOpen) {
      noteOpen = { tab: t.id, dlg };
      dlg.addEventListener("close", () => { if (noteOpen?.dlg === dlg) { noteOpen = null; onDo("n-cancel"); } }, { once: true });
    }
    if (!dlg.open) dlg.showModal();
  }

  onRender(s => {
    if (!s) { box.hidden = true; app.replaceChildren(); results.classList.remove("tab-open"); closeWin(); return; }
    drawAll(s);
    appendix(s);
  });
})();
