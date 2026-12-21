// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// View ▸ Size of text and toolbar..: GMP's TextSizeWindow on the page's own size factors. Three fields in percent;
// Apply and OK hand them to GMP's TextSizeViewModel (POST /api/text-size: its Val, its clamp to ViewSizes' range, its
// percent), write its fields back and apply its factors; Cancel closes and keeps what Apply already applied.
(function () {
  const { el, call, failed, sizes, setSizes } = GMP;
  let dlg, fields;

  // GMP's Format(x * 100, "#") for the dialog's first look (the factors are already in range)
  const percent = f => String(Math.round(f * 100));

  function show(s) { for (const k in fields) fields[k].value = percent(s[k]); }
  async function apply() {
    let r;
    try { r = await call("POST", "/api/text-size", { gui: fields.gui.value, dia: fields.dia.value, tb: fields.tb.value }); }
    catch (e) { failed(e); return false; }
    setSizes(r);
    for (const k in fields) fields[k].value = r.fields[k];
    return true;
  }
  async function ok() { if (await apply()) dlg.close(); }

  function keys(e) {
    if (e.key === "Enter" && e.target.tagName === "INPUT") { e.preventDefault(); ok(); }
  }

  function build() {
    const input = () => el("input", { type: "text", spellcheck: "false", inputmode: "decimal" });
    fields = { gui: input(), dia: input(), tb: input() };
    const row = (label, box) => el("div", { class: "trow" }, el("span", { class: "label" }, label), box, el("span", { class: "unit" }, "%"));
    dlg = el("dialog", { class: "tool textsize", onkeydown: keys },
      el("div", { class: "tbody" },
        el("header", {}, el("strong", {}, "Size of text and toolbar"), el("button", { "aria-label": GMP.closeText(), onclick: () => dlg.close() }, "✕")),
        el("div", { class: "trows" },
          row("GUI Text Size", fields.gui),
          row("Diagram Text Size", fields.dia),
          row("Toolbar size", fields.tb)),
        el("footer", {},
          el("button", { onclick: apply }, "Apply"),
          el("button", { onclick: () => dlg.close() }, "Cancel"),
          el("button", { class: "primary", onclick: ok }, "OK"))));
    document.body.append(dlg);
  }

  GMP.textSize = () => {
    if (!dlg) build();
    show(sizes());
    if (!dlg.open) dlg.showModal();
    fields.gui.focus();
    fields.gui.select();
  };
})();
