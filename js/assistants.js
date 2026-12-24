// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// The ★ assistants, ⓘ info windows and ✎ editors on the load's fields (Features/Assistants.cs): each is a tool
// dialog the page draws from the server's description. The gas-leakage row's ★ is wired in app.js (row.tool).
(function () {
  const assist = {
    "propellant.mc": "powder-mass",
    "caliber.ps": "initial-pressure",   // GMP 1.1.22 (#11): the Initial pressure row is the load's own caliber ps, as in GRT
    "projectile.gTailType": "tail",
    "propellant.laddermc": "ladder-steps",
    "caliber.Aeff": "aeff",
    "propellant.pt": "pt",
    "propellant.pcd": "pcd",   // GMP 0.1.326: the Bulk density (Pcd) assistant
  };
  const info = { "projectile.gfriction": "info-friction", "projectile.gUBCS": "info-material" };
  const edit = { "projectile.gUBCS": "ubcs" };
  const open = (map, f) => map[f.key] ? GMP.tool.open(map[f.key], { key: f.key }) : GMP.notice(`No assistant for ${f.label} yet.`);
  GMP.assist = f => open(assist, f);
  GMP.infoWindow = f => open(info, f);
  GMP.editField = f => open(edit, f);
  GMP.menu("Menu_LoadData", { text: "Cmd_GasLeakageEdit", run: () => GMP.tool.open("leakage"), needsLoad: true });
  GMP.menu("Menu_Extras", { text: "Cmd_AeffCalculator", run: () => GMP.tool.open("aeff"), needsLoad: true });
})();
