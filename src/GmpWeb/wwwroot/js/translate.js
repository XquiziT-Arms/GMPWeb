// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// Help ▸ Translate Application.. like GMP's TranslateWindow and its Find and Replace window: two modeless windows over
// the page. The editor itself is GMP's TranslateViewModel on the server (Features/Translate.cs); every action brings
// the whole editor back and the windows are redrawn from it. GMP's file dialogs are a file name here (saves go to the
// user locales folder), an upload (Open..) and a download (Export).
(function () {
  const { el, call, notice, failed, popup } = GMP;
  let dlg = null, ui = null, view = null;      // the editor window
  let sdlg = null, sui = null;                 // the search window
  let queue = Promise.resolve();
  let shownId;                                 // the entry the tree last scrolled to

  // ---------- talking to the server (one request after the other: an edit's change before the button it was followed by) ----------

  const run = (action, args = {}) => (queue = queue.then(() => send(() => call("POST", "/api/translate", { action, ...args }))));

  async function send(request) {
    let r;
    try { r = await request(); } catch (e) { failed(e); return null; }
    return handle(r);
  }

  async function handle(r) {
    for (const n of r.notices || []) notice(n);
    if (r.ask) { closeAsked(r.ask); return r; }
    if (r.askReset) {
      if (await ask(sdlg, "A new search resets the Undo of the last Replace all. Search anyway?", ["Search", "Back"]) === "Search")
        run("searchAll", { ...searchValues(), on: true });
      return r;
    }
    if (r.open === false) { close(); return r; }
    view = r;
    show();
    return r;
  }

  // ---------- the editor window ----------

  function build() {
    const button = (label, action, extra = {}) => el("button", { onclick: () => action(), ...extra }, label);
    const menuButton = (label, items) => el("button", { class: "menu", onclick: e => { e.stopPropagation(); const r = e.currentTarget.getBoundingClientRect(); popup(r.left, r.bottom + 2, items()); } }, label);
    ui = {
      title: el("strong"),
      source: el("button", { class: "tr-lang", onclick: e => langMenu(e, view.sourceItems.map(i => item(i, "source"))) }),
      destination: el("button", { class: "tr-lang", onclick: e => langMenu(e, destinationMenu()) }),
      file: el("span", { class: "tr-file" }),
      tree: el("div", { class: "tr-tree", tabindex: "0", onkeydown: treeKeys }),
      key: el("div", { class: "tr-key" }),
      src: el("textarea", { class: "tr-src", readOnly: true, spellcheck: "false" }),
      hint: el("div", { class: "tr-hint" }, "First translation, not yet checked: correct it, or press Translation correct."),
      dst: el("textarea", { class: "tr-dst", spellcheck: "false", onchange: () => commit() }),
      previous: button("Previous", () => run("previous")),
      next: button("Next", () => run("next")),
      nextUnprocessed: button("Next unprocessed item", () => run("nextUnprocessed")),
      confirm: button("Translation correct", () => run("confirm"),
        { title: "The pre-filled translation is correct: mark it as translated and go to the next unprocessed item." }),
      test: button("Test: alert box", () => run("test")),
      progress: el("progress", { max: "1" }),
      percent: el("span", { class: "tr-percent" }),
      ask: el("div", { class: "tr-ask", hidden: true }),
      upload: el("input", { type: "file", accept: ".locale,.xml", hidden: true, onchange: e => { const f = e.target.files[0]; e.target.value = ""; if (f) upload(f); } }),
    };
    const fileMenu = () => [
      { label: "New", sub: () => view.addItems.map(i => item(i, "add")) },
      { label: "Open…", run: () => ui.upload.click(), key: "Ctrl+O" },
      { label: "Save", run: () => save(false), key: "Ctrl+S", enabled: () => !!view.destination },
      { label: "Save as…", run: () => save(true), enabled: () => !!view.destination },
      { label: "Save the chosen source language as…", run: () => { location.href = "/api/translate/export"; } },
      "-",
      { label: "Close", run: () => run("close") },
    ];
    const editMenu = () => [{ label: "Find/Replace…", run: () => run("findReplace"), key: "Ctrl+F" }];
    dlg = el("dialog", { class: "translate", onkeydown: keys },
      el("div", { class: "tbody tr-body" },
        el("header", {}, ui.title, el("button", { "aria-label": GMP.closeText(), onclick: () => run("close") }, "✕")),
        el("div", { class: "tr-menus" }, menuButton("File", fileMenu), menuButton("Edit", editMenu)),
        ui.ask,
        el("div", { class: "tr-langs" },
          el("span", { class: "dim" }, "Source Language"), ui.source,
          el("span", { class: "dim" }, "Destination Language"), ui.destination,
          el("span", { class: "dim" }, "File (dest.):"), ui.file),
        el("div", { class: "tr-main" },
          ui.tree,
          el("div", { class: "tr-edit" },
            el("div", { class: "tr-head" }, "Edit Value"),
            ui.key,
            ui.src,
            el("div", { class: "tr-label" }, "Translation"),
            ui.hint,
            ui.dst,
            el("div", { class: "tr-buttons" }, ui.previous, ui.next, ui.nextUnprocessed, ui.confirm, ui.test))),
        el("div", { class: "tr-foot" }, ui.progress, ui.percent),
        ui.upload));
    document.body.append(dlg);
  }

  const item = (i, action) => ({ label: i.label, enabled: () => i.enabled, run: () => run(action, { code: i.code }) });
  const destinationMenu = () => [...view.destinationItems.map(i => item(i, "destination")), { label: "Add new language", sub: () => view.addItems.map(i => item(i, "add")) }];
  function langMenu(e, items) {
    e.stopPropagation();
    const r = e.currentTarget.getBoundingClientRect();
    popup(r.left, r.bottom + 2, items).classList.add("list");
  }

  // The translation box's text goes to the server as one edit when the box is left (GMP edits on every keystroke; the
  // tree and the progress follow here once the text is committed).
  function commit() {
    if (!view?.canEdit || ui.dst.value === view.translation) return Promise.resolve();
    return run("text", { text: ui.dst.value });
  }

  function keys(e) {
    const mod = (e.ctrlKey || e.metaKey) && !e.altKey;
    const k = e.key.toLowerCase();
    if (mod && e.key === "Enter") { e.preventDefault(); commit(); run("confirmOrNext").then(() => ui.dst.focus()); }
    else if (mod && k === "s") { e.preventDefault(); e.stopPropagation(); save(e.shiftKey); }
    else if (mod && k === "o") { e.preventDefault(); e.stopPropagation(); ui.upload.click(); }
    else if (mod && k === "f") { e.preventDefault(); e.stopPropagation(); run("findReplace"); }
    else if (e.key === "Escape" && !e.target.closest(".tr-ask")) { e.preventDefault(); e.stopPropagation(); run("close"); }
    else if (mod && (k === "z" || k === "y")) e.stopPropagation();   // the box's own undo, not the load's
  }

  function treeKeys(e) {
    if (e.key === "ArrowDown") { e.preventDefault(); run("next"); }
    else if (e.key === "ArrowUp") { e.preventDefault(); run("previous"); }
  }

  function show() {
    if (!dlg) build();
    fill();
    if (!dlg.open) { dlg.show(); ui.tree.focus(); }
    showSearch();
  }

  function fill() {
    const v = view;
    ui.title.textContent = v.title;
    ui.source.textContent = v.source.label + " ▾";
    ui.destination.textContent = v.destinationLabel + " ▾";
    ui.destination.classList.toggle("dim", !v.destination);
    ui.file.textContent = v.file;
    ui.file.title = v.file;
    drawTree(v);
    ui.key.textContent = v.keyName;
    ui.src.value = v.sourceText;
    ui.hint.hidden = !v.isFirst;
    const selectionChanged = v.selected !== shownId;
    if (selectionChanged || document.activeElement !== ui.dst || ui.dst.value === v.translation) ui.dst.value = v.translation;
    ui.dst.disabled = !v.canEdit;
    ui.previous.disabled = ui.next.disabled = !v.selected;
    ui.nextUnprocessed.disabled = !v.destination;
    ui.confirm.disabled = !v.canConfirm;
    ui.test.hidden = !v.isAlert;
    ui.test.disabled = !v.canEdit;
    ui.progress.value = v.progress;
    ui.percent.textContent = Math.round(v.progress * 100) + "%";
    if (selectionChanged) {
      shownId = v.selected;
      ui.tree.querySelector(".sel")?.scrollIntoView({ block: "nearest" });
    }
  }

  function drawTree(v) {
    const top = ui.tree.scrollTop;
    ui.tree.replaceChildren(...v.groups.map(g => el("div", { class: "tr-group" },
      el("div", { class: "tr-grow" + (v.selectedGroup === g.name ? " sel" : ""), onclick: () => run("expand", { group: g.name }) },
        el("span", { class: "tr-chev" }, g.expanded ? "▾" : "▸"), el("strong", {}, g.header), g.pencil && el("span", { class: "tr-pencil" }, "✎")),
      g.expanded && g.entries.map(e => el("div", {
        class: "tr-entry" + (e.id === v.selected ? " sel" : "") + (e.changed ? " changed" : ""),
        onclick: () => run("select", { group: g.name, name: e.name }),
      }, e.text)))));
    ui.tree.scrollTop = top;
  }

  // ---------- files ----------

  async function save(as) {
    if (!view?.destination) return;
    await commit();
    let name = null;
    if (as || view.needsName) {
      name = await askName(view.destination.code + ".locale");
      if (name == null) return;
    }
    run(as ? "saveAs" : "save", { name });
  }

  // GMP's question per language with unsaved changes (the destination first): Save, Discard or Cancel; a save without a
  // file of its own asks for the name. Then the editor closes with those answers.
  async function closeAsked(files) {
    const answers = [];
    for (const f of files) {
      const c = await ask(dlg, `The content of ${f.file} has changed. Save the changes?`, ["Save", "Discard", "Cancel"]);
      if (c !== "Save" && c !== "Discard") return;
      let name = null;
      if (c === "Save" && f.needsName) { name = await askName(f.code + ".locale"); if (name == null) return; }
      answers.push({ code: f.code, choice: c.toLowerCase(), name });
    }
    run("close", { answers });
  }

  async function upload(file, extra = {}) {
    const fd = new FormData();
    fd.append("file", file, file.name);
    for (const [k, v] of Object.entries(extra)) if (v != null) fd.append(k, v);
    let r;
    try {
      const res = await fetch("/api/translate/upload", { method: "POST", body: fd });
      r = await res.json();
      if (!res.ok) throw new Error(r.error || res.statusText);
    } catch (e) { failed(e); return; }
    if (r.askOverwrite) {
      if (await ask(dlg, `${r.askOverwrite} is already in the user locales folder. Replace it with the chosen file?`, ["Replace", "Cancel"]) === "Replace")
        upload(file, { ...extra, overwrite: "true" });
      return;
    }
    if (r.askChanged) {
      const f = r.askChanged;
      const c = await ask(dlg, `The content of ${f.file} has changed. Save the changes before the file is opened over it?`, ["Save", "Discard", "Cancel"]);
      if (c !== "Save" && c !== "Discard") return;
      let name = null;
      if (c === "Save" && f.needsName) { name = await askName(f.code + ".locale"); if (name == null) return; }
      upload(file, { ...extra, choice: c.toLowerCase(), name });
      return;
    }
    queue = queue.then(() => handle(r));
  }

  // ---------- questions inside a window (GMP's message boxes) ----------

  function ask(host, text, buttons, input) {
    const bar = host === sdlg ? sui.ask : ui.ask;
    return new Promise(resolve => {
      const done = v => { bar.hidden = true; bar.replaceChildren(); resolve(v); };
      const field = input != null && el("input", { type: "text", value: input, spellcheck: "false",
        onkeydown: e => { if (e.key === "Enter") { e.preventDefault(); done(field.value); } else if (e.key === "Escape") { e.preventDefault(); done(null); } } });
      bar.replaceChildren(el("span", {}, text), ...(field ? [field] : []),
        el("span", { class: "tr-askbtns" }, buttons.map((b, i) => el("button", { class: i === 0 ? "primary" : "", onclick: () => done(field ? (i === 0 ? field.value : null) : b) }, b))));
      bar.hidden = false;
      (field || bar.querySelector("button")).focus();
      if (field) field.select();
    });
  }

  const askName = suggested => ask(dlg, "File name in the user locales folder:", ["Save", "Cancel"], suggested).then(v => v == null || v.trim() === "" ? null : v.trim());

  // ---------- the search window (GMP's TranslateSearchWindow) ----------

  function buildSearch() {
    const text = cls => el("input", { type: "text", class: cls, spellcheck: "false", onchange: () => run("searchSet", searchValues()) });
    const check = (cls, label) => el("label", { class: "cb" }, el("input", { type: "checkbox", class: cls, onchange: () => run("searchSet", searchValues()) }), label);
    sui = {
      title: el("strong"),
      radios: el("div", { class: "tr-radios" }),
      find: text("tsfind"), replace: text("tsrepl"),
      regex: null, cs: null,
      search: el("button", { class: "primary", onclick: () => run("searchAll", searchValues()) }),
      results: el("div", { class: "tr-results" }),
      replaceAll: el("button", { onclick: () => run("replaceAll", searchValues()) }, "Replace all"),
      undo: el("button", { onclick: () => run("undo", searchValues()) }, "Undo"),
      ask: el("div", { class: "tr-ask", hidden: true }),
    };
    sui.find.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); run("searchAll", searchValues()); } });
    const regex = check("tsregex", "Regular Expressions"), cs = check("tscase", "Case sensitive");
    sdlg = el("dialog", { class: "trsearch", onkeydown: e => { if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); run("closeSearch"); } else if ((e.ctrlKey || e.metaKey) && !e.altKey) e.stopPropagation(); } },
      el("div", { class: "tbody tr-body" },
        el("header", {}, sui.title, el("button", { "aria-label": GMP.closeText(), onclick: () => run("closeSearch") }, "✕")),
        sui.ask,
        el("fieldset", {}, el("legend", {}, "Find:"),
          el("div", { class: "tr-searchin" }, el("span", { class: "dim" }, "Search in"), sui.radios),
          el("div", { class: "tr-opts" }, regex, cs),
          el("div", { class: "tr-findrow" }, sui.find, sui.search),
          el("div", { class: "dim tr-rxhelp" }, "(RegEx: $n = SubExpression no. n)")),
        el("fieldset", { class: "tr-resultset" }, el("legend", {}, "Search Results"), sui.results),
        el("fieldset", {}, el("legend", {}, "Replace with:"),
          el("div", { class: "tr-findrow" }, sui.replace, sui.replaceAll, sui.undo))));
    sui.regex = sdlg.querySelector(".tsregex"); sui.cs = sdlg.querySelector(".tscase");
    document.body.append(sdlg);
  }

  function searchValues() {
    const w = sui.radios.querySelector("input:checked");
    return { searchIn: w ? +w.value : 0, find: sui.find.value, replace: sui.replace.value, regex: sui.regex.checked, caseSensitive: sui.cs.checked };
  }

  function showSearch() {
    const s = view.search;
    if (!s || !s.open) { if (sdlg?.open) sdlg.close(); return; }
    if (!sdlg) buildSearch();
    sui.title.textContent = s.title;
    sui.radios.replaceChildren(...s.inItems.map((label, i) => el("label", { class: "cb" },
      el("input", { type: "radio", name: "tr-searchin", value: String(i), checked: s.searchIn === i, onchange: () => run("searchSet", searchValues()) }), label)));
    if (document.activeElement !== sui.find) sui.find.value = s.find;
    if (document.activeElement !== sui.replace) sui.replace.value = s.replace;
    sui.regex.checked = s.regex; sui.cs.checked = s.caseSensitive;
    sui.search.textContent = s.caption;
    sui.results.replaceChildren(...s.results.map((r, i) => el("div", { class: "tr-result" + (i === s.selected ? " sel" : ""), onclick: () => run("pickResult", { ...searchValues(), index: i }) },
      el("strong", {}, r.id), el("span", {}, r.line))));
    sui.replaceAll.disabled = !s.canReplace;
    sui.undo.disabled = !s.canUndo;
    if (!sdlg.open) { sdlg.show(); sui.find.focus(); sui.find.select(); }
  }

  function close() {
    view = null;
    shownId = undefined;
    if (sdlg?.open) sdlg.close();
    if (dlg?.open) dlg.close();
  }

  GMP.translate = () => run("open");   // Help ▸ Translate Application.. (reports.js lists the item in GMP's place)
})();
