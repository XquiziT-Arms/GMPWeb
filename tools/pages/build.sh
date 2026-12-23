#!/bin/bash
# GMP Web's static build: tools/pages/build.sh [tag]   (default: the pinned tag in sync/gmp-version)
# Builds the site into dist/pages/<version>/site/ and tests it in a browser (test.mjs); it never deploys anything.
#  1. grt-db.secret must be there (as GMP's package.sh asks); GMP's source at the tag comes from tools/pages/gmp-src.sh
#     (a copy, never GMP's checkout) and the threaded SQLite from tools/pages/sqlite.sh;
#  2. the C# suite (tests/GmpWeb.Static.Tests: parity with the server, the router, validation, BrowserDb's GMP pieces)
#     on the same GMP copy, Debug for the desktop beside the publish's Release (each its own obj/ and bin/ folders);
#  3. dotnet publish of src/GmpWeb.Static into an emptied folder, stamped with GMP's own build number and commit for the
#     tag (as GMP's release does; build-number.targets), so About and reports name the same build as the desktop
#     release; the csproj runs fix-proxying.py, fix-pinvoke.py and fix-native.py (the first and last checked below);
#  4. the site: GmpWeb's wwwroot (its files in git only) with GMP's bullet and icon pictures where GmpWeb.csproj links
#     them, web/ (in git only), _framework/ (no .gz/.br), then boot-site.py (boot strings, the scripts deferred, ?v=0
#     stamped with the site's stamp, /api/ URLs made relative, locales/, sw.js's VERSION: the stamp, its cache's name);
#     index.html's root-absolute links made relative; version.json ({"version": the version the app reports, as the
#     update check reads it, "build": the stamp}); .nojekyll (Jekyll on GitHub Pages drops _framework/ without it);
#     Database/: the shipped database (GMP's git-ignored bundled-database, or GMP_DATABASE: the Database folder GMP ships) and Database/files.json, its list
# (gmp-worker.js: the .xml files at the start, a picture when shown;
#     help/ and doku/<lang>/report/: GMP's handbook and report pages, where Grt.App.csproj ships them beside the program,
#     and pages.json, their list with each file's size (gmp-worker.js: each a lazy file, fetched when GMP reads it);
#     dist/ is git-ignored and nothing here deploys);
#     The stamp is <version>-w<GMP Web's commit count>, with -dirty when GMP Web's files differ from that commit
#     (src/GmpWeb's ?v= stamp changes with every rebuild for the same reason): a new GMP Web build on the same GMP
#     version gets new URLs and a new cache, so no browser keeps the old files beside it;
#  5. no file in the site may hold grt-db.secret's text (Latin-1, UTF-16, base64, hex), be named grt-db.secret or like a database, or start like one
#     or a load (secret-scan.py);
#  6. tools/pages/test.mjs on the site, served from a subfolder.
# The copy of grt-db.secret in dist/gmp-src/<tag>/ is removed when it ends (gmp-src.sh puts it back on every run).
# Exit codes: 0 built and tested; 4 an input it can't make is missing (grt-db.secret, the SQLite download, a tool, a free
# port in 5171-5179), the last line says which; 1 anything else.
# Logs: dist/pages/<version>/static-tests.log, publish.log and test.log. Env: GrtDbSecretFile (as package.sh), GMP_DATABASE,
# CDP_PORT, TEST_PORTS, CHROME,
# PLAYWRIGHT_PACKAGE (Firefox too: the installed one, or Playwright's with PLAYWRIGHT_BROWSERS_PATH), passed on to test.mjs (GMP_DATABASE to the C# suite too);
# GMP_PARITY_MANIFEST (GMP's parity-manifest.json for the tag; default: made here, step 6).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd -P)"
web="$(cd "$here/../.." && pwd -P)"
. "$web/tools/gmp-paths.sh"
GMP="${GMP:-$(find_gmp "$web")}"
tag="${1:-$(tr -d '[:space:]' <"$web/sync/gmp-version")}"
say() { echo "pages: $*"; }
die() { echo "pages: $*" >&2; exit 1; }
missing() { echo "pages: missing input: $*" >&2; exit 4; }
# the last lines of a failed step's log
failed() { tail -30 "$2" >&2; die "$1 failed (see $2)"; }

