// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// GMP's results pane around the chart: the propellant mini-chart beside the summary (DiagramHeaderView), the pane's
// context menu (ResultsMenu: result values, units, trace overlays, report, chart image) and the trace file browse.
(() => {
  const { $, el, call, change, notice, popup, onRender, menu, tool } = GMP;
  const state = GMP.state;
  const theme = () => document.documentElement.dataset.theme || (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");

  // ---------- View ▸ Propellant graph (on by default, as in GMP; kept by the server like GMP's session) ----------
  const graphOn = () => GMP.info().view?.propellantGraph ?? true;
  menu("Menu_View", { text: "Cmd_PropellantGraph", run: () => GMP.setView({ propellantGraph: !graphOn() }).then(place), check: graphOn });

  // ChartBesidePanel: the summary measured at full width gives the height; the chart is square-ish at the right
  // edge, at most 95 % of that height wide and at most half the band; the summary keeps the rest.
  const img = $("pchart"), band = $("rhead"), text = band.querySelector(".rtext");
  let last = "";
  function place() {
    const s = state();
    img.hidden = true;
    if (!s || !graphOn() || s.results.error) { last = ""; return; }
    const h = Math.round(text.offsetHeight), w = Math.floor(Math.min(0.95 * h, band.clientWidth / 2));
    if (w < 40 || h < 40) return;
    img.width = w; img.height = h; img.hidden = false;
    // px: a zoomed-out page has under one screen pixel per CSS pixel, where the frame widens to stay visible
    const px = Math.min(1, devicePixelRatio || 1).toFixed(2);
    const src = `api/s/${s.id}/propellant?w=${w}&h=${h}&theme=${theme()}&look=${GMP.look()}&px=${px}&t=${s.results.stale ? 0 : 1}`;
    // the layout only depends on the propellant and the size; a redraw with the same picture is skipped
    const key = src + "|" + JSON.stringify(s.grids.propellant.map(r => r.text)) + "|" + s.bnp1;
    if (key === last) return;
    last = key;
    img.src = src;
  }
  onRender(place);
  // place() resizes the band itself (the picture follows the text's height), so it runs on the next frame, outside the
  // observer's delivery: a change in the same delivery is the browser's "ResizeObserver loop" warning
  new ResizeObserver(() => requestAnimationFrame(() => { if (!img.hidden || graphOn()) place(); })).observe(band);
  new MutationObserver(() => { last = ""; place(); }).observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });

  // ---------- Overlay … (temporary) ▸ Browse..: a trace file from this computer ----------
  const file = el("input", { type: "file", accept: ".ptc,.grtrace,.txt,.csv", hidden: true, onchange: async () => {
    const f = file.files[0], s = state();
    file.value = "";
    if (!f || !s) return;
    const fd = new FormData();
    fd.append("file", f, f.name);
    try { GMP.openWith(call("POST", `api/s/${s.id}/trace/upload`, fd)); } catch (e) { notice(e.message, true); }
  } });
  document.body.append(file);

  // ---------- Save the results chart as an image.. (GMP's ExportDiagramViewModel + DiagramPicture) ----------
  // The window is a tool dialog (Features/Exports.cs) that answers with the choice; the picture is drawn here from the
  // page's own chart at the chosen pixel size: Complete = the header band (headline, summary, propellant chart) over the
  // diagram like DiagramHeaderView, DiagramOnly = the diagram under GMP's model label row, PropellantOnly = the server's
  // propellant chart. The style's light / dark = the page's theme, switched while the copies take their styles.
  async function exportDiagram() {
    const s = state();
    if (!s) return;
    const data = await tool.open("exportdiagram", { theme: theme() });
    if (!data) return;
    try { await renderDiagram(s, JSON.parse(data)); }
    catch (e) { notice(e.message || "The chart could not be drawn as an image.", true); }
  }
  GMP.exportDiagram = exportDiagram;

  const NS = "http://www.w3.org/2000/svg";
  const inner = svg => svg.replace(/^[\s\S]*?<svg[^>]*>/, "").replace(/<\/svg>\s*$/, "");
  const STYLE = ["color", "background-color", "fill", "stroke", "stroke-width", "stroke-dasharray", "opacity", "font-family", "font-size",
    "font-weight", "font-style", "line-height", "text-anchor", "dominant-baseline", "display", "visibility", "grid-template-columns", "gap",
    "justify-content", "align-items", "flex-grow", "flex-shrink", "flex-basis", "flex-wrap", "flex-direction", "margin-top", "margin-right",
    "margin-bottom", "margin-left", "padding-top", "padding-right", "padding-bottom", "padding-left", "border-top", "border-right",
    "border-bottom", "border-left", "white-space", "overflow", "text-overflow", "min-width", "width", "height", "text-align", "box-sizing",
    "text-decoration", "font-variant-numeric"];
  // a copy of a page element with the computed styles of it and its children written inline: drawn as an image, outside
  // the page's stylesheet, the copy keeps its look
  function frozen(node) {
    const copy = node.cloneNode(true);
    const a = [node, ...node.querySelectorAll("*")], b = [copy, ...copy.querySelectorAll("*")];
    a.forEach((e, i) => { const cs = getComputedStyle(e); for (const k of STYLE) b[i].style.setProperty(k, cs.getPropertyValue(k)); });
    return copy;
  }
  const bgOf = e => { const c = getComputedStyle(e).backgroundColor; return c && c !== "transparent" && c !== "rgba(0, 0, 0, 0)" ? c : null; };
  const esc = s => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
  const num = s => Math.round(s * 100) / 100;

  // The page's header band as SVG primitives, from its own layout in the hidden host (a <foreignObject> with the HTML
  // taints the canvas in Chrome, so the picture could not be saved): every rendered line of text as a <text> at its
  // place with its font and colour, backgrounds as rects, borders as lines, an overflow-hidden box as a clip and the
  // propellant picture as a nested svg.
  function toSvg(root, dx, dy, pic) {
    const base = root.getBoundingClientRect();
    let out = "", clips = 0;
    const at = r => ({ x: num(r.left - base.left + dx), y: num(r.top - base.top + dy), w: num(r.width), h: num(r.height) });
    const emit = n => {
      if (n.nodeType === 3) return text(n);
      if (n.nodeType !== 1) return;
      const cs = getComputedStyle(n);
      if (cs.display === "none" || cs.visibility === "hidden") return;
      const r = at(n.getBoundingClientRect());
      if (n.tagName === "IMG") {
        if (pic) out += `<svg x="${r.x}" y="${r.y}" width="${r.w}" height="${r.h}" viewBox="0 0 ${pic.w} ${pic.h}" preserveAspectRatio="none">${inner(pic.svg)}</svg>`;
        return;
      }
      const bg = bgOf(n);
      if (bg) out += `<rect x="${r.x}" y="${r.y}" width="${r.w}" height="${r.h}" fill="${bg}"/>`;
      for (const [side, x1, y1, x2, y2] of [["top", r.x, r.y, r.x + r.w, r.y], ["bottom", r.x, r.y + r.h, r.x + r.w, r.y + r.h], ["left", r.x, r.y, r.x, r.y + r.h], ["right", r.x + r.w, r.y, r.x + r.w, r.y + r.h]]) {
        const w = parseFloat(cs.getPropertyValue(`border-${side}-width`)) || 0;
        if (w > 0 && cs.getPropertyValue(`border-${side}-style`) !== "none") {
          const o = w / 2 * (side === "top" || side === "left" ? 1 : -1), v = side === "left" || side === "right";
          out += `<line x1="${num(x1 + (v ? o : 0))}" y1="${num(y1 + (v ? 0 : o))}" x2="${num(x2 + (v ? o : 0))}" y2="${num(y2 + (v ? 0 : o))}" stroke="${cs.getPropertyValue(`border-${side}-color`)}" stroke-width="${w}"/>`;
        }
      }
      let close = "";
      if (cs.overflow === "hidden" || cs.overflowX === "hidden") {
        const id = "hc" + (++clips);
        out += `<clipPath id="${id}"><rect x="${r.x}" y="${r.y}" width="${r.w}" height="${r.h}"/></clipPath><g clip-path="url(#${id})">`;
        close = "</g>";
      }
      for (const c of n.childNodes) emit(c);
      out += close;
    };
    const text = n => {
      const s = n.data;
      if (!s.trim()) return;
      const cs = getComputedStyle(n.parentElement), range = document.createRange();
      const font = `font-family="${esc(cs.fontFamily)}" font-size="${cs.fontSize}" font-weight="${cs.fontWeight}" font-style="${cs.fontStyle}" fill="${cs.color}"`
        + (cs.textDecorationLine.includes("underline") ? ' text-decoration="underline"' : "") + (cs.letterSpacing !== "normal" ? ` letter-spacing="${cs.letterSpacing}"` : "");
      // the rendered lines: the characters grouped by their line box (a collapsed space has no box)
      let line = null;
      const flush = () => { if (line) out += `<text x="${line.x}" y="${line.y}" dominant-baseline="text-before-edge" xml:space="preserve" ${font}>${esc(line.text)}</text>`; line = null; };
      for (let i = 0; i < s.length; i++) {
        range.setStart(n, i); range.setEnd(n, i + 1);
        const cr = range.getClientRects()[0];
        if (!cr || cr.width === 0 && cr.height === 0) continue;
        const r = at(cr);
        if (line && Math.abs(r.y - line.y) < 1) line.text += s[i];
        else { flush(); line = { x: r.x, y: r.y, text: s[i] }; }
      }
      flush();
    };
    emit(root);
    return out;
  }

  async function renderDiagram(s, { output, width: W, height: H, light, showAfter }) {
    const name = `${s.results.title || s.header || "results"}.png`;
    const want = light ? "light" : "dark";
    const propellant = async (w, h) => (await fetch(`api/s/${s.id}/propellant?w=${w}&h=${h}&theme=${want}&look=${GMP.look()}`)).text();
    if (output === 2) {   // PropellantOnly: the server's picture (its route clamps the size; the outer svg scales it)
      const pw = Math.min(W, 2000), ph = Math.min(H, 2000);
      const svg = `<svg xmlns="${NS}" width="${W}" height="${H}" viewBox="0 0 ${pw} ${ph}" preserveAspectRatio="none">${inner(await propellant(pw, ph))}</svg>`;
      return save(name, svg, showAfter);
    }
    // a hidden host at the picture's width: the page's stylesheet lays the copies out and styles them
    const host = el("div", { class: "results", style: `position:fixed;left:-20000px;top:0;width:${W}px;` });
    document.body.append(host);
    const root = document.documentElement, had = root.dataset.theme;
    let svg;
    try {
      let band = null, pic = null;
      if (output === 0) {   // Complete: DiagramHeaderView with GMP's 8 / 6 margin over the diagram
        band = $("rhead").cloneNode(true);
        const img = band.querySelector("img");
        band.removeAttribute("id"); band.style.width = `${W - 16}px`;
        // GMP 1.1.77: the picture has the big line only when the lists leave its values out, and never its rulers
        if (!s.results.headlineInPicture) band.querySelectorAll(".big").forEach(b => b.remove());
        band.querySelectorAll(".big .ruler").forEach(b => b.remove());
        host.append(band);
        // the propellant picture beside the summary, sized like the page's place() (ChartBesidePanel) at this width
        if (img) {
          img.hidden = true;
          const h = Math.round(band.querySelector(".rtext").offsetHeight), w = Math.floor(Math.min(0.95 * h, (W - 16) / 2));
          if (graphOn() && !s.results.error && w >= 40 && h >= 40) { pic = { svg: await propellant(w, h), w, h }; img.width = w; img.height = h; img.hidden = false; }
        }
      } else if (s.results.model) {   // DiagramOnly: GMP's semi-bold model label row (8 / 4 margin) over the diagram
        band = el("div", { class: "headline", style: `width:${W - 16}px` }, el("div", { class: "model" }, s.results.model));
        host.append(band);
      }
      // the diagram laid out by the server at the height the band leaves it (07 gap 8, row 110)
      const m = output === 0 ? 6 : 4, y = band ? Math.ceil(band.offsetHeight) + 2 * m : 0;
      const ch = Math.max(40, H - y);
      const data = await GMP.chartData(W, ch);
      // from here nothing awaits: the theme is switched for the styles the copies take, and put back below
      root.dataset.theme = want;
      const parts = band ? toSvg(band, 8, m, pic) : "";
      const chart = data && GMP.chartSvg(data);
      if (!chart) throw new Error("No curve to draw.");
      host.append(el("div", { class: "chart" }, chart));
      const copy = frozen(chart);
      copy.querySelectorAll(".cross, .crossh, .hit, .readout").forEach(e => e.remove());
      copy.setAttribute("x", "0"); copy.setAttribute("y", String(y)); copy.setAttribute("width", String(W)); copy.setAttribute("height", String(ch));
      const bg = bgOf(host) || bgOf(document.body) || (light ? "#ffffff" : "#1b1b1b");
      svg = `<svg xmlns="${NS}" width="${W}" height="${H}"><rect width="100%" height="100%" fill="${bg}"/>${parts}${new XMLSerializer().serializeToString(copy)}</svg>`;
    } finally {
      host.remove();
      if (had) root.dataset.theme = had; else delete root.dataset.theme;
    }
    await save(name, svg, showAfter);
  }

  // the picture as a PNG at its own size, downloaded like a tool's file (Show exported file = a new tab)
  async function save(name, svg, show) {
    const png = await GMP.rasterize(svg, 1);
    tool.save({ name, text: png.slice(png.indexOf(",") + 1), type: "image/png", base64: true, show });
  }

  // ---------- the pane's context menu (ResultsView's ResultsMenu) ----------
  const units = ["Pressure", "Velocity", "Energy", "Length", "Impulse", "Force"];
  const traceItems = (list, action) => list.map((it, index) => it === null ? "-"
    : { label: it.label, check: () => it.isChecked, enabled: () => it.enabled, run: () => {
        if (action === "temporary" && index === 0) file.click();   // Browse..
        else change("trace", { action, index });
      } });
  document.querySelector(".results").addEventListener("contextmenu", async e => {
    const s = state();
    if (!s || e.target.closest("input, textarea, select, #appendix, .atab") || document.querySelector(".results").classList.contains("tab-open")) return;
    e.preventDefault();
    let m = { overlay: [], temporary: [] };
    try { m = await call("GET", `api/s/${s.id}/trace/menu`); } catch (x) { notice(x.message, true); }
    const r = s.results;
    popup(e.clientX, e.clientY, [
      { label: "Choose which results are shown…", run: () => tool.open("result-values") },
      "-",
      { label: "Change units", sub: () => units.map(q => ({ label: q, run: () => change("units", { key: "cycle:" + q }) })) },
      "-",
      { label: "Overlay GRTrace/PressureTrace II file", sub: () => traceItems(m.overlay, "overlay"), enabled: () => m.overlay.length > 0 },
      { label: "Overlay GRTrace/PressureTrace II file (temporary)", sub: () => traceItems(m.temporary, "temporary"), enabled: () => m.temporary.length > 0 },
      { label: "Remove trace file", enabled: () => !!r.trace, run: () => change("trace", { action: "remove" }) },
      { label: "Remove all Trace files", enabled: () => !!r.hasAnyTrace, run: () => change("trace", { action: "removeAll" }) },
      { label: "Hermite filter", check: () => r.traceHermite, run: () => change("trace", { action: "hermite", on: !r.traceHermite }) },
      { label: "Calibrate PressureTrace rise time", check: () => r.traceCalibrate, run: () => change("trace", { action: "calibrate", on: !r.traceCalibrate }) },
      "-",
      { label: "Show simulation report", run: () => GMP.report?.open("report", null) },
      { label: "Export results as…", run: () => tool.open("exportresults") },
      { label: "Save the results chart as an image…", run: exportDiagram },
    ]);
  });
})();
