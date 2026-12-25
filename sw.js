// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// GMP Web's service worker (static build). Every response it gives has the headers that make the page cross-origin
// isolated (the runtime's threads need it) and the ones GMP Web's server sends (Guard.cs); the site's files come from a
// cache per version. Every /api/ request goes to the page that runs GMP (boot.js, which hands it to gmp-worker.js).
const VERSION = "1.1.37-w1017";   // the build's stamp (tools/pages/boot-site.py)
const CACHE = "gmp-" + VERSION;
const HOST = "gmp-host";   // the page that runs GMP (its client id), kept here too: the worker may be stopped between requests
const SCOPE = new URL(self.registration.scope).pathname;
// the server's (GmpWeb Guard.cs; Gallery.cs and PictureBytes.cs: a load's picture or file on its own is sandboxed)
const CSP = "frame-ancestors 'self'; object-src 'none'; base-uri 'self'";
const GALLERY_ITEM = /^\/api\/(?:s\/[^/]+\/(?:gallery\/\d+\/\d+|shotgroup\/\d+\/picture)|shotgroups\/picture\/[^/]+)$/;
// the runtime's files named by their content (_framework/<name>.<fingerprint>.<ext>): the browser's cache may answer them
const FINGERPRINTED = /\/_framework\/(?:[^/]+\/)*[^/]+\.[a-z0-9]{10}\.(?:wasm|js|mjs|dat)$/;

// the first install takes over at once; a newer version waits until no page of the old one is open, or until the page
// starting again asks for it (boot.js: Help ▸ Check for new version/update..'s Restart now, or any later start)
self.addEventListener("install", () => { if (!self.registration.active) self.skipWaiting(); });
self.addEventListener("activate", e => e.waitUntil((async () => {
  for (const k of await caches.keys()) if (k.startsWith("gmp-") && k !== CACHE && k !== HOST) await caches.delete(k);
  await self.clients.claim();
})()));

// the isolation headers and the server's (Guard.cs: nosniff, X-Frame-Options, Referrer-Policy, CORP, and the CSP except on
// a PDF, which keeps the browser's viewer); extra ones win
function headed(res, extra = {}) {
  const h = new Headers(res.headers);
  const all = { "Cross-Origin-Opener-Policy": "same-origin", "Cross-Origin-Embedder-Policy": "require-corp", "Cross-Origin-Resource-Policy": "same-origin",
    "X-Content-Type-Options": "nosniff", "X-Frame-Options": "SAMEORIGIN", "Referrer-Policy": "same-origin" };
  if (!/^application\/pdf/i.test(extra["Content-Type"] ?? h.get("content-type") ?? "")) all["Content-Security-Policy"] = CSP;
  for (const [k, v] of Object.entries({ ...all, ...extra })) h.set(k, v);
  return new Response(res.body, { status: res.status, statusText: res.statusText, headers: h });
}

// "/api/..." of the request (a site in a subfolder too: <scope>api/...), or null
function apiPath(url) {
  if (url.origin !== self.location.origin) return null;
  if (url.pathname.startsWith(SCOPE + "api/")) return url.pathname.slice(SCOPE.length - 1);
  if (url.pathname.startsWith("/api/")) return url.pathname;
  return null;
}

self.addEventListener("fetch", e => {
  const r = e.request, url = new URL(r.url);
  if (url.origin !== self.location.origin) return;
  if (r.cache === "only-if-cached" && r.mode !== "same-origin") return;
  const path = apiPath(url);
  if (path) e.respondWith(relay(r, path, url.search));
  else if (url.pathname.endsWith("/sw.js") || url.pathname.endsWith("/version.json")) return;   // always the site's
  else e.respondWith(site(r));
});

async function site(r) {
  const cache = await caches.open(CACHE);
  let res = r.method === "GET" && await cache.match(r, { ignoreVary: true });
  if (!res) {
    // the site's own, not the browser's cached copy (a host's caching may outlive a deploy), except the fingerprinted
    res = await (FINGERPRINTED.test(new URL(r.url).pathname) ? fetch(r) : fetch(r, { cache: "no-cache" }));
    // not kept (the storage is full): served anyway, from the site again next time
    if (r.method === "GET" && res.status === 200 && !r.headers.has("range")) await cache.put(r, res.clone()).catch(() => { });
  }
  if (res.status === 0) return res;   // opaque: no headers to set
  return headed(res);
}

