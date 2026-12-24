// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// GMP Web's start in the browser (static build), before app.js: the service worker (cross-origin isolation, the /api
// relay), one runtime per browser (a Web Lock), persistent storage, then gmp-worker.js (with the database the site
// ships, Charlie's Database folder; a .db kept from before GMP 0.1.439 is moved aside once, ApiHost.Start); app.js and the other scripts (left unrun in index.html by tools/pages/boot-site.py) run once GMP has started.
// Its text is GMP's own (boot-strings.json, from GMP's string tables); where GMP has none it shows a state only
// (#gmp-boot's data-boot) and, for a browser that lacks something, the names of what it lacks.
// Every wait before the runtime starts is a state of its own with a time limit: one that takes longer ends in GMP's
// start failure naming it, never an empty page.
(() => {
  const B = window.__gmpBoot = { states: [] };
  const DB_PATH = gmpStore.DB_PATH, LIMIT = 15000;
  let texts = {}, worker = null, running = false, box;

  // a text not loaded: its key (and what goes into it)
  const t = (key, ...args) => key in texts ? texts[key].replace(/\{(\d+)\}/g, (m, i) => args[i] ?? m) : [key, ...args].join(" ");
  // GMP's texts for GMP Web (Web_*, GMP 0.1.283): a paragraph when boot-strings.json carries the key, else nothing (the state only)
  const tp = (key, props = {}) => key in texts ? el("p", props, texts[key]) : null;
  async function loadTexts() {
    let all = {};
    try { all = await (await fetch("boot-strings.json")).json(); } catch { }
    const langs = (navigator.languages?.length ? navigator.languages : [navigator.language || "en"]).map(l => l.toLowerCase().replace("_", "-"));
    for (const l of langs) {
      const code = l in all ? l : l.split("-")[0] in all ? l.split("-")[0] : null;
      if (code) return { ...all.en, ...all[code] };
    }
    return all.en ?? {};
  }

  const el = (tag, props = {}, ...kids) => {
    const n = Object.assign(document.createElement(tag), props);
    n.append(...kids.filter(k => k != null && k !== false));
    return n;
  };

  function show(state, ...content) {
    B.states.push(state);
    box.dataset.boot = state;
    box.replaceChildren(...content.filter(Boolean));
  }

  // a wait of the start, shown as its own state; one that takes longer than LIMIT is a Stalled (main's failure)
  class Stalled extends Error { }
  function step(state, work, text) {
    show(state, text && tp(text), el("progress"));
    let timer;
    const late = new Promise((_, no) => timer = setTimeout(() => no(new Stalled(state)), LIMIT));
    return Promise.race([work, late]).finally(() => clearTimeout(timer));
  }

  const lacks = names => { stop(); show("lacks", tp("Web_Lacks"), el("p", {}, ...names.flatMap((n, i) => [i ? " " : null, el("code", {}, n)]))); };
  const error = e => String(e?.message ?? e);

  // ---------- the runtime ----------
  // the requests the runtime hasn't answered (relay): a 503 when it stops
  const pending = new Set();
  function stop() {
    worker?.terminate();
    worker = null;
    running = false;
    for (const port of pending) port.postMessage({ status: 503, type: null, file: null, body: new ArrayBuffer(0) });
    pending.clear();
  }
  // GMP's start failure
  function failed(text) {
    stop();
    show("failed", el("p", { id: "gmp-boot-warn", className: "warn" }, text));
  }
  // imported: the store holds a .db picked or imported (Import from your DB..) before GMP 0.1.439; it is the database
  // only on a site that ships none (else ApiHost.Start moves it aside: importMoved)
  let imported = false;
  function start() {
    stop();
    show("opening", tp("Web_Starting"), el("progress"));
    const t0 = performance.now();
    worker = new Worker("gmp-worker.js");
    // the worker's script or the runtime didn't load: the browser can't run it
    worker.onerror = e => { e.preventDefault?.(); running ? failed(t("App_StartFailed", e.message || "gmp-worker.js")) : lacks([e.message || "gmp-worker.js"]); };
    worker.onmessage = async ({ data }) => {
      if (data.k === "lacks") return lacks([data.v]);
      if (data.k === "failed") return failed(t("App_StartFailed", data.v));
      if (data.k === "storeFailed") return notify(t("PageEdit_SaveFailed", data.v.path?.split("/").pop() ?? "", data.v.error));
      if (data.k !== "started") return;
      B.startMs = Math.round(performance.now() - t0);
      const info = data.v;
      if (info.error) return failed(info.error);
      if (info.importMoved) imported = false;   // GMP 0.1.439's move-aside: it is kept, not used, and stays
      if (info.dbWarning && imported) {   // the imported one doesn't open (GMP's AppArgs.DbWarning): it goes, the shipped one opens
        stop();
        imported = false;
        try { await navigator.locks.request(gmpStore.LOCK, () => gmpStore.write([], [DB_PATH])); }
        catch (e) { return failed(t("App_StartFailed", error(e))); }
        notify(info.dbWarning);
        return start();
      }   // any other DB warning: GMP runs without the database and says so (app.js #dbwarn)
      running = true;
      // the service worker relays to this page from now on (it says when it knows)
      try { await step("checking-host", host()); }
      catch (e) { return failed(t("App_StartFailed", error(e))); }
      runApp();
    };
  }
  function host() {
    return new Promise(ok => {
      const ch = new MessageChannel();
      ch.port1.onmessage = () => ok();
      navigator.serviceWorker.controller.postMessage({ gmpHost: true }, [ch.port2]);
    });
  }

  // a storage failure (gmp-worker.js keeps trying): GMP's notice once it runs; B.storeFailed for the test
  let notices = [];
  function notify(text) {
    B.storeFailed = text;
    if (window.GMP?.notice) window.GMP.notice(text, true);
    else notices.push(text);
  }

  // GMP 0.1.439 removed Extras ▸ Import from your DB..: the database is the shipped one (or a kept older .db on a site
  // without one); nothing picks another later.
  function runApp() {
    show("started");
    box.hidden = true;
    document.documentElement.classList.remove("gmp-booting");
    for (const s of document.querySelectorAll("script[data-gmp-src]")) {
      const n = el("script", { src: s.dataset.gmpSrc, async: false });
      if (s.dataset.gmpSrc.startsWith("app.js")) n.onload = () => { for (const x of notices.splice(0)) notify(x); };
      s.replaceWith(n);
    }
  }

  // the files written since the last request, before the page goes (gmp-worker.js stores after every change too)
  function flushed() {
    if (!worker || !running) return Promise.resolve();
    return new Promise(ok => {
      const ch = new MessageChannel();
      ch.port1.onmessage = () => ok();
      worker.postMessage({ k: "flush" }, [ch.port2]);
      setTimeout(ok, 5000);
    });
  }
  // pagehide can't wait for the flush; the visibilitychange flush below covers most closes
  addEventListener("pagehide", () => flushed());
  document.addEventListener("visibilitychange", () => { if (document.visibilityState === "hidden") flushed(); });

  // the service worker's /api requests, to the runtime; a page that doesn't run it says so
  function relay(m) {
    const port = m.ports?.[0], req = m.data?.gmpApi;
    if (!port || !req) return;
    if (!running) return port.postMessage({ notHost: true });
    const ch = new MessageChannel();
    pending.add(port);
    ch.port1.onmessage = ({ data }) => {
      ch.port1.close();
      if (!pending.delete(port)) return;   // answered by stop()
      if (typeof data.unstored === "boolean") B.unstored = data.unstored;   // a change's: stored or not (app.js restartPage)
      port.postMessage(data, [data.body]);
    };
    worker.postMessage({ k: "api", v: req }, req.body ? [ch.port2, req.body] : [ch.port2]);
  }
  // app.js's own requests (its call), straight to the runtime: the same request and answer as through the service worker,
  // without the two extra trips through this page's thread, which wait behind a frame being drawn
  B.api = req => new Promise(ok => {
    const ch = new MessageChannel();
    ch.port1.onmessage = ({ data }) => { ch.port1.close(); ok(data); };
    relay({ ports: [ch.port2], data: { gmpApi: req } });
  });

  // one runtime per browser: a second tab would write the same stored files
  function lock() {
    return new Promise(ok => {
      navigator.locks.request("gmp-open", { signal: AbortSignal.timeout(2000) }, () => { ok(true); return new Promise(() => { }); })
        .catch(() => ok(false));
    });
  }

  // Help ▸ Check for new version/update..'s Restart now (update.js; Help ▸ About's too), before its reload, and every
  // start (main): the site's new service worker read and installed, so the page starting finds it waiting
  B.newVersion = async () => {
    const reg = await navigator.serviceWorker.getRegistration();
    await reg?.update().catch(() => { });
    const w = reg?.installing;
    if (w) await Promise.race([new Promise(ok => w.addEventListener("statechange", () => w.state !== "installing" && ok())), new Promise(ok => setTimeout(ok, LIMIT))]);
  };

  const reloads = { get: () => { try { return +(sessionStorage.getItem("gmp.reloads") || 0); } catch { return 9; } },
    set: n => { try { n ? sessionStorage.setItem("gmp.reloads", String(n)) : sessionStorage.removeItem("gmp.reloads"); } catch { } } };

  async function main() {
    const style = el("style", { textContent: "html.gmp-booting body > :not(header):not(#gmp-boot):not(script):not(style) { display: none !important; }" +
      " #gmp-boot { padding: 1.5em 2em; max-width: 48em; } #gmp-boot code { margin-right: .6em; }" });
    document.head.append(style);
    document.documentElement.classList.add("gmp-booting");
    box = el("section", { id: "gmp-boot" });
    const header = document.querySelector("header");
    if (header) header.after(box); else document.body.prepend(box);
    texts = await step("checking-texts", loadTexts());

    const missing = [["serviceWorker", "serviceWorker" in navigator], ["indexedDB", !!self.indexedDB], ["navigator.locks", !!navigator.locks],
      ["crypto.subtle", !!self.crypto?.subtle]].filter(([, ok]) => !ok).map(([n]) => n);
    if (missing.length) return lacks(missing);
    try { await step("checking-sw", navigator.serviceWorker.register("sw.js", { scope: "./" }).then(() => navigator.serviceWorker.ready)); }
    catch (e) { if (e instanceof Stalled) throw e; return lacks(["serviceWorker"]); }
    navigator.serviceWorker.onmessage = relay;
    if (!self.crossOriginIsolated) {
      // the page came without the service worker's headers (its first visit): once more through it
      if (reloads.get() < 1) { reloads.set(reloads.get() + 1); location.reload(); return; }
      return lacks([!navigator.serviceWorker.controller && "serviceWorker", "crossOriginIsolated", typeof SharedArrayBuffer === "undefined" && "SharedArrayBuffer"].filter(Boolean));
    }
    reloads.set(0);
    if (!navigator.serviceWorker.controller) return lacks(["serviceWorker"]);   // isolated by the site's own headers: no relay
    if (!(await step("checking-lock", lock()))) return show("other-tab", tp("Web_OtherTab"));
    // a newer version deployed that the browser hasn't looked for yet (a hard reload, Ctrl+F5, passes the service worker
    // by, so only the reload after it looks, and that look may still be going): looked for now, up to 3 s, so the page
    // starts on it below rather than at the next start. Offline it fails at once and the page starts as it is.
    await Promise.race([B.newVersion(), new Promise(ok => setTimeout(ok, 3000))]);
    // a newer version deployed since this one started (its service worker waiting): it takes over, then the page starts
    // on it. Only here, holding the lock: no other tab runs the old version's files.
    const reg = await navigator.serviceWorker.getRegistration();
    if (reg?.waiting) {
      const took = await step("updating", new Promise(ok => {
        navigator.serviceWorker.addEventListener("controllerchange", () => ok(true), { once: true });
        reg.waiting.postMessage({ gmpSkipWaiting: true });
      }), "Web_Updating").catch(e => { if (e instanceof Stalled) return false; throw e; });
      if (took) { location.reload(); return; }
      // the browser holds the new version back while the old one still has a request open (a file still coming for the
      // page before, on a slow connection): this version starts as it is, and the new one takes over once that has
      // ended; before the runtime has started, the page starts again on it, after, it is the next start's
      navigator.serviceWorker.addEventListener("controllerchange", () => { if (!running) location.reload(); }, { once: true });
    }
    // not awaited: Firefox asks the user, and the answer can take a while (or never come)
    try { navigator.storage?.persist?.().then(p => B.persisted = p, () => { }); } catch { }
    // after the worker of a page that went (a reload) has let the stored files go
    imported = await step("checking-store", navigator.locks.request(gmpStore.LOCK, () => gmpStore.hasDb()));
    start();
  }
  main().catch(e => { try { failed(t("App_StartFailed", error(e))); } catch { } });
})();
