// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// View ▸ Colors, Appearance.. like GMP's AppearanceWindow: a modeless window on GMP's AppearanceViewModel
// (Features/Appearance.cs). Every action brings the window's state back and the window is redrawn from it. GMP's
// message boxes (the preset's name, the Delete / Reset questions) are a bar in the window; Import.. is an upload,
// Export.. a download, the swatch opens the browser's colour picker. Apply / OK switch the page's own theme to the
// preset's lightness and make the server-drawn pictures fetch again (GMP.relook).
(function () {
  const { el, call, notice, failed, setTheme, relook } = GMP;
  let dlg = null, ui = null, view = null;
  let queue = Promise.resolve();
  let pendingUpload = null;   // the .colortheme file the server asked a name for

  const run = (action, args = {}) => (queue = queue.then(() => send(() => call("POST", "/api/appearance", { action, ...args }), action)));

  async function send(request, action) {
    let r;
    try { r = await request(); } catch (e) { failed(e); return null; }
    return handle(r, action);
  }

  async function handle(r, action) {
    for (const n of r.notices || []) notice(n);
    if (r.askName != null) { asked(r, action); return r; }
    if (r.confirm) {
      const action = r.confirm.startsWith("Delete") ? "delete" : "reset";
      if (await ask(r.confirm, ["Yes", "No"]) === "Yes") run(action, { on: true });
      return r;
    }
    if (r.active) applied(r.active);
    if (r.open === false) { close(); return r; }
    view = r;
    show();
    return r;
  }

  // the server asked for a preset's name (New.., New with copy.., Rename.., an import whose name is taken)
  async function asked(r, action) {
    const name = await ask(r.title + ":", ["OK", "Cancel"], r.askName);
    if (name == null || name.trim() === "") { pendingUpload = null; return; }
    if (r.file) { const f = pendingUpload; pendingUpload = null; if (f) upload(f, name.trim()); }
    else run(action, { name: name.trim() });
  }

  // the colours in use changed (another preset applied, the applied one edited): a user preset brings its own
  // lightness (a.user: also the shipped themes past Default / Default Dark), those two follow the page's theme; the
  // server-drawn pictures are fetched again
  let lastLook = null;
  function applied(a) {
    if (a.look === lastLook) return;
    const first = lastLook === null;
    lastLook = a.look;
    if (a.user) setTheme(a.light ? "light" : "dark");
    if (!first) relook();
  }

  function build() {
    const button = (label, action, extra = {}) => el("button", { onclick: () => action(), ...extra }, label);
    const check = (sw, label) => {
      const box = el("input", { type: "checkbox", onchange: e => run("switch", { switch: sw, on: e.target.checked }) });
      return { box, label: el("label", { class: "cb" }, box, label) };
    };
    ui = {
      title: el("strong"),
      preset: el("select", { onchange: e => run("preset", { index: +e.target.value }) }),
      new: button("New…", () => run("new")),
      newCopy: button("New preset from a copy of this one…", () => run("newCopy")),
      rename: button("Rename…", () => run("rename")),
      delete: button("Delete", () => run("delete")),
      appendStandard: button("Add missing standard colors", () => run("appendStandard")),
      reset: button("Reset", () => run("reset")),
      import: button("Import…", () => ui.upload.click()),
      export: button("Export…", () => { location.href = `/api/appearance/export?index=${view.preset}`; }),
      windowBg: check("windowBg", "Colored Window Background"),
      tabPanel: check("tabPanel", "Colored tab panel (flat)"),
      scrollbars: check("scrollbars", "Colored Scrollbars (flat)"),
      error: el("div", { class: "ap-error", hidden: true }),
      note: el("div", { class: "ap-note", hidden: true }),
      ask: el("div", { class: "tr-ask", hidden: true }),
      rows: el("div", { class: "ap-rows" }),
      upload: el("input", { type: "file", accept: ".colortheme,.txt", hidden: true, onchange: e => { const f = e.target.files[0]; e.target.value = ""; if (f) upload(f, null); } }),
    };
    dlg = el("dialog", { class: "appearance", onkeydown: keys },
      el("div", { class: "tbody ap-body" },
        el("header", {}, ui.title, el("button", { "aria-label": GMP.closeText(), onclick: () => run("close") }, "✕")),
        el("div", { class: "ap-preset" }, el("span", { class: "dim" }, "Color preset"), ui.preset),
        el("div", { class: "ap-buttons" }, ui.new, ui.newCopy, ui.rename, ui.delete, ui.appendStandard, ui.reset, ui.import, ui.export),
        el("div", { class: "ap-switches" }, ui.windowBg.label, ui.tabPanel.label, ui.scrollbars.label),
        ui.error, ui.note, ui.ask,
        el("div", { class: "ap-head" }, "Colors"),
        ui.rows,
        el("footer", { class: "ap-foot" },
          el("button", { onclick: () => run("standard") }, "Standard"),
          el("span", { class: "ap-gap" }),
          el("button", { onclick: () => run("apply") }, "Apply"),
          el("button", { onclick: () => run("close") }, "Cancel"),
          el("button", { class: "primary", onclick: () => run("ok") }, "OK")),
        ui.upload));
    document.body.append(dlg);
  }

  function keys(e) {
    if (e.key === "Escape" && !e.target.closest(".tr-ask")) { e.preventDefault(); e.stopPropagation(); run("close"); }
    else if ((e.ctrlKey || e.metaKey) && !e.altKey) e.stopPropagation();   // the box's own shortcuts, not the load's
  }

  function show() {
    if (!dlg) build();
    fill();
    if (!dlg.open) { dlg.show(); ui.preset.focus(); }
  }

  function fill() {
    const v = view;
    ui.title.textContent = v.title;
    ui.preset.replaceChildren(...v.presets.map((p, i) => el("option", { value: i, selected: i === v.preset }, p + (i === v.activeIndex ? "  ✓" : ""))));
    ui.preset.value = v.preset;
    for (const b of [ui.rename, ui.delete, ui.appendStandard, ui.reset]) b.disabled = !v.isUserPreset;
    for (const [c, on] of [[ui.windowBg, v.coloredWindowBg], [ui.tabPanel, v.coloredTabPanel], [ui.scrollbars, v.coloredScrollbars]]) {
      c.box.checked = on; c.box.disabled = !v.isUserPreset;
    }
    ui.error.hidden = !v.error; ui.error.textContent = v.error || "";
    ui.note.hidden = !v.note; ui.note.textContent = v.note || "";
    // the rows are kept by key: an input whose change is being sent isn't torn down under the event
    const have = new Map([...ui.rows.children].map(r => [r.dataset.key, r]));
    const rows = v.colours.map(c => {
      let r = have.get(c.key);
      if (!r) r = row(c);
      const [, swatch, hex] = r.children;
      swatch.value = c.hex; swatch.disabled = c.readOnly;
      if (document.activeElement !== hex) hex.value = c.hex;
      hex.readOnly = c.readOnly;
      r.classList.toggle("marked", !!c.marked);
      r.classList.toggle("ro", !!c.readOnly);
      return r;
    });
    ui.rows.replaceChildren(...rows);
  }

  function row(c) {
    const swatch = el("input", { type: "color", class: "ap-swatch", title: c.description ? c.description + "\nClick to choose the color." : "Click to choose the color.",
      onchange: e => run("colour", { key: c.key, hex: e.target.value }) });
    const hex = el("input", { type: "text", class: "ap-hex", spellcheck: "false", maxlength: "7",
      onchange: e => run("colour", { key: c.key, hex: e.target.value }).then(r => { if (r?.error) e.target.value = r.colours.find(x => x.key === c.key)?.hex ?? e.target.value; }),
      onkeydown: e => { if (e.key === "Enter") { e.preventDefault(); e.target.blur(); } } });
    return el("div", { class: "ap-row", "data-key": c.key }, el("span", { class: "ap-key", title: c.description || "" }, c.key), swatch, hex);
  }

  async function upload(file, name) {
    if (file.size > 1024 * 1024) { notice("The color theme file could not be used: it is too large.", true); return; }
    const form = new FormData();
    form.append("file", file, file.name);
    if (name != null) form.append("name", name);
    pendingUpload = file;
    queue = queue.then(() => send(async () => {   // the import's name question comes back with file: true
      const res = await fetch("/api/appearance/upload", { method: "POST", body: form });
      const r = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(r.error || res.statusText);
      return r;
    }));
    await queue;
  }

  function ask(text, buttons, input) {
    const bar = ui.ask;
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

  function close() {
    view = null;
    if (dlg?.open) dlg.close();
  }

  // the page's theme follows the active user preset from the start
  call("GET", "/api/appearance/active").then(applied).catch(() => { });

  // GMP's AppLook: the preset's window / tab / list colours as the page's CSS variables (Features/Appearance.cs
  // Chrome), a set for the light and the dark look like the drawing's colours, read again when the look changes;
  // a colour the preset's switches leave out keeps the stylesheet's own, as GMP keeps its theme's value
  const chromeStyle = el("style");
  document.head.append(chromeStyle);
  function loadChrome() {
    return call("GET", "/api/appearance/chrome").then(c => {
      const vars = set => Object.entries(set).map(([k, v]) => `--${k}: ${v};`).join(" ");
      chromeStyle.textContent = `:root { ${vars(c.light)} }
@media (prefers-color-scheme: dark) { :root:not([data-theme="light"]) { ${vars(c.dark)} } }
:root[data-theme="dark"] { ${vars(c.dark)} }`;
    }).catch(() => { });
  }
  loadChrome();
  GMP.onLook(loadChrome);

  GMP.appearance = () => run("open");
})();
