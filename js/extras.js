// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// GMP's Extras menu: each entry opens a tool dialog served by Features/Extras.cs. Its place and keys are GMP's MenuModel
// entry of its text (app.js's buildMenus); the effective-bore-area calculator is assistants.js's.
(function () {
  const open = (name, needsLoad = false) => ({ run: () => GMP.tool.open(name), needsLoad });
  const items = [
    // GMP 0.1.295 (#195): with no load open the stand-alone window (Close only), so the item and the toolbar button stay enabled
    { text: "Cmd_GunDb", ...open("gun-db") },
    // GMP's database windows (Features/UserDb.cs): the list with the user database's New / Copy / Edit / Delete..
    { text: "Cmd_CaliberDb", run: () => GMP.tool.open("user-db", { table: "caliber", theme: GMP.theme() }) },
    { text: "Cmd_ProjectileDb", run: () => GMP.tool.open("user-db", { table: "projectile", theme: GMP.theme() }) },
    { text: "Cmd_PropellantDb", run: () => GMP.tool.open("user-db", { table: "propellant", theme: GMP.theme() }) },
    // #193: GMP's ToggleDbEditAsync = a check item; every switch-on asks GMP's password (GMP 0.1.292; the server checks
    // it), a wrong one or no database to edit is GMP's error, the switch-off GMP's "is off" box; the database windows
    // opened after it edit Gordon's side. The red bar under the toolbar's Turn off runs the same.
    // GMP 0.1.401 (#267): ticked with either password (DbEdit.KolbeOn); BNP1's Kolbe-only one gives GMP's
    // "Edit database (Kolbe powders only)…" text (DbEdit.MenuText)
    { text: "Cmd_DbEdit", textKey: () => GMP.info().dbEditKolbe ? "Cmd_DbEditKolbe" : null, check: () => !!GMP.info().dbEdit, run: toggleDbEdit },
    // GMP 0.1.329's BringBackAsync (Features/BringBack.cs): no load gate, the dialog's folder pick stands in for GMP's
    // folder dialog; the ticked rows come into this copy
    { text: "Cmd_BringBack", run: () => GMP.tool.open("bring-back", {}, { session: null }) },
    { text: "Cmd_UnitConverter", ...open("unit-converter") },
    { text: "Cmd_BurnRateChart", run: () => GMP.tool.open("burn-rate", { theme: GMP.theme() }) },   // the preset's colours
    { text: "Cmd_PowderSearch", ...open("powder-search", true) },
    { text: "Cmd_BlackPowder", ...open("black-powder") },
    { text: "Cmd_ShotGroups", ...open("shotgroups") },
    { text: "Cmd_Obt", ...open("obt", true) },
    { text: "Cmd_CartridgeDesigner", ...open("designer") },   // without a load: a new caliber (GMP's New)
    { text: "Cmd_BallisticCalculator", ...open("ballistic", true) },
    // Opened without the load's session: a fit can take a while and must not hold the load's gate. The open load
    // only lends its units and tells the window which powder to show first.
    { text: "Cmd_PowderCalibration", run: () => GMP.tool.open("powder-calibration", { load: GMP.state()?.id, theme: GMP.theme() }, { session: null }) },
  ];
  // GMP 0.1.392's Kolbe powders list (#259, Features/Bnp1Powders.cs), the Model panel's "Kolbe powders…" (app.js): no load
  // needed, under either model; no item in Extras since GMP 0.1.411 (#272)
  GMP.openBnp1Powders = () => GMP.tool.open("bnp1-powders", { load: GMP.state()?.id }, { session: null }).then(() => GMP.refresh?.());
  for (const item of items) GMP.menu("Menu_Extras", item);

  // GMP 0.1.420's ranked list in the burn rate chart (#276; Features/Extras.cs BurnRateTool): Up / Down move the selection as
  // in GMP's ListBox; a click is the svg row's own (data-pick)
  GMP.burnrate = (d, key, onSet) => {
    const list = d.querySelector(".brlist");
    if (!list) return;
    list.onkeydown = e => {
      if ((e.key !== "ArrowDown" && e.key !== "ArrowUp") || e.ctrlKey || e.metaKey || e.altKey) return;
      e.preventDefault(); e.stopPropagation();
      const rows = [...list.querySelectorAll("tr[data-pick]")], i = rows.findIndex(r => r.classList.contains("selected"));
      const j = Math.max(0, Math.min(rows.length - 1, i + (e.key === "ArrowDown" ? 1 : -1)));
      if (rows[j] && j !== i) onSet(key, { choice: +rows[j].dataset.pick });
    };
  };

  // Bring back changes…: of a picked folder only what GMP's BringBack reads goes up (BringBack.Reads, asked with the
  // relative paths: a GMP folder's UserData and Loads, all of a user folder, never Gordon's database, the recovery copies
  // or .bak / .bad / .tmp files); a folder with nothing to read sends only its name, so GMP's "No GMP data" answers.
  // app.js tool.run: the picked files in, [{ file, path }] out
  GMP.folderFilters = GMP.folderFilters || {};
  GMP.folderFilters["bring-back"] = async files => {
    const paths = files.map(f => f.webkitRelativePath || f.name);
    const { keep } = await GMP.call("POST", "api/bring-back/reads", { paths });
    // nothing to send: the folder's name alone (an empty file in it), so the server names it in GMP's message
    if (!keep.length) return [{ file: new File([], ".none"), path: (paths[0]?.split("/").find(Boolean) || "folder") + "/.none" }];
    return keep.map(i => ({ file: files[i], path: paths[i] }));
  };

  async function toggleDbEdit() {
    try {
      let r = await GMP.call("POST", "api/db-edit", {});
      let password;
      if (r.ask) {
        password = await GMP.editText(r.ask.title, "", false, { password: true, message: r.ask.text });
        if (password == null) return;
        r = await GMP.call("POST", "api/db-edit", { password });
      }
      // GMP 0.1.290: on Gordon's Reloading Tool's .db, GMP's question to make the plain copy in the user folder; Ok
      // writes it, turns the mode on and restarts like GMP (the page starts again). The password goes along again: the
      // server asks it for every switch-on. GMP 0.1.426: without any database the question is to start an empty one.
      if (r.makeCopy) {
        GMP.info().dbEdit = r.dbEdit;
        if (await GMP.ask(r.makeCopy.title, r.makeCopy.text, [r.makeCopy.ok, r.makeCopy.cancel]) !== 0) return;
        r = await GMP.call("POST", "api/db-edit", { password, copy: true });
      }
      if (r.error) GMP.notice(r.error, true);
      if (r.info) GMP.notice(r.info);   // GMP's DbEdit_Off / DbEdit_KolbeOn box
      Object.assign(GMP.info(), { dbEdit: r.dbEdit, dbEditFull: r.dbEditFull, dbEditKolbe: r.dbEditKolbe });
      showDbEditBar();
      if (r.restart) await GMP.restartPage();
    } catch (e) { GMP.failed(e); }
  }

  // GMP 0.1.292's DbEditBanner (MainWindow, bound to DbEdit.On): the red bar under the toolbar with its Turn off button;
  // GMP 0.1.402 (#268): bound to DbEdit.KolbeOn = either password (dbEdit), the text DbEdit.BannerText = the Kolbe mode
  // text while BNP1's Kolbe-only password is on (dbEditKolbe)
  function showDbEditBar() {
    const info = GMP.info(), bar = GMP.$("dbedit");
    if (!info || !bar) return;
    const on = !!info.dbEdit;
    if (bar.hidden === on) bar.hidden = !on;
    if (!on || !info.dbEditBar) return;
    const text = info.dbEditKolbe && info.dbEditBar.kolbe ? info.dbEditBar.kolbe : info.dbEditBar.text;
    if (GMP.$("dbedittext").textContent !== text) GMP.$("dbedittext").textContent = text;
    const off = GMP.$("dbeditoff");
    if (off.textContent !== info.dbEditBar.off) off.textContent = info.dbEditBar.off;
    off.onclick = toggleDbEdit;
  }
  GMP.onRender(showDbEditBar);
})();
