// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// The Measurement tab's Chart sub-tab as GMP's MeasurementChart: the server lays out and paints the picture
// (Features/MeasurementChart.cs); this file places it under GMP's mode / charge toggle row and does the pointer work:
// the info box of the charge under the pointer (a click pins it), the readout in a charge's own view, wheel zoom
// (Shift: y only, Ctrl: x only), drag pan and the scroll arrows when zoomed, and the chart menu's two exports.
(() => {
  const { el, call, change, notice, popup } = GMP;
  const theme = () => document.documentElement.dataset.theme || (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
  const view = new Map();   // per tab id: zoom, pinned charge, last picture (view state, as GMP's; never saved)
  const of = id => { let v = view.get(id); if (!v) view.set(id, v = { zoom: { x: 1, y: 1, cx: .5, cy: .5 }, pinned: -1, data: null, key: "" }); return v; };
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
    box.append(pic, hl, ro);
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
    showInfo(v, box, pic, hl, v.pinned, v.pinned);
  }

  // GMP's info box: the charge's markers outlined larger, the box right of the cluster (left when it does not fit)
  function showInfo(v, box, pic, hl, charge, pinned) {
    const d = v.data, svg = pic.querySelector("svg");
    svg?.querySelector("g.mc-hl")?.remove();
    hl.hidden = true;
    const cl = d?.clusters.find(c => c.charge === charge), info = d?.info.find(i => i.charge === charge);
    if (!svg || !cl || !info || !info.rows) return;
    const g = document.createElementNS("http://www.w3.org/2000/svg", "g");
    g.setAttribute("class", "mc-hl");
    const s = 10;
    for (const m of d.markers.filter(m => m.charge === charge)) {
      const r = document.createElementNS("http://www.w3.org/2000/svg", "rect");
      r.setAttribute("x", m.x - s / 2); r.setAttribute("y", m.y - s / 2); r.setAttribute("width", s); r.setAttribute("height", s);
      r.setAttribute("fill", "none"); r.setAttribute("stroke", m.pressure ? d.colours.pressure : d.colours.velocity); r.setAttribute("stroke-width", "1.5");
      g.append(r);
    }
    svg.append(g);
    const [ink, vel, red] = [d.colours.ink, d.colours.velocity, d.colours.pressure];
    hl.replaceChildren(el("div", { class: "title", style: `color:${ink}` }, info.title),
      el("table", {}, info.rows.map(r => el("tr", {}, r.map((c, i) => el("td", { style: `color:${i === 2 ? red : i === 1 ? vel : ink}` }, c))))));
    hl.style.background = d.colours.boxBack; hl.style.borderColor = d.colours.boxBorder;
    hl.classList.toggle("pinned", pinned >= 0 && pinned === charge);
    hl.hidden = false;
    const w = hl.offsetWidth, h = hl.offsetHeight, W = box.clientWidth, H = box.clientHeight;
    let x = cl.box.x + cl.box.w + 8;
    if (x + w > W) x = Math.max(0, cl.box.x - 8 - w);
    const y = Math.min(Math.max(cl.box.y, 0), Math.max(0, H - h));
    hl.style.left = x + "px"; hl.style.top = y + "px";
  }

  // the charge whose cluster is under the pointer, the one centred nearest when they overlap (GMP's ClusterAt)
  const inside = (b, x, y) => x >= b.x && x < b.x + b.w && y >= b.y && y < b.y + b.h;
  const clusterAt = (d, x, y) => !inside(d.plot, x, y) ? -1 :
    (d.clusters.filter(c => inside(c.box, x, y)).sort((a, b) => Math.abs(a.box.x + a.box.w / 2 - x) - Math.abs(b.box.x + b.box.w / 2 - x))[0]?.charge ?? -1);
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
    let hover = -1, drag = null, moved = false;
    box.addEventListener("pointermove", e => {
      if (!v.data) return;
      const [x, y] = at(e);
      if (drag) {
        const dx = x - drag.x, dy = y - drag.y;
        if (Math.abs(dx) + Math.abs(dy) >= 2) { moved = true; drag = { x, y }; load(s, t, v, box, pic, hl, `&op=pan&dx=${dx}&dy=${dy}`); }
        return;
      }
      const c = clusterAt(v.data, x, y);
      box.style.cursor = arrowAt(v.data, x, y) ? "pointer" : c >= 0 ? "pointer" : v.data.zoom.zoomed ? "grab" : "";
      if (c !== hover) { hover = c; showInfo(v, box, pic, hl, hover >= 0 ? hover : v.pinned, v.pinned); }
      readout(v, box, ro, x, y);
    });
    box.addEventListener("pointerleave", () => { hover = -1; ro.hidden = true; showInfo(v, box, pic, hl, v.pinned, v.pinned); });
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
      const c = clusterAt(v.data, x, y);
      v.pinned = c >= 0 && c !== v.pinned ? c : -1;
      showInfo(v, box, pic, hl, c >= 0 ? c : v.pinned, v.pinned);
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