# 1. the secret first (package.sh's check and message), the tools, then GMP's source and SQLite
secret="${GrtDbSecretFile:-$GMP/grt-db.secret}"
[ -s "$secret" ] || { echo "missing $secret (the passphrase of Gordon's Reloading Tool's database; not published, see README.md)" >&2; missing "$secret"; }
database="$(gmp_database "$GMP")"
[ -s "$database/propellant.xml" ] || missing "Charlie's database ($database: GMP's packaging/grtmultiplatform/fetch-database.sh fills it, or set GMP_DATABASE)"
export GMP_DATABASE="$database"
. "$GMP/tools/dotnet-env.sh" || missing "the .NET toolchain ($GMP/tools/dotnet-env.sh failed)"
for t in dotnet node python3 git curl unzip; do command -v "$t" >/dev/null || missing "$t (not on PATH)"; done
CHROME="${CHROME:-/Applications/Google Chrome.app/Contents/MacOS/Google Chrome}"   # test.mjs's default
[ -x "$CHROME" ] || missing "Chrome ($CHROME)"
export CHROME
# gmp-src.sh copies the secret next to GMP's source; that copy goes when this ends, however it ends
trap 'rm -f "$web/dist/gmp-src/$tag/grt-db.secret"' EXIT
src="$(GMP="$GMP" "$here/gmp-src.sh" "$tag")"
[ "$src" = "$web/dist/gmp-src/$tag" ] && [ -s "$src/grt-db.secret" ] || die "no grt-db.secret in $src"
"$here/sqlite.sh" >/dev/null || missing "SQLite for the build (tools/pages/sqlite.sh: its download or SHA3-256 check failed)"
# the version the app reports as its own (/api/info: Grt.App's assembly version), as GMP's package.sh reads it
version="$(dotnet msbuild "$src/src/Grt.App/Grt.App.csproj" -getProperty:Version)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "Grt.App's <Version> at $tag is '$version', not n.n.n"
[ "v$version" = "$tag" ] || say "note: $tag builds version $version; version.json says $version (what the app reports)"
# GMP's build stamp for the tag: the commit count (package.sh, release.sh, the title bar) and the commit
build="$(git -C "$GMP" rev-list --count "$tag")"
rev="$(git -C "$GMP" rev-parse "$tag^{commit}")"
# the site's stamp: the version and GMP Web's own build (its commit count, -dirty with changes not committed)
stamp="$version-w$(git -C "$web" rev-list --count HEAD)"
[ -z "$(git -C "$web" status --porcelain)" ] || stamp="$stamp-dirty"
out="$web/dist/pages/$version"
pub="$out/publish" site="$out/site"
mkdir -p "$out"
say "GMP $tag: version $version build $build (${rev:0:7}), from $src; site stamp $stamp"

# 2. the C# suite before the publish; a failing test fails the build
dotnet test "$web/tests/GmpWeb.Static.Tests" -nologo -p:GmpTag="$tag" -p:GmpRoot="$src/" \
  >"$out/static-tests.log" 2>&1 || failed "the C# suite (tests/GmpWeb.Static.Tests)" "$out/static-tests.log"
grep -Eq 'warning [A-Z]+[0-9]+' "$out/static-tests.log" && failed "the C# suite (warnings)" "$out/static-tests.log"
say "C# suite: $(grep -Eo 'Failed: +[0-9]+, Passed: +[0-9]+, Skipped: +[0-9]+, Total: +[0-9]+' "$out/static-tests.log" | tr -s ' ') ($out/static-tests.log)"

# 3. publish into an emptied folder
rm -rf "${pub:?}"
dotnet publish "$web/src/GmpWeb.Static" -c Release -o "$pub" -nologo -v:n \
  -p:GmpTag="$tag" -p:GmpRoot="$src/" -p:SourceRevisionId="$rev" \
  -p:GmpBuildNumber="$build" -p:CustomAfterMicrosoftCommonTargets="$here/build-number.targets" \
  >"$out/publish.log" 2>&1 || failed "dotnet publish" "$out/publish.log"
