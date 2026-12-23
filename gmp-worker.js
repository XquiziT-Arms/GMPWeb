// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// GMP Web's runtime: .NET (GmpWeb.Static) in this classic worker, with GMP's files in its memory file system, kept in
// the browser's IndexedDB (gmp-store.js). Started by boot.js; answers the /api requests the service worker relays
// through the page. Don't set onmessage before dotnet.js has loaded: with a handler it would take this worker for one of
// its own threads instead of its main ("sidecar") thread.
importScripts("gmp-store.js");
const HOME = "/gmp/home", LOADS = "/gmp/loads", DB = gmpStore.DB_PATH;
const post = (k, v) => self.postMessage({ k, v });
let rt, FS, api;

// ---------- GMP's database pages, decrypted by WebCrypto (ApiHost.Decrypt) ----------
// AES-CBC over zeros with a page's IV is that page's OFB keystream (GMP's PageCipher: IV = the page number, little-endian,
// then the page's last 12 bytes; the first 1012 bytes XORed; page 1 keeps bytes 16-23 as stored).
let key;
self.gmpKey = raw => {
  const k = new Uint8Array(raw);
  key = crypto.subtle.importKey("raw", k, { name: "AES-CBC" }, false, ["encrypt"]);
  k.fill(0);
  if (raw.fill) raw.fill(0);
};
self.gmpDecrypt = async (image, size) => {
  const k = await key, pages = size / 1024, zeros = new Uint8Array(1024), BATCH = 2048;
  for (let p0 = 0; p0 < pages; p0 += BATCH) {
    const n = Math.min(BATCH, pages - p0);
    let heap = rt.localHeapViewU8();   // again after every await: the memory may have grown
    const ivs = [], meta = heap.slice(image + 16, image + 24);
    for (let i = 0; i < n; i++) {
      const at = image + (p0 + i) * 1024, iv = new Uint8Array(16);   // a copy: WebCrypto takes no shared memory
      new DataView(iv.buffer).setUint32(0, p0 + i + 1, true);
      iv.set(heap.subarray(at + 1012, at + 1024), 4);
      ivs.push(iv);
    }
    const streams = await Promise.all(ivs.map(iv => crypto.subtle.encrypt({ name: "AES-CBC", iv }, k, zeros)));
    heap = rt.localHeapViewU8();
    for (let i = 0; i < n; i++) {
      const at = image + (p0 + i) * 1024, s = new Uint8Array(streams[i], 0, 1012);
      for (let j = 0; j < 1012; j++) heap[at + j] ^= s[j];
    }
    if (p0 === 0) heap.set(meta, image + 16);
  }
};

// ---------- Help ▸ Check for new version/update.. (ApiHost.SiteVersion): the site's version.json, never a cached one ----------
self.gmpSiteVersion = async () => {
  const r = await fetch("version.json", { cache: "no-store", signal: AbortSignal.timeout(10000) });
  return JSON.stringify({ status: r.status, text: r.ok ? await r.text() : "" });
};

// ---------- the files: IndexedDB <-> the memory file system ----------
// HOME, LOADS and a database picked or imported before GMP 0.1.439 (encrypted, as picked; ApiHost.Start moves it into
// HOME's user folder, "Database imported before 0.1.439", once the site ships Charlie's database)
const known = new Map();   // path -> "size/mtime" (or "dir") as last stored
const stamp = st => FS.isDir(st.mode) ? "dir" : `${st.size}/${st.mtime.getTime()}`;

// GMP's GUI languages (beside the program on the desktop): the site's locales/ (tools/pages/boot-site.py, its list in
// locales.json with each file's size), where GuiLanguages looks (AppContext.BaseDirectory/locales). Each is a lazy file:
// the language list needs only the names, and a file's bytes come when GMP reads it (the chosen language, or the
// translation editor), so a start downloads one language, not all of them. One that doesn't come is skipped, as an
// unreadable file is in GMP; English is always there.
const LOCALES = "/locales";
async function locales() {
  FS.mkdirTree(LOCALES);
  let list = {};
  try { list = await (await fetch("locales/locales.json")).json(); } catch { }
  for (const [n, size] of Object.entries(list ?? {})) {
    if (!/^gmp\.[a-z0-9-]+\.locale$/i.test(n) || !(size > 0)) continue;
    lazyFile(LOCALES, n, "locales/" + n, size);
  }
}

