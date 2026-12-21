// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

"use strict";
// GMP's print preview window (PrintPreviewWindow): the bar with Print / Save as PDF… / Text size / Zoom / Fit width / Fit page /
// Pages / Close over the pages, drawn from the one row the server's PrintPreviewTool sends (Features/PrintPreview.cs). The pages
// are PNGs of GMP's page pictures at the zoom (/api/print/{token}/{n}?z=), laid out like PrintPreviewLayout: as many columns as
// fit, 32 px apart. The slider scales the shown pictures while it moves and asks for new ones when it is released.
(() => {
  const ppp = z => z / 100 * 150 / 72;   // PrintPreviewLayout.PixelsPerPoint
  let scroll = null;                      // the page area's scroll position, kept across redraws of the same preview

  GMP.printpreview = (d, key, onSet, onDo) => {
    const holder = d.querySelector(".pprev[data-print]");
    if (!holder) return;
    const p = JSON.parse(holder.dataset.print);
    const { el } = GMP;
    d.classList.add("print");
    const L = p.labels;

    const pages = el("div", { class: "pppages" });
    const imgs = [];
    const size = z => { const w = p.pageWidth * ppp(z), h = p.pageHeight * ppp(z); for (const i of imgs) { i.style.width = w + "px"; i.style.height = h + "px"; } };
    for (let i = 0; i < p.pages; i++) {
      const img = el("img", { src: `/api/print/${p.token}/${i}?v=${p.version}&z=${p.zoom}`, alt: `Page ${i + 1}`, draggable: false });
      imgs.push(img); pages.append(img);
    }
    size(p.zoom);

    const zoomLabel = el("span", {}, L.zoom);
    const zoom = el("input", { type: "range", min: 10, max: 100, step: 1, value: p.zoom, title: L.zoomFmt.replace("{0}", p.zoom),
      oninput: e => { const z = +e.target.value; size(z); zoomLabel.textContent = L.zoomFmt.replace("{0}", z); },
      onchange: e => onSet(key, { text: "zoom:" + e.target.value }) });
    const list = el("datalist", { id: "pp-sizes" }, ...p.textSizes.map(s => el("option", { value: s })));
    const sizeBox = el("input", { type: "text", list: "pp-sizes", value: p.textSize, title: L.textSize,
      onchange: e => onSet(key, { text: "size:" + e.target.value }),
      // Enter commits like leaving the box: its own change fires, once (a sent change and then the blur sent it twice)
      onkeydown: e => { if (e.key === "Enter") { e.preventDefault(); e.target.blur(); } } });
    const view = () => `${pages.clientWidth} ${pages.clientHeight}`;
    const bar = el("div", { class: "ppbar" },
      el("button", { class: "primary", onclick: () => onDo("print") }, L.print),
      el("button", { onclick: () => onDo("savepdf") }, L.savePdf),
      el("label", {}, L.textSize + " ", sizeBox, list),
      zoomLabel, zoom,
      el("button", { onclick: () => onDo("fit-width", view()) }, L.fitWidth),
      el("button", { onclick: () => onDo("fit-page", view()) }, L.fitPage),
      el("span", {}, L.pages),
      el("span", { class: "ppsp" }),
      el("button", { onclick: () => onDo("close") }, L.close));
    holder.replaceWith(bar, pages);

    // the scroll position survives a redraw of the same preview (a zoom or text size change)
    if (scroll && scroll.token === p.token) requestAnimationFrame(() => { pages.scrollTop = scroll.top; pages.scrollLeft = scroll.left; });
    pages.addEventListener("scroll", () => { scroll = { token: p.token, top: pages.scrollTop, left: pages.scrollLeft }; });
    // GMP's window: Ctrl+P prints
    const dlg = d.closest("dialog");
    if (dlg && !dlg.dataset.ppkeys) {
      dlg.dataset.ppkeys = "1";
      dlg.addEventListener("keydown", e => {
        if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "p" && dlg.querySelector(".tsvg.print")) { e.preventDefault(); e.stopPropagation(); onDo("print"); }
      });
    }
  };
})();