grep -Eq '[1-9][0-9]* Warning\(s\)|warning [A-Z]+[0-9]+' "$out/publish.log" && failed "dotnet publish (warnings)" "$out/publish.log"
# fix-proxying.py ran (normal verbosity shows its line) and its patched copy is the one linked in
grep -Eq "patched .*proxying\.c into .*/obj/Release/net10\.0/proxying/" "$out/publish.log" &&
  grep -Fq "GMP Web:" "$web/src/GmpWeb.Static/obj/Release/net10.0/proxying/proxying.c" || die "fix-proxying.py didn't run (publish.log)"
fw="$pub/wwwroot/_framework"
grep -Fq "/*can_block=*/ 0," "$fw"/dotnet.native.*.js && grep -Fq "new WebAssembly.Module(new Uint8Array(" "$fw"/dotnet.runtime.*.js ||
  die "fix-native.py's patches aren't in $fw"
find "$pub" \( -name '*.gz' -o -name '*.br' \) -delete
# the app's assembly (GRTMultiPlatform) carries GMP's stamp: "<version>+<commit>" and BuildNumber = GMP's count
python3 -I - "$version+$rev" "$build" "$fw"/GRTMultiPlatform.*.wasm <<'EOF'
import sys
stamp, build, path = sys.argv[1], sys.argv[2].encode(), sys.argv[3]
data = open(path, "rb").read()   # custom attribute strings: a length byte, then UTF-8
if stamp.encode() not in data or b"\x0bBuildNumber" + bytes([len(build)]) + build not in data:
    sys.exit(f"pages: {path} doesn't carry GMP's build {build.decode()} ({stamp})")
EOF

# 4. the site
rm -rf "${site:?}"
mkdir -p "$site/icons/mono" "$site/img/bullets"
# a folder's files as git has them in GMP Web (nothing left lying there, a .DS_Store or a scratch file, goes in the site)
tracked() {
  local f n=0
  while IFS= read -r -d '' f; do mkdir -p "$site/$(dirname "$f")"; cp "$web/$1/$f" "$site/$f"; n=$((n + 1)); done \
    < <(git -C "$web/$1" ls-files -z -- .)
  [ "$n" -gt 0 ] || die "no files of $1 in git"
}
tracked src/GmpWeb/wwwroot
cp "$src/src/Grt.App/Assets/Icons/"*.png "$site/icons/"
cp "$src/src/Grt.App/Assets/Icons/mono/"*.png "$site/icons/mono/"
cp "$src/src/Grt.App/Assets/Bullets/"*.png "$site/img/bullets/"
tracked src/GmpWeb.Static/web
# GPL-3.0: the licence and the NOTICEs go with the site, GMP Web's NOTICE then GMP's (as in package.sh)
cp "$web/LICENSE" "$site/LICENSE.txt"
{ cat "$web/NOTICE"; printf '\n\n'; cat "$src/NOTICE"; } >"$site/NOTICE.txt"
cp -R "$fw" "$site/"
python3 -I "$here/boot-site.py" "$site" "$src" "$version" "$stamp"
python3 -I - "$site/index.html" <<'EOF'
# index.html's root-absolute links ("/x", not "//host/x") made relative, so the site works from a subfolder
import re, sys
p = sys.argv[1]
html = open(p, encoding="utf-8").read()
html, n = re.subn(r'(\s(?:href|src|data-gmp-src)=["\'])/(?!/)', r"\1", html)
left = re.findall(r'\s(?:href|src|data-gmp-src|action|poster)=["\']/(?!/)[^"\']*', html)
if left:
    sys.exit("pages: root-absolute links left in index.html: " + ", ".join(left))
open(p, "w", encoding="utf-8").write(html)
print(f"pages: index.html: {n} root-absolute link(s) made relative")
EOF
python3 -I -c 'import json, sys; open(sys.argv[1], "w").write(json.dumps({"version": sys.argv[2], "build": sys.argv[3]}))' \
  "$site/version.json" "$version" "$stamp"
