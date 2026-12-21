// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// GMP's two small doku windows (served by Features/Reports.cs): InfoGjumpWindow, the information shown before the
// primer impulse jump is unlocked (Read & understood ticks before Unlock works; Close / ✕ / Escape leave the lock), and
// NotePreviewWindow, "Open as a help page" on a note tab: the note as a doku page in a modeless window that follows
// the note while it is typed (one preview window, re-pointed at the note whose button was pressed).
(() => {
  const { el, call, change, notice } = GMP;

  // The 🔒 on the jump field (DocumentViewModel.UnlockJumpAsync): the unlock goes to the server only after Unlock
  // GMP 0.1.348 (#219): a grayed jump (the case isn't straight-walled) asks GMP's "Use it for this load anyway?" first; Use
  // anyway saves gjumpAnyCase (POST unlock with anyCase), then the window below follows while the jump is still locked
  async function gjump(f) {
    if (f.unlockAsk) {
      const p = GMP.info()?.prompt || {};
      if (await GMP.ask(p.title || "GRTMultiPlatform", f.unlockAsk.text, [f.unlockAsk.yes, GMP.info()?.cancel || "Cancel"]) !== 0) return;
      try { await change("unlock", { key: f.key, anyCase: true }); } catch { return; }
      f = findField(GMP.state(), f.key);
      if (!f?.canUnlock || f.unlockAsk) return;   // a saved jump counts at once
    }
    let d;
    try { d = await call("GET", "api/info/gjump"); } catch (e) { return notice(e.message, "error"); }
    const box = el("input", { type: "checkbox" });
    const unlock = el("button", { class: "primary", disabled: true, onclick: () => { change("unlock", { key: f.key }); dlg.close(); } }, d.unlock);
    box.onchange = () => { unlock.disabled = !box.checked; };
    const body = el("div", { class: "rep-body" });
    body.innerHTML = d.html;
    const dlg = el("dialog", { class: "ask gjump", onclose: () => dlg.remove() },
      el("header", {}, el("strong", {}, d.title), el("button", { class: "flat", "aria-label": GMP.closeText(), onclick: () => dlg.close() }, "✕")),
      el("div", { class: "gjump-frame" }, body),
      el("div", { class: "buttons gjump-foot" },
        el("label", { class: "check" }, box, " ", d.understood),
        el("span", { class: "grow" }),
        unlock,
        el("button", { onclick: () => dlg.close() }, d.close)));
    document.body.append(dlg);
    dlg.showModal();
  }

  // the field of that key in a load state (the grids' rows), null when gone
  function findField(o, key) {
    if (!o || typeof o !== "object") return null;
    if (o.key === key && "canUnlock" in o) return o;
    for (const v of Object.values(o)) { const r = findField(v, key); if (r) return r; }
    return null;
  }

  // ---------- the note preview ----------
  let dlg = null, body = null, head = null;
  let shown = null;      // { tab, title, text } of the note the window shows
  let timer = 0;

  async function render() {
    if (!dlg?.open || !shown) return;
    const want = shown;
    let d;
    try { d = await call("POST", "api/doku-preview", { title: want.title, text: want.text }); } catch (e) { return notice(e.message, "error"); }
    if (shown !== want || !dlg.open) return;   // typed on meanwhile: the next render has the newer text
    head.textContent = d.title;
    body.innerHTML = d.html;
  }

  // the button on a note tab: open (or raise) the window on this note
  function open(tab, title, text) {
    if (!dlg) {
      head = el("strong", {}, "");
      body = el("div", { class: "rep-body preview-body" });
      dlg = el("dialog", { class: "preview", onkeydown: e => { if (e.key === "Escape") { e.preventDefault(); dlg.close(); } },
        onclose: () => { shown = null; } },
        el("header", {}, head, el("button", { class: "flat", "aria-label": GMP.closeText(), onclick: () => dlg.close() }, "✕")),
        body);
      document.body.append(dlg);
    }
    shown = { tab, title, text };
    if (!dlg.open) dlg.show();
    render();
  }

  // the note typed or redrawn: the window follows the note it shows (GMP's UpdatePreview), a little after the last key
  function follow(tab, title, text, now) {
    if (!dlg?.open || !shown || shown.tab !== tab) return;
    shown = { tab, title, text };
    clearTimeout(timer);
    if (now) render(); else timer = setTimeout(render, 250);
  }

  // the tab closed or another load picked: the window closes with its note
  GMP.onRender(s => {
    if (!dlg?.open || !shown) return;
    if (!s?.tabs?.list?.some(x => x.id === shown.tab)) dlg.close();
  });

  GMP.gjump = gjump;
  GMP.notePreview = { open, follow, showing: tab => !!dlg?.open && shown?.tab === tab };
})();
