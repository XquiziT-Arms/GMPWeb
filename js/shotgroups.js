// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// Calculate shot groups: the pointer work on the target, GMP's ShotGroupView. The server draws the target as SVG in
// picture pixels (Features/ShotGroups.cs); this hook zooms and pans it, turns clicks and drags into the view model's
// calls (sent as "pic" inputs: click / select / point / ref / stats / statsize / note / notesize / pointsize) and
// binds GMP's keys: Delete removes the shot, Ctrl+Z undoes, Ctrl+V pastes a picture, Ctrl+wheel scales the markers.
(() => {
  let vb = null;   // the view box kept between redraws, with the picture size it belongs to
  const n = v => (Math.round(v * 1e5) / 1e5).toString();
  // GMP 1.1.45: each Shot group tab's view as made on the page (by its picture's path), and the one send waiting
  const tabViews = new Map();
  let viewTimer = 0, viewOut = null;
  const sendView = (key, onDo, text, now = false) => {
    if (viewOut && viewOut.key !== key) viewOut.onDo("view", viewOut.text);   // another tab's waiting view goes first
    clearTimeout(viewTimer);
    viewOut = { key, onDo, text };
    const go = () => { const v = viewOut; viewOut = null; if (v) v.onDo("view", v.text); };
    if (now) go(); else viewTimer = setTimeout(go, 400);
  };

  const pasteClipboard = async onDo => {
    try {
      for (const item of await navigator.clipboard.read())
        for (const type of item.types)
          if (type.startsWith("image/")) return onDo("loadpic", new File([await item.getType(type)], "clipboard." + type.split("/")[1], { type }));
    } catch { /* the browser refused the clipboard or holds no file: nothing to paste */ }
  };

  GMP.shotgroups = (d, key, onSet, onDo) => {
    const svg = d.querySelector("svg[data-shots]");
    if (!svg) return;
    d.classList.add("shots");
    const [W, H] = svg.dataset.shots.split(" ").map(Number);
    const fit = () => ({ W, H, x: 0, y: 0, w: W, h: H });
    // GMP 1.1.45 (#23): a load's Shot group tab keeps its view. The tab's own view comes with the target (data-view, GMP's
    // ShotGroupViewModel.FieldView: the part of the picture the field showed), so a tab shown again, or after a reload,
    // opens as it was left; a tab without one (fitted, or a picture of another size) opens fitted. Each zoom or pan is
    // sent back (debounced, onDo "view") so the report prints that view; Fit clears it. The window keeps the page's view.
    // the tab's picture comes from the load (/api/s/<id>/shotgroup/<tab>/picture), the window's by a token route; d is
    // not in the page yet here, so it can't be told by its dialog
    const isTab = /\/shotgroup\/\d+\/picture\b/.test(svg.querySelector("image")?.getAttribute("href") ?? "");
    // A tab's view made on the page wins over data-view until the server has it (a redraw can come in between).
    const tabKey = isTab ? svg.querySelector("image").getAttribute("href").replace(/\?.*$/, "") : null;
    if (isTab) {
      const mine = tabViews.get(tabKey), kept = (svg.dataset.view ?? "").split(" ").map(Number);
      vb = mine && mine.W === W && mine.H === H ? { ...mine }
        : kept.length === 4 && kept.every(Number.isFinite) && kept[2] > 0 && kept[3] > 0 ? { W, H, x: kept[0], y: kept[1], w: kept[2], h: kept[3] } : fit();
    } else if (!vb || vb.W !== W || vb.H !== H) vb = fit();
    const viewBox = () => `${vb.x} ${vb.y} ${vb.w} ${vb.h}`;
    const keep = () => {   // GMP's ShotGroupView.Keep: zoom, the picture's top left in the field, the field's size
      if (!isTab) return;
      tabViews.set(tabKey, { ...vb });
      const r = svg.getBoundingClientRect(), f = frame();
      if (!(r.width >= 1 && r.height >= 1 && f.k > 0)) return;
      sendView(tabKey, onDo, [f.k, f.left - r.left - vb.x * f.k, f.top - r.top - vb.y * f.k, r.width, r.height].map(v => n(v)).join(":"));
    };
    const apply = () => { svg.setAttribute("viewBox", viewBox()); keep(); };
    svg.setAttribute("viewBox", viewBox());
    const refit = () => {   // GMP's Fit: the whole picture, and the tab's kept view cleared
      vb = fit(); svg.setAttribute("viewBox", viewBox());
      if (isTab) { tabViews.delete(tabKey); sendView(tabKey, onDo, "", true); }
    };
    // GMP's Edit menu items the page runs itself (ToolAction.Page): Fit picture to window = ShotGroupView.Fit on the view box,
    // Paste picture = ShotGroupWindow.PasteAsync over the browser's clipboard (an image; a browser that refuses or an empty
    // clipboard pastes nothing, as GMP when the platform can't read it); from the Ctrl+V key the handler declines, so the
    // browser's paste event below reads the clipboard without a permission question
    d.dataset.pageActions = "";
    d.pageActions = {
      fit: refit,
      paste: (onDo, e) => { if (e?.type === "keydown") return false; pasteClipboard(onDo); },
    };
    // the Shot group tab keeps the ⤢ over the target (GMP's tab menu has no Fit); the window's Fit is its Edit menu's, like GMP's
    requestAnimationFrame(() => {
      if (d.isConnected && !d.closest("dialog.tool")) d.append(GMP.el("button", { class: "sgfit flat", title: "Fit picture to window", onclick: refit }, "⤢"));
    });

    // the drawn box (xMidYMid meet) and the pointer's place in picture pixels
    const frame = () => {
      const r = svg.getBoundingClientRect(), k = Math.min(r.width / vb.w, r.height / vb.h);
      return { k, left: r.left + (r.width - vb.w * k) / 2, top: r.top + (r.height - vb.h * k) / 2 };
    };
    // the view as shown, for the Shot group tab's "Save the group image as.." (the box in picture pixels, the scale,
    // the element's size and where its top left lies against the picture frame, in screen pixels)
    svg.sgView = () => { const r = svg.getBoundingClientRect(), f = frame(); return { ...vb, k: f.k, width: r.width, height: r.height, left: r.left - f.left, top: r.top - f.top }; };
    const toPic = (e, f = frame(), box = vb) => ({ x: box.x + (e.clientX - f.left) / f.k, y: box.y + (e.clientY - f.top) / f.k });
    const at = t => t.dataset.at.split(" ").map(Number);
    const send = text => onSet(key, { text });

    svg.addEventListener("wheel", e => {
      e.preventDefault();
      if (e.ctrlKey || e.metaKey) return send(`pointsize:${e.deltaY < 0 ? 1.05 : 1 / 1.05}`);
      const p = toPic(e), z = e.deltaY < 0 ? 1 / 1.15 : 1.15;
      const w = Math.min(W * 4, Math.max(W / 40, vb.w * z)), h = w * vb.h / vb.w, kz = w / vb.w;
      vb = { W, H, x: p.x - (p.x - vb.x) * kz, y: p.y - (p.y - vb.y) * kz, w, h };
      apply();
    }, { passive: false });

    let press = null;
    svg.addEventListener("pointerdown", e => {
      if (e.button !== 0) return;
      const t = e.target.closest("[data-point],[data-refpt],[data-statscorner],[data-stats],[data-notecorner],[data-note]");
      press = { x: e.clientX, y: e.clientY, p: toPic(e), t, vb0: { ...vb }, f: frame(), moved: false, d: null };
      try { svg.setPointerCapture(e.pointerId); } catch { /* a synthetic event has no pointer */ }
      e.preventDefault();
    });
    svg.addEventListener("pointermove", e => {
      if (!press) return;
      const dx = e.clientX - press.x, dy = e.clientY - press.y;
      if (!press.moved && Math.hypot(dx, dy) <= 3) return;
      press.moved = true;
      if (!press.t) {   // the background drags the view
        vb = { ...vb, x: press.vb0.x - dx / press.f.k, y: press.vb0.y - dy / press.f.k };
        return apply();
      }
      const p = toPic(e, press.f, press.vb0);
      press.d = { x: p.x - press.p.x, y: p.y - press.p.y };
      const vis = press.t.dataset.point != null ? svg.querySelector(`[data-vis="p:${press.t.dataset.point}"]`) : null;
      (vis || press.t).setAttribute("transform", `translate(${press.d.x} ${press.d.y})`);
    });
    const lift = () => {
      if (!press) return;
      const { t, d: mv, moved, p } = press;
      press = null;
      if (!moved) {
        if (!t) return send(`click:${n(p.x / W)}:${n(p.y / H)}`);
        if (t.dataset.point) return send(`select:${t.dataset.point}`);
        if (t.dataset.note) return send(`selnote:${t.dataset.note}`);
        if (t.dataset.notecorner) return send(`selnote:${t.dataset.notecorner.split(":")[0]}`);
        return;
      }
      if (!t || !mv) return;
      const ds = t.dataset;
      if (ds.point || ds.refpt) {
        const [x, y] = at(t);
        return send(ds.point ? `point:${ds.point}:${n((x + mv.x) / W)}:${n((y + mv.y) / H)}` : `ref:${ds.refpt}:${n((x + mv.x) / W)}:${n((y + mv.y) / H)}`);
      }
      if (ds.stats) {
        const [x, y] = ds.stats.split(" ").map(Number);
        return send(`stats:${n((x + mv.x) / W)}:${n((y + mv.y) / H)}`);
      }
      if (ds.statscorner) {   // GMP's corner resize: the box scales with the dragged corner, the opposite corner stays
        const c = +ds.statscorner, [x, y, w, h, size0] = t.closest("[data-stats]").dataset.stats.split(" ").map(Number);
        const nw = Math.max(0, w + (c === 0 || c === 3 ? -mv.x : mv.x)), nh = Math.max(0, h + (c === 0 || c === 1 ? -mv.y : mv.y));
        const size = Math.min(20, Math.max(0.5, size0 * (nw / w + nh / h) / 2)), k = size / size0;
        const left = c === 0 || c === 3 ? x + w - w * k : x, top = c === 0 || c === 1 ? y + h - h * k : y;
        return send(`statsize:${n(size)}:${n(left / W)}:${n(top / H)}`);
      }
      if (ds.note) {
        const [x, y] = ds.box.split(" ").map(Number);
        return send(`note:${ds.note}:${n((x + mv.x) / W)}:${n((y + mv.y) / H)}`);
      }
      if (ds.notecorner) {
        const [i, c] = ds.notecorner.split(":").map(Number), [x, y, w, h] = t.closest("[data-note]").dataset.box.split(" ").map(Number);
        const cx = (c === 1 || c === 2 ? x + w : x) + mv.x, cy = (c === 2 || c === 3 ? y + h : y) + mv.y;
        return send(`notesize:${i}:${c}:${n(cx / W)}:${n(cy / H)}`);
      }
    };
    svg.addEventListener("pointerup", lift);
    svg.addEventListener("pointercancel", () => { press = null; });
    svg.addEventListener("dblclick", e => {
      const t = e.target.closest("[data-note]");
      if (t) onDo("editnoteat", t.dataset.note);
    });

    // GMP's keys while the window is open (not in a text box); a listener of an earlier drawing removes itself
    const typing = e => /^(INPUT|TEXTAREA|SELECT)$/.test(e.target.tagName) || e.target.isContentEditable;
    const onKey = e => {
      if (!d.isConnected) return document.removeEventListener("keydown", onKey);
      if (typing(e)) return;
      if (e.key === "Delete" || e.key === "Backspace") { e.preventDefault(); onDo("delpoint"); }
      else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "z" && !e.shiftKey) { e.preventDefault(); onDo("undo"); }
    };
    const onPaste = e => {
      if (!d.isConnected) return document.removeEventListener("paste", onPaste);
      if (typing(e)) return;
      const file = [...(e.clipboardData?.files ?? [])].find(f => f.type.startsWith("image/"));
      if (file) { e.preventDefault(); onDo("loadpic", file); }
    };
    document.addEventListener("keydown", onKey);
    document.addEventListener("paste", onPaste);

    // GMP's drop on the picture field (ShotGroupPanel.OnDrop, the window's and since GMP 1.1.32 the Shot group tab's): any
    // other file is read as the target's picture; a .shotgroup file is opened through the Open action in the window (GMP's
    // unsaved question first) and left alone on the tab (GMP's OpenDroppedSheet is the window's only); either way the page's own
    // drop (a .grtload opens as a load) stays out of it, as GMP's handled drop; files only
    const files = e => [...(e.dataTransfer?.types ?? [])].includes("Files");
    const inWindow = () => !!d.closest("dialog");
    d.addEventListener("dragover", e => { if (!files(e)) return; e.preventDefault(); e.stopPropagation(); e.dataTransfer.dropEffect = "copy"; d.classList.add("drop"); });
    d.addEventListener("dragleave", () => d.classList.remove("drop"));
    d.addEventListener("drop", e => {
      d.classList.remove("drop");
      if (!files(e)) return;
      e.preventDefault(); e.stopPropagation();
      const f = e.dataTransfer.files[0];
      if (!f) return;
      if (!/\.shotgroup$/i.test(f.name)) onDo("loadpic", f);
      else if (inWindow()) onDo("open", f);
    });
  };
})();
