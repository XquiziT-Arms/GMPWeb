// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// The browser's copy of GMP's files (boot.js and gmp-worker.js): IndexedDB "gmp", store "gmp", one record per path
// ({ path, bytes, mtime }, or { path, dir: true } for a folder). A .db picked or imported before GMP 0.1.439 was kept as it was picked (encrypted); it is moved aside at the next start.
// gmp-worker.js holds the Web Lock LOCK while it runs; boot.js takes it to read, so it never reads behind a write of a
// page that is going (a reload).
self.gmpStore = (() => {
  const DB_PATH = "/gmp/db/GordonsReloadingTool.db", LOCK = "gmp-store";
  let opened;
  const open = () => opened ??= new Promise((ok, fail) => {
    const r = indexedDB.open("gmp", 1);
    r.onupgradeneeded = () => r.result.createObjectStore("gmp", { keyPath: "path" });
    r.onsuccess = () => ok(r.result);
    r.onerror = () => fail(r.error);
  });
  async function run(mode, fn) {
    const t = (await open()).transaction("gmp", mode);
    const out = fn(t.objectStore("gmp"));
    await new Promise((ok, fail) => { t.oncomplete = ok; t.onerror = t.onabort = () => fail(t.error); });
    return out instanceof IDBRequest ? out.result : out;
  }
  let cached;
  const openCache = () => cached ??= new Promise((ok, fail) => {
    const r = indexedDB.open("gmp-cache", 1);
    r.onupgradeneeded = () => r.result.createObjectStore("tables");
    r.onsuccess = () => ok(r.result);
    r.onerror = () => fail(r.error);
  });
  async function cache(mode, fn) {
    const t = (await openCache()).transaction("tables", mode);
    const out = fn(t.objectStore("tables"));
    await new Promise((ok, fail) => { t.oncomplete = ok; t.onerror = t.onabort = () => fail(t.error); });
    return out instanceof IDBRequest ? out.result : out;
  }
  return {
    DB_PATH, LOCK,
    get: path => run("readonly", s => s.get(path)),
    all: () => run("readonly", s => s.getAll()),
    hasDb: async () => (await run("readonly", s => s.count(DB_PATH))) > 0,
    // puts and deletes in one transaction
    write: (puts, dels = []) => run("readwrite", s => { for (const p of puts) s.put(p); for (const d of dels) s.delete(d); }),
    // the shipped database's tables an earlier start made (gmp-worker.js, BrowserDb.OpenFolder): one record { key, bytes } in
    // its own IndexedDB, "gmp-cache", apart from the user's files (never one of them; dropping it only costs a slower start)
    tables: {
      get: () => cache("readonly", s => s.get("Database")).catch(() => undefined),
      put: (key, bytes) => cache("readwrite", s => s.put({ key, bytes }, "Database")),
    },
  };
})();
