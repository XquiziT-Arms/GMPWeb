// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// GMP's report window (Load Data ▸ Report), help window (Help ▸ Documentation, F1) and About box. The server turns
// the DokuWiki pages into HTML (Features/Reports.cs); this file shows them in one dialog with back/forward/home,
// a design picker, GMP's Edit this Page (a dialog), Save as PDF… and Print… (both the browser's own print of the shown
// page: its print window has Save as PDF).
(() => {
  const { el, call, notice, menu, state } = GMP;

  let dlg = null, mode = "help", hist = [], pos = -1, page = null;
  const ui = {};

  function build() {
    if (dlg) return dlg;
    ui.title = el("strong", { class: "rep-title" });
    ui.back = el("button", { title: GMP.T("Report_Back", "Back"), onclick: () => go(-1) }, "◀");
    ui.fwd = el("button", { title: GMP.T("Report_Forward", "Forward"), onclick: () => go(1) }, "▶");
    ui.home = el("button", { title: GMP.T("Report_Home", "Start page"), onclick: () => open(mode, null) }, "⌂");
    ui.design = el("select", { class: "rep-design", title: GMP.T("Web_ReportDesign", "Report design"), "aria-label": GMP.T("Web_ReportDesign", "Report design"),   // 01 W-10, final report 11
      onchange: e => load({ design: e.target.value }) });
    ui.edit = el("button", { onclick: () => edit() }, GMP.info()?.reportEdit || "Edit this Page");   // GMP's Report_Edit
    ui.pdf = el("button", { onclick: () => print(true) }, GMP.T("Report_SavePdf", "Save as PDF…"));
    ui.print = el("button", { onclick: () => print(false) }, GMP.T("Report_Print", "Print…"));
    // GMP 0.1.434's Copy page (HelpWindow, help only): the shown page's text (the server's HelpViewModel.PageText) on the
    // clipboard; a refusal leaves it as it was, as GMP's CopyText does
    ui.copy = el("button", { onclick: () => GMP.tool.copy(page?.text ? Promise.resolve(page.text) : Promise.reject()) }, GMP.T("Help_CopyPage", "Copy page"));
    ui.designer = el("button", { onclick: () => designer() }, GMP.T("Cmd_ReportDesigner", "Report Designer…"));   // GMP's Report_* / Cmd_* texts (01 W-4)
    ui.body = el("div", { class: "rep-body", onclick: e => {
      const a = e.target.closest("a[data-page]");
      if (!a) return;
      e.preventDefault();
      open(mode, a.dataset.page, true);
    } });
    // GMP 0.1.384's help search (#249, HelpWindow): the box right of the bar, the hit list left of the page while it holds a search
    const searchText = GMP.T("Help_Search", "Search the help");
    ui.search = el("input", { type: "text", class: "rep-search", placeholder: searchText, "aria-label": searchText,
      oninput: () => { clearTimeout(searchTimer); searchTimer = setTimeout(search, 150); }, onkeydown: searchKey });
    ui.none = el("p", { class: "rep-none", hidden: true }, GMP.T("Help_SearchNone", "Nothing found."));
    ui.hitList = el("div", { class: "rep-hitlist", role: "listbox", tabindex: "0", "aria-label": searchText, onkeydown: hitKey });
    ui.hits = el("div", { class: "rep-hits", hidden: true }, ui.none, ui.hitList);
    dlg = el("dialog", { id: "report", class: "report" },
      el("div", { class: "rep-frame" },
        el("header", { class: "rep-bar" },
          el("span", { class: "rep-nav" }, ui.back, ui.fwd, ui.home),
          ui.title,
          el("span", { class: "rep-actions" }, ui.design, ui.designer, ui.edit, ui.pdf, ui.print, ui.copy, ui.search),
          // 01 W-1: the ✕ is the bar's own item, so on a phone it stays on the first row beside the title (app.css)
          el("button", { class: "rep-close", onclick: () => dlg.close(), "aria-label": GMP.closeText() }, "✕")),
        el("div", { class: "rep-main" }, ui.hits, ui.body),
        ui.credit = el("div", { class: "rep-credit", hidden: true })));   // GMP's HelpWindow credit line (Help_Credit), help mode only
    // HelpWindow.OnKeyDown: Ctrl+F (Cmd+F on a Mac) = the search box with its text selected, in the help window only
    dlg.addEventListener("keydown", e => {
      if (mode !== "help" || e.key.toLowerCase() !== "f" || e.shiftKey || e.altKey || !(e.ctrlKey || e.metaKey)) return;
      if (document.querySelector("dialog.tool[open]")) return;
      e.preventDefault(); e.stopPropagation();
      ui.search.focus(); ui.search.select();
    });
    document.body.append(dlg);
    return dlg;
  }

  // ---------- help search (GMP's HelpViewModel.SearchText / Hits / OpenHit, GET /api/help/search) ----------
  let searchTimer = 0, searchSeq = 0, hits = [], sel = -1, searching = false;
  async function search() {
    clearTimeout(searchTimer); searchTimer = 0;
    const q = ui.search.value, my = ++searchSeq;
    let d;
    try { d = await call("GET", "api/help/search?q=" + encodeURIComponent(q)); } catch (e) { if (my === searchSeq) notice(e.message, "error"); return; }
    if (my !== searchSeq) return;
    hits = d.hits || []; sel = -1; searching = !!d.searching;
    ui.hits.hidden = !searching || mode !== "help";
    ui.none.hidden = !d.nothingFound;
    ui.hitList.replaceChildren(...hits.map((h, i) => el("div", { class: "rep-hit", role: "option", "aria-selected": "false",
      onclick: () => pick(i) },
      el("strong", {}, h.title),
      el("span", {}, h.before, el("mark", {}, h.match), h.after))));
  }
  // the chosen hit (again: back to its passage): select it in the list and open its page there
  function pick(i) {
    if (i < 0 || i >= hits.length) return;
    sel = i;
    ui.hitList.querySelectorAll(".rep-hit").forEach((n, j) => n.setAttribute("aria-selected", j === i ? "true" : "false"));
    ui.hitList.children[i]?.scrollIntoView({ block: "nearest" });
    openHit(hits[i]);
  }
  function openHit(h) {
    if (!h) return;
    if (page?.id === h.page && mode === "help") passage(h.block);
    else load({ page: h.page, block: h.block });
  }
  // HelpWindow.OnPassage: the passage at the top of the shown page (the server marks each block with data-block)
  function passage(block) {
    const m = ui.body.querySelector(`[data-block="${block}"]`);
    if (!m) return;
    ui.body.scrollTop = Math.max(0, m.getBoundingClientRect().top - ui.body.getBoundingClientRect().top + ui.body.scrollTop - 8);
  }
  // HelpWindow.OnSearchKey: Enter opens the first hit, Down goes to the hits, Escape empties a filled box (an empty one closes)
  function searchKey(e) {
    if (e.ctrlKey || e.metaKey || e.altKey || e.shiftKey) return;
    if (e.key === "Enter") {
      e.preventDefault();
      // the typing not searched yet is searched first, as GMP's binding has the hits by then
      (searchTimer ? search() : Promise.resolve()).then(() => openHit(hits[0]));
    } else if (e.key === "ArrowDown" && hits.length) {
      e.preventDefault();
      ui.hitList.focus();
      pick(Math.max(0, sel));
    } else if (e.key === "Escape" && ui.search.value) {
      e.preventDefault(); e.stopPropagation();
      ui.search.value = "";
      search();
    }
  }
  // the list's keys: ↑ / ↓ select (GMP's SelectionChanged opens the hit), Enter opens the selected one again
  function hitKey(e) {
    if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      pick(Math.min(hits.length - 1, Math.max(0, sel + (e.key === "ArrowDown" ? 1 : -1))));
    } else if (e.key === "Enter" && sel >= 0) { e.preventDefault(); openHit(hits[sel]); }
  }

  // ---------- navigation ----------
  function open(m, id, push) {
    build();
    if (m !== mode || !push) { hist = []; pos = -1; }
    mode = m;
    if (!dlg.open) {
      // a new HelpWindow starts with an empty search box
      ui.search.value = ""; hits = []; sel = -1; searching = false; ++searchSeq; clearTimeout(searchTimer); searchTimer = 0;
      ui.hitList.replaceChildren(); ui.hits.hidden = ui.none.hidden = true;
      dlg.showModal();
    }
    load({ page: id, push: push || hist.length === 0 });
  }

  function go(step) {
    const p = pos + step;
    if (p < 0 || p >= hist.length) return;
    pos = p;
    load({ page: hist[pos], push: false });
  }

  let loadSeq = 0;
  async function load({ page: id, design, push, block }) {
    // the search box and its hits are the help window's (HelpWindow); the report window has none
    ui.search.hidden = mode !== "help";
    ui.hits.hidden = mode !== "help" || !searching;
    let url;
    if (mode === "help") url = "api/help" + (id ? "?page=" + encodeURIComponent(id) : "");
    else {
      const s = state();
      if (!s) { dlg.close(); return; }
      url = `api/s/${s.id}/report` + (design ? "?design=" + encodeURIComponent(design) : id ? "?page=" + encodeURIComponent(id) : "");
    }
    let d;
    const my = ++loadSeq;   // a slower earlier page (another load, report or topic) never replaces a newer one
    try { d = await call("GET", url); } catch (e) { if (my === loadSeq) notice(e.message, "error"); return; }
    if (my !== loadSeq || !dlg?.open) return;
    page = d;
    if (push !== false) { hist = hist.slice(0, pos + 1); hist.push(d.id); pos = hist.length - 1; }
    ui.title.textContent = d.title;
    ui.credit.textContent = GMP.info().helpCredit || "";
    ui.credit.hidden = mode !== "help" || !ui.credit.textContent;
    ui.body.innerHTML = d.html;
    ui.body.scrollTop = 0;
    if (block != null && mode === "help") requestAnimationFrame(() => passage(block));   // a search hit's passage
    // the results diagram at the load screen's default proportions (the pane's own chart takes the pane's shape), laid out
    // by the server at that size (07 gap 8, row 110)
    const repChart = ui.body.querySelector(".rep-chart") ? await GMP.chartData(640, 330).catch(() => null) : null;
    for (const holder of ui.body.querySelectorAll(".rep-chart")) {
      const c = repChart && GMP.chartSvg(repChart, { hover: false });   // a picture: no crosshair (GMP 0.1.378, #244)
      if (c) holder.append(el("span", { class: "chart" }, c));
      else holder.textContent = "[results diagram: no results]";
    }
    // GMP's tracking diagram pictures: the live control at the fitted width (Features/TrackDiagram.cs, js/track-diagram.js)
    if (mode !== "help") for (const holder of ui.body.querySelectorAll(".rep-track")) GMP.trackHolder(state(), holder);
    // GMP's propellant chart picture (PropellantChartView): the server's SVG at the size the holder gets, square like GMP's
    // native 500 × 500 unless the markup asked a height, redrawn on a resize or a theme flip
    if (mode !== "help") for (const holder of ui.body.querySelectorAll(".rep-prop")) propHolder(holder);
    ui.back.disabled = pos <= 0; ui.fwd.disabled = pos >= hist.length - 1;
    const report = mode === "report";
    ui.design.hidden = ui.designer.hidden = !report || !(d.designs?.length);
    if (report) {
      // the empty entry = GMP 0.1.378's PlaceholderText Assist_Ps_Select (#244) while no design is chosen
      ui.design.replaceChildren(el("option", { value: "" }, GMP.T("Assist_Ps_Select", "Select…")),...(d.designs || []).map(n => el("option", { value: n, selected: n === d.design }, n)));
      ui.edit.hidden = !!d.isDesign;
      // GMP's one "Edit this Page" button (Report_Edit) on every page, the template page too (PageEditViewModel knows which)
      ui.edit.textContent = GMP.info()?.reportEdit || "Edit this Page";
      ui.edit.title = d.isTemplate ? "Edit the load's report template" : "";
    } else ui.edit.hidden = true;
    ui.pdf.hidden = !report;   // GMP's help window prints only
    ui.copy.hidden = mode !== "help";   // and copies its page (GMP 0.1.434)
  }

  const theme = () => document.documentElement.dataset.theme || (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
  function propHolder(holder) {
    const s = state();
    if (!s) return;
    const asked = +holder.dataset.height || 0;
    let seq = 0, width = 0;
    const load = async () => {
      if (!holder.isConnected) return;
      const w = Math.max(40, Math.round(holder.clientWidth)), h = asked || w;
      holder.style.height = h + "px";
      const my = ++seq;
      try {
        const r = await fetch(`api/s/${s.id}/propellant?w=${w}&h=${h}&theme=${theme()}`);
        if (!r.ok) throw new Error(await r.text());
        const svg = await r.text();
        if (my !== seq || !holder.isConnected) return;
        holder.innerHTML = svg;
      } catch (e) { if (my === seq) holder.textContent = "[propellant graph: " + e.message + "]"; }
    };
    // the observer only reads the width; the height is set by load(), outside its delivery. A holder the next page replaced
    // lets its observer go (removing it reports a last size).
    const obs = new ResizeObserver(() => {
      if (!holder.isConnected) { obs.disconnect(); return; }
      if (holder.clientWidth && holder.clientWidth !== width) { width = holder.clientWidth; requestAnimationFrame(load); }
    });
    obs.observe(holder);
    holder.addEventListener("themechange", load);
  }
  // redraw the propellant pictures when the theme flips, as the tracking diagram's boxes do
  const flipProps = () => { for (const h of document.querySelectorAll(".rep-prop")) h.dispatchEvent(new Event("themechange")); };
  new MutationObserver(flipProps).observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
  matchMedia("(prefers-color-scheme: dark)").addEventListener("change", flipProps);

  // ---------- the Report Designer (a tool dialog on GMP's ReportDesignerViewModel, Features/ReportDesigner.cs) ----------
  // GMP's Load Data ▸ Report Designer.. opens it on the shown design; the report window's button too. While it is open the
  // report window follows GMP's callbacks (MainWindow.OpenReportDesigner): Changed = ReportViewModel.RefreshDesigns = the
  // design list and the shown page again; Moved = DesignMoved = the shown design renamed follows the new name, deleted
  // goes Home. When it closes the report shows the design it had open (a deleted one falls back to GMP's standard report).
  async function designer() {
    const shown = page?.design || "";
    const onNotify = n => {
      if (!dlg?.open || mode !== "report") return;
      const ev = JSON.parse(n);
      const same = (a, b) => (a || "").toLowerCase() === (b || "").toLowerCase();
      if (ev.moved && page?.design && same(page.design, ev.moved[0])) { load(ev.moved[1] == null ? { push: false } : { design: ev.moved[1], push: false }); return; }
      if (ev.changed) load({ page: page?.id, design: page?.design || undefined, push: false });
    };
    const r = await GMP.tool.open("report-designer", { design: shown }, { onNotify });
    if (dlg?.open && mode === "report") load({ design: r || shown || undefined, push: false });
  }
  // the designer's Show: the report window with that design
  function showDesign(name) {
    build();
    if (mode !== "report") { hist = []; pos = -1; mode = "report"; }
    if (!dlg.open) dlg.showModal();
    load({ design: name, push: hist.length === 0 });
  }

  // ---------- edit ----------
  // "Edit this Page": GMP's PageEditWindow as a tool dialog on GMP's PageEditViewModel (Features/PageEdit.cs); Restore
  // original sits in it as in GMP. The report redraws when it closes (a saved template note reloads the load first).
  function edit() {
    const s = state();
    if (!s || !page) return;
    GMP.tool.open("page-edit", { page: page.id }, { session: s.id, onClose: () => { if (dlg?.open && mode === "report") load({ page: page.id, push: false }); } });
  }

  // ---------- GMP's Save as PDF… and Print… ----------
  // The browser's own print of the shown page (2026-12-23; was GMP's print preview and PDF writer on the server): only the
  // page's text and pictures print (app.css, body.rep-printing), in the light colours, on white. Save as PDF… is the same
  // print window, whose destination Save as PDF writes the file; the window's title is GMP's PDF file name (the load's name
  // and the time), which browsers offer as the file name.
  function print(pdf) {
    if (!page || !dlg?.open) return;
    if (pdf) notice(GMP.T("Web_PrintSavePdf", "In the print window, choose Save as PDF as the printer."));
    const root = document.documentElement, theme = root.dataset.theme, title = document.title;
    let done = false;
    const restore = () => {
      if (done) return;
      done = true;
      document.body.classList.remove("rep-printing");
      if (theme == null) delete root.dataset.theme; else root.dataset.theme = theme;
      document.title = title;
    };
    root.dataset.theme = "light";
    document.body.classList.add("rep-printing");
    document.title = mode === "report" && page.pdfName ? page.pdfName : page.title || title;
    window.addEventListener("afterprint", restore, { once: true });
    // the browser may show its window only after this returns (Safari, Firefox): the page stays set up until afterprint
    setTimeout(() => window.print(), 0);
  }

  // ---------- about ----------
  async function about() {
    let a;
    try { a = await call("GET", "api/about"); } catch (e) { notice(e.message, "error"); return; }
    // GMP's AboutWindow: name, build, copyright, its three lines, then License / Notice show their text in one box
    const shown = el("pre", { class: "rep-pre about-text", hidden: true });
    const show = t => { shown.textContent = t || ""; shown.hidden = !t; };
    // the static site's build, as the running page's files were built with it (tools/pages/boot-site.py); none on the server
    const build = document.querySelector('meta[name="gmp-web-build"]')?.content || "";
    const newer = el("p", { class: "about-newer", hidden: true });
    const d = el("dialog", { class: "about", "aria-label": a.title },
      el("div", { class: "tbody" },
        el("header", {}, el("strong", { class: "about-name" }, a.name), el("button", { onclick: () => d.close(), "aria-label": GMP.closeText() }, "✕")),
        el("p", {}, a.version),
        build && el("p", { class: "about-build" }, "GMP Web " + build),
        newer,
        el("p", {}, a.copyright),
        ...(a.lines || []).map(t => el("p", {}, t)),
        el("p", { class: "dim" }, "GMP Web: GMP's load screen, reports, help and tools in a browser. It runs on this computer, or on your home network."),
        shown,
        el("footer", {},
          a.license && el("button", { onclick: () => show(a.license) }, a.showLicense),
          a.notice && el("button", { onclick: () => show(a.notice) }, a.showNotice),
          el("button", { class: "primary", onclick: () => d.close() }, a.ok))));
    d.addEventListener("close", () => d.remove());
    document.body.append(d);
    d.showModal();
    if (build) newerBuild(build).then(live => {
      if (!live || !d.isConnected) return;
      newer.append((a.newBuild || "New version {0} is available!").replace("{0}", live));
      // Restart now: the page starts again on it, as from the update window (js/update.js)
      if (a.restart) newer.append(" ", el("button", { onclick: () => { d.close(); GMP.update.restart(); } }, a.restart));
      newer.hidden = false;
    });
  }

  // the site's build now (its version.json, never a cached copy) when it is newer than the running one, else null:
  // "<version>-w<GMP Web's build>" compared by the version, then the build (a stale copy of an older one says nothing)
  async function newerBuild(running) {
    const parts = s => /^(\d+)\.(\d+)\.(\d+)-w(\d+)/.exec(s || "")?.slice(1).map(Number);
    try {
      const r = await fetch("version.json", { cache: "no-store", signal: AbortSignal.timeout(10000) });
      const live = r.ok ? (await r.json())?.build : null;
      const [p, q] = [parts(running), parts(live)];
      if (!p || !q) return null;
      for (let i = 0; i < 4; i++) if (q[i] !== p[i]) return q[i] > p[i] ? live : null;
    } catch { }
    return null;
  }

  // ---------- menus and keys ----------
  menu("Menu_LoadData", { text: "Cmd_Report", run: () => open("report", null), needsLoad: true });
  menu("Menu_LoadData", { text: "Cmd_ReportDesigner", run: () => designer() });
  // GMP's Help menu (its entries in GMP's MenuModel); the links and the update check are js/update.js (Features/Updates.cs)
  const help = () => GMP.info()?.help || {};
  menu("Menu_Help", { text: "Cmd_Documentation", run: () => open("help", null) });
  // GMP shows Documentation (PDF)… only when doku/pdf exists beside the program, enabled when a manual PDF is there
  menu("Menu_Help", { text: "Cmd_DocumentationPdf", run: () => GMP.update.manual(), hidden: () => !help().manualFolder, enabled: () => !!help().manual });
  // GMP 1.1.42 (FR-25): Symbols and abbreviations, the help page HelpViewModel.LegendId
  menu("Menu_Help", { text: "Cmd_Legend", run: () => open("help", "doku:legend") });
  menu("Menu_Help", { text: "Cmd_DokuSyntax", run: () => open("help", "syntax") });
  menu("Menu_Help", { text: "Cmd_Translate", run: () => GMP.translate() });   // js/translate.js
  menu("Menu_Help", { text: "Cmd_Discord", run: () => GMP.update.link(help().discord) });
  // GMP 0.1.451 (#285): Charlie's tribute to Gordon, the help page HelpViewModel.TributeId ("tribute", English only)
  menu("Menu_Help", { text: "Cmd_CharlieTribute", run: () => open("help", "tribute") });
  menu("Menu_Help", { text: "Cmd_GordonMemorial", run: () => GMP.update.link(help().memorial) });
  menu("Menu_Help", { text: "Cmd_CheckUpdate", run: () => GMP.update.check() });
  menu("Menu_Help", { text: "Cmd_About", run: () => about() });
  // the menu keys (F1, Shift+F1, Ctrl+Shift+R) run through app.js's menu-key dispatcher like the other items
  document.addEventListener("keydown", e => {
    // GMP's ReportWindow / HelpWindow: Ctrl+P = Print… while the window is open
    if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === "p" && dlg?.open && !document.querySelector("dialog.tool[open]")) { e.preventDefault(); print(false); }
  });

  // GMP's Help.Topic for the report window: F1 on a report opens doku:report, on the help window itself nothing
  GMP.report = { open, about, showDesign, helpTopic: () => dlg?.open ? (mode === "help" ? false : "doku:report") : null };
})();
