// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// Help ▸ Check for new version/update.. and the Help links like GMP's (MainWindowViewModel's update commands on
// GMP's UpdateCheck, served by Features/Updates.cs): the error alert, "up to date" with Show Info, the update window
// with Download / Discord / Close (GMP's PromptWindow with the read-only changelog), the toolbar's "New version … is
// available!" button, and GMP's start-up question followed by the silent daily check. Links open in a new tab.
(() => {
  const { el, call, notice, ask } = GMP;
  let avail = null;   // the server's state: { available, caption, text, title, buttons }

  // GMP's OpenLinkAsync: the system browser there, a new tab here
  function link(url) {
    if (!url) return;
    const w = window.open(url, "_blank", "noopener");
    if (!w) notice((GMP.info()?.popupBlocked || "The browser blocked opening {0}. Allow pop-ups for this page.").replace("{0}", url), "error");   // GMP's Web_PopupBlocked
  }

  // the browser's new version is the site's: the page starts again on it (the worker stores what changed first)
  async function restart() {
    try { await call("POST", "/api/restart"); } catch (e) { notice(e.message, "error"); return; }
    await GMP.restartPage(() => window.__gmpBoot?.newVersion?.());
  }

  // GMP's ShowUpdateWindowAsync: the heading, the version's text read-only, Download / Discord / Close (in the browser
  // Restart now in place of Download)
  function updateWindow(r, heading, text) {
    return new Promise(resolve => {
      const b = r.buttons;
      const dlg = el("dialog", { class: "ask update", onclose: () => { dlg.remove(); resolve(); } },
        el("header", {}, el("strong", {}, r.title), el("button", { class: "flat", "aria-label": GMP.closeText(), onclick: () => dlg.close() }, "✕")),
        el("p", { class: "heading" }, heading),
        el("textarea", { readOnly: true, rows: 12, spellcheck: "false" }, text || ""),
        el("div", { class: "buttons" },
          b.restart ? el("button", { class: "primary", autofocus: true, onclick: () => { dlg.close(); restart(); } }, b.restart)
            : el("button", { class: "primary", autofocus: true, onclick: () => { link(GMP.info()?.help?.downloads); dlg.close(); } }, b.download),
          el("button", { onclick: () => { link(GMP.info()?.help?.discord); dlg.close(); } }, b.discord),
          el("button", { onclick: () => dlg.close() }, b.close)));
      document.body.append(dlg);
      dlg.showModal();
    });
  }

  // Help ▸ Check for new version/update.. (GMP's CheckForUpdateAsync)
  async function check() {
    let r;
    try { r = await call("POST", "/api/update/check"); } catch (e) { notice(e.message, "error"); return; }
    if (r.failed) { await ask(r.title, r.failed, [r.buttons.ok]); return; }
    avail = r.available ? r : null;
    GMP.toolbar();
    if (r.available) await updateWindow(r, r.heading, r.text);
    else if (await ask(r.title, r.upToDate, [r.buttons.ok, r.buttons.showInfo]) === 1) await updateWindow(r, r.heading, r.text);
  }

  // the toolbar button (GMP's ShowUpdateCommand): the window again, without reading again
  function show() { if (avail) updateWindow(avail, avail.caption, avail.text); }

  // GMP's AskAutoUpdateCheckAsync: Yes / No with the "Do not show this anymore" box; Escape / ✕ = No
  function askAuto(r) {
    return new Promise(resolve => {
      let yes = false;
      const box = el("input", { type: "checkbox" });
      const dlg = el("dialog", { class: "ask", onclose: () => { dlg.remove(); resolve({ yes, dontAsk: box.checked }); } },
        el("header", {}, el("strong", {}, r.title), el("button", { class: "flat", "aria-label": GMP.closeText(), onclick: () => dlg.close() }, "✕")),
        el("p", {}, r.ask.text),
        el("label", { class: "check" }, box, " ", r.ask.dontAsk),
        el("div", { class: "buttons" },
          el("button", { class: "primary", autofocus: true, onclick: () => { yes = true; dlg.close(); } }, r.buttons.yes),
          el("button", { onclick: () => dlg.close() }, r.buttons.no)));
      document.body.append(dlg);
      dlg.showModal();
    });
  }

  const sleep = ms => new Promise(r => setTimeout(r, ms));
  // GMP's UpdateCheckAtStartAsync, after the page has started and the arrangement window (if any) is closed
  async function start() {
    if (location.hash === "#open") return;   // a second window of the same page: GMP asks per program start
    await GMP.started;   // the page's start has asked for the arrangement (its window opens before this question)
    while (!GMP.info()) await sleep(100);
    while (document.querySelector("dialog[open]")) await sleep(300);
    try {
      let r = await call("GET", "/api/update");
      if (r.available) { avail = r; GMP.toolbar(); }
      const answer = r.ask ? await askAuto(r) : {};
      r = await call("POST", "/api/update/start", answer);
      avail = r.available ? r : null;
      GMP.toolbar();
      // GMP 1.0.0: a newer version opens the update window once per version; after that only the toolbar button shows it
      if (r.show && avail) {
        while (document.querySelector("dialog[open]")) await sleep(300);
        await updateWindow(avail, avail.caption, avail.text);
      }
    } catch (e) { console.warn("update check at start", e); }   // silent, like GMP's
  }
  start();

  GMP.update = { check, show, link, restart, caption: () => avail?.caption || "", manual: () => link("api/manual") };
})();
