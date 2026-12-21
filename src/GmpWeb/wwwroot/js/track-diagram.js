// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// The Measurement tab's LabRadar tracking diagram as GMP's TrackDiagram control: the server lays out and paints the
// picture (Features/TrackDiagram.cs) 300 px tall across the table, one curve per shot with the expanded shot highlighted;
// this file does GMP's pointer work: the tracking point nearest the pointer over every shot highlights its shot (drawn
// last and thicker, with its distance labels), a dashed line and a dot mark the point and GRT's mousetip box shows its
// time, velocity and distance. The picture follows the table's width, the theme and the diagram text size.
(() => {
  const { el, call, notice } = GMP;
  const theme = () => document.documentElement.dataset.theme || (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
  const NS = "http://www.w3.org/2000/svg";
  const sv = (tag, attrs) => { const n = document.createElementNS(NS, tag); for (const [k, v] of Object.entries(attrs)) n.setAttribute(k, v); return n; };

  // A box that loads the picture at its size: url(w, h) names the server's picture; the box is height px tall (the
  // Measurement tab's row: 300 like GMP's, a report picture with an asked height) or keeps an aspect ratio (the report's
  // picture: GMP's native 1920 × 921.6). The size is set here, not in the resize callback, so the observer only reads.
  GMP.trackDiagram = ({ url, height, aspect }) => {
    const box = el("div", { class: "tdbox", style: height ? `height:${height}px` : `aspect-ratio:${aspect}` });
    let seq = 0, width = 0, data = null;
    const load = async () => {
      if (!box.isConnected) return;
      const w = Math.max(200, box.clientWidth), h = Math.max(80, Math.round(box.clientHeight));
      const my = ++seq;
      try {
        const d = await call("GET", url(w, h) + `&theme=${theme()}&text=${GMP.sizes().dia}`);
        if (my !== seq || !box.isConnected) return;
        data = d;
        box.innerHTML = d.svg;
        box._td = d;
      } catch (e) { if (my === seq) notice(e.message, true); }
    };
    new ResizeObserver(() => { if (box.isConnected && box.clientWidth !== width) { width = box.clientWidth; load(); } }).observe(box);
    box.addEventListener("themechange", load);

    // GMP's Hover: the nearest point by screen distance inside the plot, over every shot
    const nearest = (x, y) => {
      const p = data.plot;
      if (x < p.x || x > p.x + p.w || y < p.y || y > p.y + p.h) return null;
      let best = null, bd = Infinity;
      for (const sh of data.shots)
        sh.points.forEach(([px, py], i) => { const d = (px - x) ** 2 + (py - y) ** 2; if (d < bd) { bd = d; best = { shot: sh.shot, point: i, x: px, y: py, tips: sh.tips[i] }; } });
      return best;
    };
    let hover = null;
    const show = hit => {
      const svg = box.querySelector("svg");
      if (!svg || !data) return;
      const same = hit ? hover && hover.shot === hit.shot && hover.point === hit.point : !hover;
      if (same) return;
      hover = hit;
      const hl = hit ? hit.shot : data.highlight;
      const curves = svg.querySelector("g.curves");
      for (const pl of curves.querySelectorAll("polyline.cv")) pl.setAttribute("stroke-width", +pl.dataset.shot === hl ? "3" : "1.25");
      const top = curves.querySelector(`polyline.cv[data-shot="${hl}"]`);
      if (top) curves.append(top);   // the highlighted shot is drawn last
      for (const g of svg.querySelectorAll("g.dl")) g.setAttribute("visibility", +g.dataset.shot === hl ? "visible" : "hidden");
      const hg = svg.querySelector("g.hover");
      hg.replaceChildren();
      if (!hit) return;
      const p = data.plot, fs = data.fontSize, lh = data.lineHeight;
      hg.append(sv("line", { x1: hit.x, y1: p.y, x2: hit.x, y2: p.y + p.h, stroke: data.curve, "stroke-dasharray": "2 2" }));
      hg.append(sv("circle", { cx: hit.x, cy: hit.y, r: 4, fill: data.colours[hit.shot % data.colours.length], stroke: data.frame }));
      // GRT's mousetip box: at (left + 18, top + 18), the widest line + 16 wide, three lines + 16 high
      const bw = Math.max(...hit.tips.map(l => 0.6 * fs * l.length)) + 16, bh = 3 * lh + 16;
      hg.append(sv("rect", { x: p.x + 18, y: p.y + 18, width: bw, height: bh, fill: data.tipBg, stroke: data.tipBorder }));
      hit.tips.forEach((l, i) => { const tx = sv("text", { x: p.x + 26, y: p.y + 26 + i * lh, fill: data.tipText, "dominant-baseline": "text-before-edge" }); tx.textContent = l; hg.append(tx); });
    };
    box.addEventListener("pointermove", e => {
      const svg = box.querySelector("svg");
      if (!svg || !data || data.isEmpty) return;
      const b = svg.getBoundingClientRect(), k = svg.viewBox.baseVal.width / b.width;
      show(nearest((e.clientX - b.left) * k, (e.clientY - b.top) * k));
    });
    box.addEventListener("pointerleave", () => show(null));
    return box;
  };

  // the Measurement tab's Diagram row (drawing.js) and the report's picture holders (reports.js)
  GMP.trackRow = (s, t, r) => GMP.trackDiagram({ url: (w, h) => `/api/s/${s.id}/tabs/${t.id}/track?row=${r.i}&w=${w}&h=${h}`, height: 300 });
  GMP.trackHolder = (s, holder) => {
    const { tab, group, shot, height } = holder.dataset;
    holder.replaceChildren(GMP.trackDiagram({ url: (w, h) => `/api/s/${s.id}/track-picture?tab=${tab}&group=${group}&shot=${shot}&w=${w}&h=${h}`,
      height: height ? +height : 0, aspect: 1920 / 921.6 }));
  };

  // redraw when the theme flips: the preset's colours go with the request
  const flip = () => { for (const b of document.querySelectorAll(".tdbox")) b.dispatchEvent(new Event("themechange")); };
  new MutationObserver(flip).observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
  matchMedia("(prefers-color-scheme: dark)").addEventListener("change", flip);
})();
