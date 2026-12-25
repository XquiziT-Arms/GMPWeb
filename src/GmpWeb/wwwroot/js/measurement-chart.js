// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// The Measurement tab's Chart sub-tab as GMP's MeasurementChart: the server lays out and paints the picture
// (Features/MeasurementChart.cs); this file places it under GMP's mode / charge toggle row and does the pointer work:
// the info box of the charge under the pointer at the plot's top left (a click pins it; the hovered shot's value framed,
// with a dotted line to its marker), the readout in a charge's own view, wheel zoom
// (Shift: y only, Ctrl: x only), drag pan and the scroll arrows when zoomed, and the chart menu's two exports.
(() => {
  const { el, call, change, notice, popup } = GMP;
  const theme = () => document.documentElement.dataset.theme || (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
  const view = new Map();   // per tab id: zoom, pinned charge, last picture (view state, as GMP's; never saved)
  const of = id => { let v = view.get(id); if (!v) view.set(id, v = { zoom: { x: 1, y: 1, cx: .5, cy: .5 }, pinned: -1, data: null, key: "" }); return v; };
  const svgEl = (tag, attrs) => { const e = document.createElementNS("http://www.w3.org/2000/svg", tag); for (const [k, a] of Object.entries(attrs)) e.setAttribute(k, a); return e; };
  const f1 = x => x.toLocaleString(undefined, { minimumFractionDigits: 1, maximumFractionDigits: 1, useGrouping: false });

  // the tab page: GMP's WrapPanel of mode buttons, then one button per charge, and the chart filling the rest
  function build(t, d, s) {
    const v = of(t.id);
    const tog = (b, action) => el("button", { class: "mctog" + (b.selected ? " on" : ""), onclick: () => change("tab", { action, tab: t.id, item: b.value }, { recalc: false }) }, b.label);
    const row = el("div", { class: "mcrow" },
      el("span", { class: "modes" }, (d.modes || []).map(b => tog(b, "chartmode"))),
      el("span", { class: "charges" }, (d.charges || []).map(b => tog(b, "chartfocus"))));
    const box = el("div", { class: "mcbox", tabindex: "0" });
    const pic = el("div", { class: "pic" });
    const hl = el("div", { class: "info", hidden: true }), ro = el("div", { class: "readout", hidden: true });
    // GMP draws the pinned charge's box and then the hovered one's beside it; the dotted leaders go over both boxes
    hl.mate = el("div", { class: "info", hidden: true });
    hl.lead = svgEl("svg", { "aria-hidden": "true", style: "position:absolute;left:0;top:0;width:100%;height:100%;pointer-events:none;z-index:3;overflow:visible" });
    v.pt = null;
    box.append(pic, hl, hl.mate, hl.lead, ro);
    const wrap = el("div", { class: "mchart" }, row, box);
    wire(s, t, v, box, pic, hl, ro);   // the resize observer fires once the box is laid out: that is the first load
    return wrap;
  }

  let seq = 0;
  const size = box => { const w = Math.max(240, box.clientWidth), h = Math.round(Math.min(560, Math.max(260, w * 0.55))); return { w, h }; };
  const zq = z => `zx=${z.x}&zy=${z.y}&cx=${z.cx}&cy=${z.cy}`;

  // fetches the picture for the box's size and the tab's zoom; op is one of GMP's zoom actions applied first
  async function load(s, t, v, box, pic, hl, op) {
    if (!box.isConnected) return;
    const { w, h } = size(box);
    const key = `${w}x${h}:${theme()}${GMP.look()}:${zq(v.zoom)}:${op || ""}`;
    if (!op && key === v.key && v.data) paint(v, box, pic, hl);   // the last picture at once; the fresh one follows
    const my = ++seq;
    try {
      const d = await call("GET", `/api/s/${s.id}/tabs/${t.id}/chart?w=${w}&h=${h}&theme=${theme()}&text=${GMP.sizes().dia}&${zq(v.zoom)}${op || ""}`);
      if (my !== seq || !box.isConnected) return;
      v.zoom = { x: d.zoom.x, y: d.zoom.y, cx: d.zoom.cx, cy: d.zoom.cy };
      v.data = d; v.key = `${w}x${h}:${theme()}${GMP.look()}:${zq(v.zoom)}:`;
      paint(v, box, pic, hl);
    } catch (e) { if (my === seq) notice(e.message, true); }
  }

  function paint(v, box, pic, hl) {
    const d = v.data;
    pic.innerHTML = d.svg;
    box._mc = d;   // the picture's geometry, for a look from the console
    box.classList.toggle("zoomed", d.zoom.zoomed);
    if (v.pinned >= 0 && !d.clusters.some(c => c.charge === v.pinned)) v.pinned = -1;
    showInfo(v, box, pic, hl);
  }

  // GMP's info boxes (MeasurementChart.Render / InfoBox): the pinned charge's, then the hovered one's (the charge of the
  // marker under the pointer first) right of it; v.pt is the pointer on the picture, null when it is off the chart
  function showInfo(v, box, pic, hl) {
    const d = v.data, svg = pic.querySelector("svg");
    svg?.querySelector("g.mc-hl")?.remove();
    hl.lead.replaceChildren();
    hl.hidden = hl.mate.hidden = true;
    if (!svg || !d) return;
    const g = svgEl("g", { class: "mc-hl" });
    svg.append(g);
    const [px, py] = v.pt || [NaN, NaN];
    const over = v.pt ? markerAt(d, px, py) : null, hover = v.pt ? chargeAt(d, px, py) : -1;
    const pinned = v.pinned >= 0 ? infoBox(d, box, pic, g, hl.lead, hl, v.pinned, over, null, true) : null;
    if (hover >= 0 && hover !== v.pinned) infoBox(d, box, pic, g, hl.lead, hl.mate, hover, over, pinned, false);
  }

  // One charge's box: its markers outlined larger, the box at the plot's top left (right of `beside`, kept on the plot;
  // GMP's InfoBoxAt), the hovered marker's value framed with a dotted line to the marker, else (the box off the charge's
  // cluster) a dotted line from the box to the cluster, clipped to the plot. Returns the box, or null when none is drawn.
  // g: the marker outlines (in the picture, under the boxes); lead: the svg over the boxes for the leaders
  function infoBox(d, box, pic, g, lead, div, charge, over, beside, isPinned) {
    const cl = d.clusters.find(c => c.charge === charge), info = d.info.find(i => i.charge === charge);
    if (!cl || !info || !info.rows) return null;
    const s = 10;
    for (const m of d.markers.filter(m => m.charge === charge))
      g.append(svgEl("rect", { x: m.x - s / 2, y: m.y - s / 2, width: s, height: s, fill: "none", stroke: m.pressure ? d.colours.pressure : d.colours.velocity, "stroke-width": "1.5" }));
    const [ink, vel, red] = [d.colours.ink, d.colours.velocity, d.colours.pressure];
    let framed = null;
    // row 0 is the header; column 1 velocity, 2 pressure
    const cell = (c, r, i) => {
      if (!over || over.charge !== charge || r !== over.shot + 1 || i !== (over.pressure ? 2 : 1)) return c;
      return framed = el("span", { style: `outline:1px solid ${ink};outline-offset:1px` }, c);
    };
    div.replaceChildren(el("div", { class: "title", style: `color:${ink}` }, info.title),
      el("table", {}, info.rows.map((row, r) => el("tr", {}, row.map((c, i) => el("td", { style: `color:${i === 2 ? red : i === 1 ? vel : ink}` }, cell(c, r, i)))))));
    div.style.background = d.colours.boxBack; div.style.borderColor = d.colours.boxBorder;
    div.classList.toggle("pinned", isPinned);
    div.hidden = false;
    const w = div.offsetWidth, h = div.offsetHeight, W = box.clientWidth, H = box.clientHeight, p = d.plot;
    const x0 = beside ? Math.min(beside.x + beside.w + 8, p.x + p.w - w) : p.x + 8;
    const x = Math.min(Math.max(x0, 0), Math.max(0, W - w)), y = Math.min(Math.max(p.y + 8, 0), Math.max(0, H - h));
    div.style.left = x + "px"; div.style.top = y + "px";
    const at = { x, y, w, h };
    const line = (parent, a, b) => parent.append(svgEl("line", { x1: a.x, y1: a.y, x2: b.x, y2: b.y, stroke: ink, "stroke-width": "1", "stroke-dasharray": "1 2" }));
    if (framed) {
      const pr = pic.getBoundingClientRect(), fr = framed.getBoundingClientRect();
      const f = { x: fr.left - pr.left - 2, y: fr.top - pr.top - 2, w: fr.width + 4, h: fr.height + 4 };   // the outline, offset 1 px
      line(lead, nearest(f, over), over);
    } else if (!meets(at, cl.box)) {
      const to = nearest(cl.box, nearest(at, { x: cl.box.x + cl.box.w / 2, y: cl.box.y + cl.box.h / 2 }));
      // a nested svg over the plot clips the line to it, as GMP's PushClip(l.Plot)
      const clip = svgEl("svg", { x: p.x, y: p.y, width: p.w, height: p.h, viewBox: `${p.x} ${p.y} ${p.w} ${p.h}`, overflow: "hidden" });
      line(clip, nearest(at, to), to);
      lead.append(clip);
    }
    return at;
  }

  const nearest = (r, q) => ({ x: Math.min(Math.max(q.x, r.x), r.x + r.w), y: Math.min(Math.max(q.y, r.y), r.y + r.h) });
  const meets = (a, b) => a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;

  // the charge whose cluster is under the pointer, the one centred nearest when they overlap (GMP's ClusterAt)
  const inside = (b, x, y) => x >= b.x && x < b.x + b.w && y >= b.y && y < b.y + b.h;
  const clusterAt = (d, x, y) => !inside(d.plot, x, y) ? -1 :
    (d.clusters.filter(c => inside(c.box, x, y)).sort((a, b) => Math.abs(a.box.x + a.box.w / 2 - x) - Math.abs(b.box.x + b.box.w / 2 - x))[0]?.charge ?? -1);
  // GMP's MarkerAt: the nearest marker on the plot within reach of the pointer, across and down; null when none
  const markerAt = (d, x, y) => !inside(d.plot, x, y) ? null :
    (d.markers.filter(m => inside(d.plot, m.x, m.y) && Math.abs(m.x - x) <= d.reach && Math.abs(m.y - y) <= d.reach)
      .sort((a, b) => (a.x - x) ** 2 + (a.y - y) ** 2 - ((b.x - x) ** 2 + (b.y - y) ** 2))[0] ?? null);
  // GMP's ChargeAt: the marker's charge first, where charges crowd the nearest cluster may be another's
  const chargeAt = (d, x, y) => markerAt(d, x, y)?.charge ?? clusterAt(d, x, y);
  const arrowAt = (d, x, y) => d.arrows.find(a => inside(a.box, x, y))?.side ?? null;

  // GMP's pointer readout in a charge's view: 24 px right of and 12 px below the pointer, flipped to stay on the plot
  function readout(v, box, ro, x, y) {
    const d = v.data;
    ro.hidden = true;
    if (!d || !d.isShotView || d.isEmpty || !inside(d.plot, x, y) || arrowAt(d, x, y)) return;
    const un = (a, at, from, to) => a.min + (at - from) / (to - from) * (a.max - a.min);
    const p = d.plot, shot = un(d.x, x, p.x, p.x + p.w);
    const lines = [el("div", { style: `color:${d.colours.ink}` }, `${d.shotLabel} ${f1(shot)}`)];
    if (d.v) lines.push(el("div", { style: `color:${d.colours.velocity}` }, `${f1(un(d.v, y, p.y + p.h, p.y))} ${d.vSymbol}`));
    if (d.p) lines.push(el("div", { style: `color:${d.colours.pressure}` }, `${f1(un(d.p, y, p.y + p.h, p.y))} ${d.pSymbol}`));
    ro.replaceChildren(...lines);
    ro.style.background = d.colours.boxBack; ro.style.borderColor = d.colours.boxBorder;
    ro.hidden = false;
    const w = ro.offsetWidth, h = ro.offsetHeight;
    const rx = x + 24 + w > p.x + p.w ? x - 24 - w : x + 24, ry = y + 12 + h > p.y + p.h ? y - 12 - h : y + 12;
    ro.style.left = rx + "px"; ro.style.top = ry + "px";
  }

  function wire(s, t, v, box, pic, hl, ro) {
    const at = e => { const r = pic.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
    let hover = -1, marker = null, drag = null, moved = false;
    box.addEventListener("pointermove", e => {
      if (!v.data) return;
      const [x, y] = at(e);
      if (drag) {
        const dx = x - drag.x, dy = y - drag.y;
        if (Math.abs(dx) + Math.abs(dy) >= 2) { moved = true; drag = { x, y }; load(s, t, v, box, pic, hl, `&op=pan&dx=${dx}&dy=${dy}`); }
        return;
      }
      const c = chargeAt(v.data, x, y), m = markerAt(v.data, x, y);
      box.style.cursor = arrowAt(v.data, x, y) ? "pointer" : c >= 0 ? "pointer" : v.data.zoom.zoomed ? "grab" : "";
      v.pt = [x, y];
      // redraw the boxes only for a new hovered charge or marker (GMP repaints the same way)
      if (c !== hover || m !== marker) { hover = c; marker = m; showInfo(v, box, pic, hl); }
      readout(v, box, ro, x, y);
    });
    box.addEventListener("pointerleave", () => { hover = -1; marker = null; v.pt = null; ro.hidden = true; showInfo(v, box, pic, hl); });
    // GMP's held arrow (MeasurementChart.OnPointerPressed): one step at once, a repeat after 333 ms, then every 83 ms until the
    // pointer is released or the capture is lost; one request in flight, a tick while it runs is skipped
    let repeat = null, scrolling = false;
    const stopRepeat = () => { if (repeat) { clearTimeout(repeat); repeat = null; } };
    const scroll = async side => {
      if (scrolling) return;
      scrolling = true;
      try { await load(s, t, v, box, pic, hl, `&op=scroll&side=${side}`); } finally { scrolling = false; }
    };
    box.addEventListener("pointerdown", e => {
      if (e.button !== 0 || !v.data) return;
      const [x, y] = at(e);
      const side = arrowAt(v.data, x, y);
      if (side) {
        stopRepeat();
        scroll(side);
        const tick = () => { scroll(side); repeat = setTimeout(tick, 83); };
        repeat = setTimeout(tick, 333);
        box.setPointerCapture(e.pointerId);
        return;
      }
      if (v.data.zoom.zoomed && inside(v.data.plot, x, y)) { drag = { x, y }; moved = false; box.setPointerCapture(e.pointerId); }
    });
    box.addEventListener("pointercancel", stopRepeat);
    box.addEventListener("lostpointercapture", stopRepeat);
    box.addEventListener("pointerup", e => {
      if (e.button !== 0 || !v.data) return;
      const held = repeat != null; stopRepeat();
      const was = drag; drag = null;
      if (was && moved) return;
      const [x, y] = at(e);
      if (held || arrowAt(v.data, x, y)) return;   // the press already stepped
      // a click pins the charge's info box; a click elsewhere (or on it again) unpins
      const c = chargeAt(v.data, x, y);
      v.pinned = c >= 0 && c !== v.pinned ? c : -1;
      v.pt = [x, y];
      showInfo(v, box, pic, hl);
    });
    box.addEventListener("wheel", e => {
      if (!v.data || v.data.isEmpty) return;
      e.preventDefault();
      const steps = e.deltaY < 0 ? 1 : -1, axis = e.shiftKey ? "y" : e.ctrlKey ? "x" : "xy";
      load(s, t, v, box, pic, hl, `&op=wheel&steps=${steps}&axis=${axis}`);
    }, { passive: false });
    box.addEventListener("contextmenu", e => {
      e.preventDefault(); e.stopPropagation();
      popup(e.clientX, e.clientY, [
        { label: "Export chart data (JSON)…", run: () => { const { w, h } = size(box); location.assign(`/api/s/${s.id}/tabs/${t.id}/chart/data?w=${w}&h=${h}&${zq(v.zoom)}`); } },
        { label: "Export chart picture…", run: () => savePicture(v, pic) },
      ]);
    });
    let width = 0;   // the picture's height follows its width: only a new width redraws
    new ResizeObserver(() => { if (box.isConnected && box.clientWidth !== width) { width = box.clientWidth; load(s, t, v, box, pic, hl); } }).observe(box);
    box.addEventListener("themechange", () => load(s, t, v, box, pic, hl));
  }

  // GMP's picture export: the chart as drawn, without the info box, as a PNG at twice the screen scale
  function savePicture(v, pic) {
    const src = pic.querySelector("svg");
    if (!src || !v.data) return;
    const copy = src.cloneNode(true);
    copy.querySelector("g.mc-hl")?.remove();
    const r = src.getBoundingClientRect();
    copy.setAttribute("width", Math.round(r.width)); copy.setAttribute("height", Math.round(r.height));
    GMP.rasterize(copy, 2).then(dataUrl => {
      const link = el("a", { href: dataUrl, download: `${v.data.fileName}.png` });
      document.body.append(link); link.click(); link.remove();
    }, () => notice("The chart could not be drawn as an image.", true));
  }

  // redraw when the theme flips: the preset's colours go with the request
  new MutationObserver(() => { for (const b of document.querySelectorAll(".mcbox")) b.dispatchEvent(new Event("themechange")); }).observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
  matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => { for (const b of document.querySelectorAll(".mcbox")) b.dispatchEvent(new Event("themechange")); });

  GMP.measurementChart = build;
})();
