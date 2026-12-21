// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// Edit ▸ Find/Replace.. (Ctrl+F) and Continue search.. (F3) like GMP's FindReplaceWindow: a modeless window over the
// page that works on the text box that had the focus (a load field or the note editor, like GMP's text boxes and note
// editor). The search runs in GMP's view model on the server (Features/FindReplace.cs); this applies what it selected
// or replaced. A replacement is sent as if typed: one step of the load's undo, as in GMP.
(function () {
  const { el, call, notice, failed, menu } = GMP;
  let last = null;     // the box Find works on: its load, key and the selection it had when it lost the focus (GMP's KeptSelectionTarget)
  let dlg = null, ui = null, view = null;

  const isBox = a => a && (a.tagName === "TEXTAREA" || (a.tagName === "INPUT" && a.type === "text")) && a.dataset.key && !a.closest("dialog, .popup");
  const keep = a => { last = { load: GMP.state()?.id, key: a.dataset.key, start: a.selectionStart, end: a.selectionEnd }; };
  document.addEventListener("focusin", e => { if (isBox(e.target)) keep(e.target); });
  document.addEventListener("focusout", e => { if (isBox(e.target) && last?.key === e.target.dataset.key) keep(e.target); });
  document.addEventListener("selectionchange", () => { const a = document.activeElement; if (isBox(a) && last?.key === a.dataset.key) keep(a); });

  // The box as it is now: the page redraws its boxes, so it is found again by its key, in the load it belongs to.
  const box = () => {
    if (isBox(document.activeElement)) keep(document.activeElement);
    return last && GMP.state()?.id === last.load ? GMP.visibleKey(document, last.key) : null;
  };
  const target = b => {
    const live = document.activeElement === b;
    return { target: `${last.load}/${last.key}`, text: b.value, start: live ? b.selectionStart : last.start, end: live ? b.selectionEnd : last.end, readOnly: b.readOnly };
  };

  async function run(action) {
    const b = box();
    if (!b) { notice("Click into a text box first: Find works on the text box that had the focus."); return; }
    let r;
    try { r = await call("POST", "api/find", { action, ...target(b), ...(dlg?.open ? values() : {}) }); }
    catch (e) { failed(e); return; }
    view = r;
    for (const n of r.notices) notice(n);
    await apply(b, r.actions);
    if (r.opened) show(); else if (dlg?.open) fill();
  }

  async function apply(b, actions) {
    for (const a of actions) {
      if (a.kind === "replace") {
        const v = b.value;
        b.value = v.slice(0, a.start) + a.text + v.slice(a.start + a.length);
        select(b, a.start, a.text.length);
        b.dispatchEvent(new Event("change"));   // the box's own edit: the load field (one undo step) or the note
        await GMP.idle();
        b = box() || b;
      } else if (a.kind === "select") select(b, a.start, a.length);
    }
  }

  function select(b, start, length) {
    b.focus({ preventScroll: true });
    try { b.setSelectionRange(start, start + length); } catch { }
    last.start = start; last.end = start + length;
    b.scrollIntoView({ block: "nearest" });
  }

  // ---------- the window ----------

  function build() {
    const text = (cls, extra = {}) => el("input", { type: "text", class: cls, spellcheck: "false", ...extra,
      onkeydown: e => { if (e.key === "Enter") { e.preventDefault(); run("next"); } } });
    const check = (cls, label, onchange) => el("label", { class: "cb" }, el("input", { type: "checkbox", class: cls, onchange }), label);
    const button = (label, action, cls) => el("button", { class: cls, onmousedown: e => e.preventDefault(), onclick: () => run(action) }, label);
    ui = {
      find: text("ffind"), replace: text("frepl"),
      doReplace: null, inSelection: null, regex: null, fromCursor: null,
      status: el("div", { class: "find-status" }),
      replaceAll: button("Replace all", "all"), replaceOne: button("Replace", "replace"), next: button("Find next", "next", "primary"),
    };
    const canReplace = () => { ui.replace.disabled = !ui.doReplace.checked; const b = box(); ui.replaceAll.disabled = ui.replaceOne.disabled = !(ui.doReplace.checked && b && !b.readOnly); };
    const rows = [
      el("header", {}, "Find/Replace", el("button", { "aria-label": GMP.closeText(), onclick: () => dlg.close() }, "✕")),
      el("div", {}, "Find:"), ui.find,
      check("fdo", "Replace with:", canReplace), ui.replace,
      check("fsel", "Search and replace in the selection only"),
      check("fregex", "Regular expression"),
      check("fcursor", "Search from the cursor"),
      // GMP 0.1.338: the status on a row of its own, the buttons wrap, and Close is Escape's visible twin
      ui.status,
      el("div", { class: "find-foot" }, ui.replaceAll, ui.replaceOne, ui.next, el("button", { onclick: () => dlg.close() }, "Close")),
    ];
    dlg = el("dialog", { class: "find", onkeydown: e => { if (e.key === "Escape") { e.preventDefault(); dlg.close(); } } }, el("div", { class: "find-body" }, rows));
    ui.doReplace = dlg.querySelector(".fdo"); ui.inSelection = dlg.querySelector(".fsel"); ui.regex = dlg.querySelector(".fregex"); ui.fromCursor = dlg.querySelector(".fcursor");
    ui.canReplace = canReplace;
    document.body.append(dlg);
  }

  function values() {
    return { find: ui.find.value, replace: ui.replace.value, regex: ui.regex.checked, fromCursor: ui.fromCursor.checked,
      doReplace: ui.doReplace.checked, inSelection: ui.inSelection.checked };
  }

  function fill() {
    ui.find.value = view.find; ui.replace.value = view.replace;
    ui.doReplace.checked = view.doReplace; ui.regex.checked = view.regex; ui.fromCursor.checked = view.fromCursor;
    ui.inSelection.checked = view.inSelection; ui.inSelection.disabled = !view.canInSelection;
    ui.status.textContent = view.status;
    ui.canReplace();
  }

  function show() {
    if (!dlg) build();
    fill();
    if (!dlg.open) dlg.show();
    ui.find.focus();
    ui.find.select();
  }

  // Ctrl+F and F3 run through app.js's menu-key dispatcher (not from inside a window, like GMP's main window bindings)
  menu("Menu_Edit", { text: "Cmd_FindReplace", run: () => run("open"), enabled: () => !!box() });
  menu("Menu_Edit", { text: "Cmd_ContinueSearch", run: () => run("continue"), enabled: () => !!box() });
})();