// Charlie's database: the Database folder the site ships (tools/pages/build.sh, its list in Database/files.json), where
// GMP looks for the one beside the program (AppArgs.ShippedDbPath: AppContext.BaseDirectory/Database). Its .xml files come
// at the start; propellant.xml last, as only a whole set counts (ReloadingDb.HasPlainFiles). Its pictures come one at a
// time when GMP reads one (ReloadingDb.FolderImage: a powder's picture shown): their sizes are in the list, so a lazy
// file needs no HEAD or range requests, only one whole GET, which the service worker keeps. None there: no shipped
// database (GMP's warning, or a .db kept from before GMP 0.1.439).
const SHIPPED = "/Database";
async function database() {
  let list;
  try { const r = await fetch("Database/files.json"); if (!r.ok) return; list = await r.json(); } catch { return; }
  const xml = (list.xml ?? []).filter(n => /^[a-z0-9_-]+\.xml$/i.test(n));
  if (!xml.includes("propellant.xml")) return;
  let files;
  try {
    files = await Promise.all(xml.map(async n => {
      const r = await fetch("Database/" + n);
      if (!r.ok) throw new Error(`Database/${n}: ${r.status}`);
      return [n, new Uint8Array(await r.arrayBuffer())];
    }));
  } catch { return; }
  FS.mkdirTree(SHIPPED + "/pictures");
  files.sort(([a], [b]) => (a === "propellant.xml") - (b === "propellant.xml"));
  for (const [n, bytes] of files) FS.writeFile(SHIPPED + "/" + n, bytes);
  await keptTables(files);
  for (const [n, size] of Object.entries(list.pictures ?? {})) {
    if (!/^[a-z0-9_-]+\.jpg$/i.test(n) || !(size > 0)) continue;
    lazyFile(SHIPPED + "/pictures", n, "Database/pictures/" + n, size);
  }
}
// The tables GMP made of these files at an earlier start (BrowserDb.OpenFolder): reading the XML takes most of a start
// here, so the tables are kept in IndexedDB (gmpStore.tables) by the files' SHA-256 and this build's (ApiHost.DbCacheTag),
// and put at TABLES for GMP to open instead. Other files or another build: none put, GMP reads the files and leaves its
// tables at TABLES.new, kept after the start (keepTables). Any failure here only means reading the files.
const TABLES = "/gmpcache/Database.sqlite";
let tablesKey = null;
async function keptTables(files) {
  try {
    const parts = [new TextEncoder().encode((await api.DbCacheTag()) + "\n")];
    for (const [n, bytes] of files) parts.push(new TextEncoder().encode(`${n}\n${bytes.length}\n`), bytes);
    const hash = await crypto.subtle.digest("SHA-256", await new Blob(parts).arrayBuffer());
    tablesKey = Array.from(new Uint8Array(hash), b => b.toString(16).padStart(2, "0")).join("");
    const kept = await gmpStore.tables.get();
    FS.mkdirTree("/gmpcache");
    if (kept?.key === tablesKey && kept.bytes?.length > 0) FS.writeFile(TABLES, kept.bytes);
  } catch { }
}
async function keepTables() {
  try {
    if (!tablesKey || !FS.analyzePath(TABLES + ".new").exists) return;
    const bytes = FS.readFile(TABLES + ".new");
    FS.unlink(TABLES + ".new");
    await gmpStore.tables.put(tablesKey, bytes);
  } catch { }
}

// GMP's handbook and report pages (beside the program on the desktop: help/, doku/<lang>/report/, where HelpViewModel
// and ReportPages look under AppContext.BaseDirectory): the site's copies (tools/pages/build.sh, their list in
// pages.json with each file's size), each a lazy file. None there: GMP's "Page not found".
async function pages() {
  let list = {};
  try { const r = await fetch("pages.json"); if (!r.ok) return; list = await r.json(); } catch { return; }
  for (const [p, size] of Object.entries(list ?? {})) {
    if (!/^(help|doku)(\/[A-Za-z0-9_-][A-Za-z0-9._-]*)+\.txt$/.test(p) || !(size > 0)) continue;
    const i = p.lastIndexOf("/");
    FS.mkdirTree("/" + p.slice(0, i));
    lazyFile("/" + p.slice(0, i), p.slice(i + 1), p, size);
  }
}
// A read-only file whose bytes come on the first read (Emscripten's createLazyFile, which refuses here: the runtime
// doesn't count this worker as one, and it would ask for the size with a HEAD). Its size is known, so a stat needs no
// request; the whole file comes with one GET and stays.
function lazyFile(dir, name, url, size) {
  let bytes = null;
  const load = () => bytes ??= get(url, size);
  const node = FS.createFile(dir, name, { isDevice: false }, true, false);
  node.contents = { length: size, get: i => load()[i] };   // FS.forceLoadFile: contents there, nothing to load
  Object.defineProperty(node, "usedBytes", { get: () => size });   // MEMFS.getattr's size
  const copy = (buffer, offset, length, position) => {
    if (position >= size) return 0;
    const n = Math.min(size - position, length);
    buffer.set(load().subarray(position, position + n), offset);
    return n;
  };
  const ops = { ...node.stream_ops };
  ops.read = (stream, buffer, offset, length, position) => copy(buffer, offset, length, position);
  ops.mmap = () => { throw new FS.ErrnoError(43); };   // ENODEV: GMP only reads them
  node.stream_ops = ops;
}
// a lazy file's bytes (a picture, a language), read while GMP waits for them (a worker may wait on a request); failing, GMP's read fails (EIO:
// no picture, as a missing file in GMP)
function get(url, size) {
  try {
    const x = new XMLHttpRequest();
    x.open("GET", url, false);
    x.responseType = "arraybuffer";
    x.send();
    if (x.status === 200 && x.response?.byteLength === size) return new Uint8Array(x.response);
  } catch { }
  throw new FS.ErrnoError(29);
}

