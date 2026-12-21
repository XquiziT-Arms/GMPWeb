// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// Black powder graphs (Features/BlackPowderGraphs.cs, GMP's BlackPowderGraphsWindow): the pointer on any of the three
// graphs picks the run's step nearest its x (BlackPowderGraphs.Nearest) and shows that step on all three, crosshairs at
// alpha 0.6, with GMP's readout line "t = … ms   x = …   v = …   p = …" under them; off the run they hide.
(() => {
  // the step nearest x on an ascending axis; -1 off the run
  const nearest = (axis, x) => {
    if (!axis.length || x < axis[0] || x > axis[axis.length - 1]) return -1;
    let lo = 0, hi = axis.length - 1;
    while (hi - lo > 1) { const m = (lo + hi) >> 1; if (axis[m] <= x) lo = m; else hi = m; }
    if (axis[lo] === x) return lo;
    return x - axis[lo] <= axis[hi] - x ? lo : hi;
  };
  const trim = (v, d) => String(+v.toFixed(d));   // .NET "0.###" / "0.##"

  GMP.bpgraphs = d => {
    const svg = d.querySelector("svg.bpgraphs[data-bp]");
    if (!svg) return;
    const run = JSON.parse(svg.dataset.bp || "null"), out = d.querySelector(".bpreadout");
    if (!run) return;
    const cross = [...svg.querySelectorAll("g.bpcross")];
    const [W, H] = svg.getAttribute("viewBox").split(" ").slice(2).map(Number);
    const at = i => [[run.t[i], run.p[i]], [run.x[i], run.p[i]], [run.x[i], run.v[i]]];
    const show = i => {
      cross.forEach((g, k) => {
        g.setAttribute("visibility", i < 0 ? "hidden" : "visible");
        if (i < 0) return;
        const [l, t, w, h, xMax, yMax] = run.plots[k], [x, y] = at(i)[k];
        const px = l + x / xMax * w, py = t + h - y / yMax * h;
        const [hl, vl] = g.querySelectorAll("line");
        hl.setAttribute("y1", py); hl.setAttribute("y2", py);
        vl.setAttribute("x1", px); vl.setAttribute("x2", px);
      });
      out.textContent = i < 0 ? "" : [`t = ${trim(run.t[i], 3)} ms`, `x = ${trim(run.x[i], 2)} ${run.u.x}`,
        `v = ${run.v[i].toFixed(1)} ${run.u.v}`, `p = ${run.p[i].toFixed(0)} ${run.u.p}`].join("   ");
    };
    svg.addEventListener("pointermove", e => {
      const r = svg.getBoundingClientRect();
      const sx = (e.clientX - r.left) * W / r.width, sy = (e.clientY - r.top) * H / r.height;
      const k = Math.min(2, Math.max(0, Math.floor(sy / (H / 3))));
      const [l, , w, , xMax] = run.plots[k];
      show(nearest(k === 0 ? run.t : run.x, (sx - l) / w * xMax));
    });
    svg.addEventListener("pointerleave", () => show(-1));
  };
})();