// the page that runs GMP says so once it has started (boot.js); a later one takes over
let hostId;
self.addEventListener("message", e => {
  if (e.data?.gmpSkipWaiting) return void e.waitUntil(self.skipWaiting());
  if (!e.data?.gmpHost || !e.source?.id) return;
  hostId = e.source.id;
  // kept for a service worker started again (the browser stops an idle one); then the page hears it's the host
  e.waitUntil(caches.open(HOST).then(c => c.put("host", new Response(hostId))).finally(() => e.ports[0]?.postMessage(true)));
});
async function host() {
  if (hostId === undefined) {
    const r = await (await caches.open(HOST)).match("host");
    hostId = r ? await r.text() : null;
  }
  return hostId ? await self.clients.get(hostId) : null;
}

// The request to the page that runs GMP (from a tab opened on an /api/ link too); none, or it went: a 503.
// A navigation that is not a GET (a form posted to /api by another site: the server's cross-site check, 05 L10) is
// refused; the page itself only fetches.
async function relay(r, path, query) {
  if (r.mode === "navigate" && !["GET", "HEAD"].includes(r.method))
    return headed(new Response("Refused: a form sent to this app's API.", { status: 403 }), { "Content-Type": "text/plain; charset=utf-8" });
  const req = { method: r.method, path, query, type: r.headers.get("content-type"), body: ["GET", "HEAD"].includes(r.method) ? null : await r.arrayBuffer() };
  const c = await host();
  const reply = c && await ask(c, req);
  if (reply && !reply.notHost) return response(reply, path);
  return headed(new Response(await notRunning(), { status: 503 }), { "Content-Type": "text/plain; charset=utf-8" });
}

// GMP's "isn't running" text (Web_NotRunning) in the browser's language, as boot.js picks it, from the site's boot-strings.json
async function notRunning() {
  let all = {};
  try { all = await (await site(new Request(new URL("boot-strings.json", self.registration.scope)))).json(); } catch { }
  for (const l of (navigator.languages?.length ? navigator.languages : [navigator.language || "en"]).map(l => l.toLowerCase().replace("_", "-"))) {
    const code = l in all ? l : l.split("-")[0] in all ? l.split("-")[0] : null;
    if (code) return all[code].Web_NotRunning ?? all.en?.Web_NotRunning ?? "";
  }
  return all.en?.Web_NotRunning ?? "";
}

// the page's answer; null when the page goes (closed, reloaded) before it answers, or after 10 minutes
function ask(client, req) {
  return new Promise(ok => {
    const ch = new MessageChannel(), end = Date.now() + 600000;
    const timer = setInterval(async () => { if (Date.now() > end || !(await self.clients.get(client.id))) done(null); }, 1000);
    const done = v => { clearInterval(timer); ch.port1.close(); ok(v); };
    ch.port1.onmessage = m => done(m.data);
    client.postMessage({ gmpApi: req }, req.body ? [ch.port2, req.body] : [ch.port2]);
  });
}

function response({ status, type, file, body }, path) {
  // a redirect's place is its body (ApiRouter): the datasheet's own link, or a place of this site
  if (status >= 300 && status < 400) {
    const to = new URL(new TextDecoder().decode(body), self.registration.scope);
    if (to.origin === self.location.origin && to.pathname.startsWith("/api/")) to.pathname = SCOPE + to.pathname.slice(1);
    return headed(Response.redirect(to.href, status === 301 || status === 308 ? 301 : 302));
  }
  const h = { "Content-Type": type || "application/octet-stream" };
  if (GALLERY_ITEM.test(path)) h["Content-Security-Policy"] = "sandbox";
  if (file) h["Content-Disposition"] = `attachment; filename="${file.replace(/[^\x20-\x7e]|["\\]/g, "_")}"; filename*=UTF-8''${encodeURIComponent(file)}`;
  return headed(new Response(status === 204 || status === 304 ? null : body, { status }), h);
}