async function restore() {
  for (const d of [HOME, LOADS, "/gmp/db"]) FS.mkdirTree(d);
  const rows = (await gmpStore.all()).sort((a, b) => a.path.localeCompare(b.path));
  for (const r of rows) {
    if (r.dir) { FS.mkdirTree(r.path); continue; }
    FS.mkdirTree(r.path.slice(0, r.path.lastIndexOf("/")));
    FS.writeFile(r.path, r.bytes);
    if (r.mtime) FS.utime(r.path, r.mtime, r.mtime);
  }
  for (const r of rows) if (FS.analyzePath(r.path).exists) known.set(r.path, stamp(FS.stat(r.path)));
}

function scan(dir, seen) {
  for (const name of FS.readdir(dir)) {
    if (name === "." || name === "..") continue;
    const path = dir + "/" + name;
    const st = FS.stat(path);
    seen.set(path, stamp(st));
    if (FS.isDir(st.mode)) scan(path, seen);
  }
}

// The files whose size or time changed since the last store, and the ones gone; one at a time. True when stored; a
// failure goes to the page (boot.js shows it) and the next flush tries again.
let flushing = Promise.resolve();
const flush = () => flushing = flushing.then(async () => {
  const seen = new Map();
  for (const d of [HOME, LOADS]) scan(d, seen);
  if (FS.analyzePath(DB).exists) seen.set(DB, stamp(FS.stat(DB)));
  const puts = [], dels = [];
  for (const [path, s] of seen) {
    if (known.get(path) === s) continue;
    puts.push(s === "dir" ? { path, dir: true } : { path, bytes: FS.readFile(path), mtime: FS.stat(path).mtime.getTime() });
  }
  for (const path of known.keys()) if (!seen.has(path)) dels.push(path);
  if (puts.length || dels.length) {
    try { await gmpStore.write(puts, dels); }
    catch (e) {   // named by a file of the user's in it, if any (not GMP Web's own gmp-web-*.json, the session and prefs)
      const path = puts.find(p => !p.dir && !/\/gmp-web-[^/]*$/.test(p.path))?.path ?? puts[0]?.path ?? dels[0];
      post("storeFailed", { path, error: String(e?.message ?? e) });
      return false;
    }
  }
  known.clear();
  for (const [p, s] of seen) known.set(p, s);
  return true;
}).catch(e => { post("storeFailed", { path: null, error: String(e?.message ?? e) }); return false; });

// ---------- the requests ----------
// base64 to bytes without a callback per byte (an export can be many MB): the browser's own decoder
// where it has one, else a plain loop into the array (X-7)
const fromBase64 = s => {
  if (Uint8Array.fromBase64) return Uint8Array.fromBase64(s);
  const b = atob(s), out = new Uint8Array(b.length);
  for (let i = 0; i < b.length; i++) out[i] = b.charCodeAt(i);
  return out;
};
async function answer({ method, path, query, type, body }, port) {
  let reply;
  try {
    const r = JSON.parse(await api.Dispatch(method, path, query, type ?? null, new Uint8Array(body ?? 0)));
    const bytes = fromBase64(r.body);
    reply = { status: r.status, type: r.type, file: r.file ?? null, body: bytes.buffer };
  } catch (e) {
    reply = { status: 500, type: "text/plain; charset=utf-8", file: null, body: new TextEncoder().encode(String(e)).buffer };
  }
  // a change: stored before the answer, which says whether it was (boot.js: no restart then)
  if (method !== "GET" && method !== "HEAD") reply.unstored = !(await flush());
  port.postMessage(reply, [reply.body]);
}

(async () => {
  try {
    const { dotnet } = await import("./_framework/dotnet.js");
    // A new thread needs a worker that has loaded, and loading one needs this thread's event loop, which a lock wait
    // here (fix-native.py's can_block: a busy wait) holds up: so enough loaded ones from the start (GMP's start needs
    // more than the runtime's default 5; with 5 it hangs) and 4 kept spare.
    rt = await dotnet.withConfig({ pthreadPoolInitialSize: 12, pthreadPoolUnusedSize: 4 }).create();
    FS = rt.Module.FS;
    api = (await rt.getAssemblyExports(rt.getConfig().mainAssemblyName)).GmpWeb.Static.ApiHost;
  } catch (e) {
    return post("lacks", String(e?.message ?? e));   // the browser can't run the runtime (boot.js: what it lacks)
  }
  try {
    // the stored files are this worker's while it runs: a new page reads them once it has gone (boot.js, gmp-store.js)
    await new Promise(ok => navigator.locks.request(gmpStore.LOCK, () => { ok(); return new Promise(() => { }); }));
    await Promise.all([restore(), locales(), database(), pages()]);
    self.addEventListener("message", ({ data, ports }) => {
      if (data.k === "api") answer(data.v, ports[0]);
      else if (data.k === "flush") flush().then(() => ports[0]?.postMessage("flushed"));
    });
    const info = JSON.parse(await api.Start(LOADS, HOME, DB));
    if (!info.error) await flush();
    post("started", info);
    keepTables();
  } catch (e) {
    post("failed", String(e?.message ?? e));
  }
})();
