// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// GMP's TabSlideDrag: drag a tab of a row left or right to reorder it, as in GRT. The grabbed tab slides with the pointer and
// each tab it passes the middle of slides aside to open the gap; on release, move gets the grabbed tab and the one whose place
// it takes. Only items canDrag accepts take part: the others neither move nor slide. A press on a button or the ✕ is not a
// grab, and the click after a drag is swallowed so the row does not also select or close a tab.
(() => {
  const DRAG_START = 6;   // px the pointer must move before a press becomes a drag

  GMP.tabDrag = (row, { item, canDrag, move }) => {
    let header = null, fromX = 0, pointerId = null, dragging = false, target = -1, headers = [], swallow = false;
    const ours = t => !!t && row.contains(t) && (!canDrag || canDrag(t));

    const end = () => {
      for (const h of headers) h.el.style.transform = "";
      header?.classList.remove("dragging");
      row.classList.remove("tabdrag");
      header = null; dragging = false; headers = [];
    };

    row.addEventListener("pointerdown", e => {
      end();
      if (e.button !== 0 || e.target.closest("button, .x")) return;
      const it = e.target.closest(item);
      if (!ours(it)) return;
      header = it; fromX = e.clientX; pointerId = e.pointerId;
    });

    row.addEventListener("pointermove", e => {
      if (!header || e.pointerId !== pointerId) return;
      if (!dragging) {
        if (Math.abs(e.clientX - fromX) < DRAG_START) return;
        dragging = true;
        try { row.setPointerCapture(e.pointerId); } catch { /* a synthetic pointer has no capture */ }
        headers = [...row.querySelectorAll(item)].filter(ours)
          .map(el => { const r = el.getBoundingClientRect(); return { el, left: r.left, width: r.width }; })
          .sort((a, b) => a.left - b.left);
        header.classList.add("dragging");   // drawn over the tabs it passes
        row.classList.add("tabdrag");
      }
      const from = headers.findIndex(h => h.el === header);
      if (from < 0) return;
      const dx = e.clientX - fromX;
      const { left: myLeft, width: myWidth } = headers[from];
      const centre = myLeft + myWidth / 2 + dx;
      // the slot a passed tab moves by: the grabbed tab's width plus the gap after it
      const slot = myWidth + (from + 1 < headers.length ? headers[from + 1].left - (myLeft + myWidth) : 0);
      target = from;
      headers.forEach((h, i) => {
        let shift = 0;
        if (i === from) shift = dx;
        else if (i > from && centre > h.left + h.width / 2) { shift = -slot; target = Math.max(target, i); }
        else if (i < from && centre < h.left + h.width / 2) { shift = slot; target = Math.min(target, i); }
        h.el.style.transform = shift ? `translateX(${shift}px)` : "";
      });
      e.preventDefault();
    });

    const release = e => {
      if (!header || e.pointerId !== pointerId) return;
      const dragged = dragging;
      const from = headers.findIndex(h => h.el === header);
      const tab = header, taken = from >= 0 && target !== from ? headers[target].el : null;
      end();
      if (!dragged) return;
      swallow = true;
      setTimeout(() => { swallow = false; }, 0);
      if (taken) move(tab, taken);
    };
    row.addEventListener("pointerup", release);
    row.addEventListener("pointercancel", end);
    row.addEventListener("lostpointercapture", end);
    row.addEventListener("click", e => { if (swallow) { e.stopPropagation(); e.preventDefault(); } }, true);
  };
})();
