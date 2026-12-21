// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// View ▸ Choose the window arrangement at start-up: GMP's ArrangementWindow (GRT's LayoutChooseWin) when the page
// starts. A picture sets Expert mode (compact or expert), Skip / Escape / ✕ keeps it; "Don't show this again" turns
// the start-up window off (the View menu's check item turns it back on).
(function () {
  const { el, T, setExpert, setArrangementAtStartup } = GMP;
  let dlg, dontShow;

  const pane = (label, cls) => el("div", { class: "pane" + (cls ? " " + cls : "") }, label);
  function choice(title, pic, expert) {
    return el("button", { class: "choice", type: "button", onclick: () => { setExpert(expert); dlg.close(); } }, el("h3", {}, title), pic);
  }

  function build() {
    dontShow = el("input", { type: "checkbox" });
    const title = T("Arrangement_Title", "Preferred Arrangement"), results = T("Arrangement_Results", "Results & diagram");
    dlg = el("dialog", { class: "arrangement", "aria-label": title },
      el("div", { class: "arr" },
        el("header", {}, el("strong", {}, title), el("button", { "aria-label": GMP.closeText(), onclick: () => dlg.close() }, "✕")),
        el("div", { class: "text" }, T("Arrangement_Text", 'Choose the screen layout you like better. Later you can switch it in the menu "View", item "Expert mode".')),
        el("div", { class: "choices" },
          // one input list beside the results
          choice(T("Arrangement_Compact", "Compact"), el("div", { class: "pic compact" },
            pane(T("Arrangement_Inputs", "Main values")), pane(results)), false),
          // caliber over the cartridge drawing, projectile over propellant, then the results; the property panes are named
          // as in View ▸ Show property fields (GMP 0.1.422)
          choice(T("Arrangement_Expert", "Expert mode"), el("div", { class: "pic expert" },
            pane(results, "results"), pane(T("Panel_Caliber", "Cartridge Properties")), pane(T("Panel_Projectile", "Projectile Properties")),
            pane(T("Arrangement_Drawing", "Cartridge drawing")), pane(T("Panel_Propellant", "Propellant Properties"))), true)),
        el("footer", {},
          el("label", {}, dontShow, T("Arrangement_DontShow", "Don't show this again")),
          el("button", { class: "primary", onclick: () => dlg.close() }, T("Arrangement_Skip", "Skip")))));
    dlg.addEventListener("close", () => { if (dontShow.checked) setArrangementAtStartup(false); });
    document.body.append(dlg);
  }

  GMP.chooseArrangement = () => {
    if (!dlg) build();
    dontShow.checked = false;
    if (!dlg.open) dlg.showModal();
    dlg.querySelector("footer button").focus();
  };
})();