touch "$site/.nojekyll"
copy_database "$database" "$site/Database" || missing "Charlie's database ($database)"
python3 -I - "$site/Database" <<'EOF'
# Database/files.json: the .xml files and each picture's size (gmp-worker.js makes a lazy file of it)
import json, os, sys
d = sys.argv[1]
xml = sorted(n for n in os.listdir(d) if n.endswith(".xml"))
pics = {n: os.path.getsize(os.path.join(d, "pictures", n)) for n in sorted(os.listdir(os.path.join(d, "pictures")))}
json.dump({"xml": xml, "pictures": pics}, open(os.path.join(d, "files.json"), "w"))
print(f"pages: Database: {len(xml)} .xml files, {len(pics)} pictures (fetched when shown)")
EOF
# GMP's handbook (help/) and report pages (reports/<lang>/report -> doku/<lang>/report), as Grt.App.csproj ships them
python3 -I - "$src" "$site" <<'EOF2'
import json, os, shutil, sys
src, site = sys.argv[1], sys.argv[2]
pairs = [(os.path.join(src, "help"), "help")]
for lang in sorted(os.listdir(os.path.join(src, "reports"))):
    if os.path.isdir(os.path.join(src, "reports", lang, "report")):
        pairs.append((os.path.join(src, "reports", lang, "report"), f"doku/{lang}/report"))
sizes = {}
for frm, to in pairs:
    for d, _, names in os.walk(frm):
        for n in sorted(names):
            if n.startswith("."):
                continue
            rel = to + "/" + os.path.relpath(os.path.join(d, n), frm).replace(os.sep, "/")
            os.makedirs(os.path.dirname(os.path.join(site, rel)), exist_ok=True)
            shutil.copyfile(os.path.join(d, n), os.path.join(site, rel))
            sizes[rel] = os.path.getsize(os.path.join(site, rel))
if not any(k.startswith("help/en/") for k in sizes) or "doku/en/report/start.txt" not in sizes:
    sys.exit("pages: no help/en or doku/en/report/start.txt in " + src)
json.dump(dict(sorted(sizes.items())), open(os.path.join(site, "pages.json"), "w"))
print(f"pages: help and report pages: {len(sizes)} files (fetched when read)")
EOF2

# 5. nothing of the secret in the site (only the offending file's path is printed, never the text)
python3 -I "$here/secret-scan.py" "$src/grt-db.secret" "$site"
[ -z "$(find "$site" \( -name '*.gz' -o -name '*.br' \) -print -quit)" ] || die "a .gz/.br file in $site"
say "site $site: $(find "$site" -type f | wc -l | tr -d ' ') files, $(du -sk "$site" | cut -f1) KB"

# 6. the browser test, from a subfolder (http://127.0.0.1:<5171-5179>/browser); the GMP copy's validation loads, and
# GMP's parity manifest of the copy: GMP_PARITY_MANIFEST if set, else made by GMP's generator at the tag
# (a release without it: the newest on GMP's master), else test.mjs skips the menus' check against it
manifest="${GMP_PARITY_MANIFEST:-}"
if [ -z "$manifest" ]; then
  gen="$out/parity-manifest.py"
  if { git -C "$GMP" show "$tag:tools/parity/parity-manifest.py" || git -C "$GMP" show "master:tools/parity/parity-manifest.py"; } >"$gen" 2>/dev/null &&
    python3 -I "$gen" "$src" -o "$out/parity-manifest.json"; then manifest="$out/parity-manifest.json"
  else say "note: no parity manifest (GMP has no tools/parity/parity-manifest.py); test.mjs skips the menus' check against it"
  fi
  rm -f "$gen"
fi
SITE_DIR="$site" GMP_VALIDATION="$src/validation" GMP_PARITY_MANIFEST="$manifest" node "$here/test.mjs" >"$out/test.log" 2>&1 || {
  grep -q '^FAIL  no free port' "$out/test.log" && missing "a free port in ${TEST_PORTS:-5171-5179} for test.mjs ($out/test.log)"
  failed "test.mjs" "$out/test.log"
}
# the update check compared version.json's version with the app's own: they must be the same string
grep -Fq "the check against version.json $version says it's up to date" "$out/test.log" ||
  failed "the app's version isn't $version (version.json)" "$out/test.log"
say "test.mjs: $(grep -c '^ok ' "$out/test.log") checks ok ($out/test.log)"
skip="$(sed -n 's/^skip  firefox (\(.*\))$/\1/p' "$out/test.log")"
[ -z "$skip" ] || say "firefox: skipped ($skip)"
grep -q "^skip  .*parity manifest" "$out/test.log" && say "the menus' check against GMP's parity manifest: skipped (no manifest)"
say "built $site (version $version, stamp $stamp, GMP build $build); not deployed"
