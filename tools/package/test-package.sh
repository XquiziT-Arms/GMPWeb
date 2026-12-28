#!/bin/bash
# Tests tools/pages/gmp-src.sh (GMP's source at a tag) and tools/package/package.sh (the zip) on copies of them, in a
# temporary folder: a fake GMP repo whose working tree is ahead of its tags, a fake grt-db.secret, and dotnet stubbed
# (msbuild reads the fake Grt.App's <Version>; publish records the GmpRoot it was given), so nothing real is built.
#   tools/package/test-package.sh        prints each check; exits 1 when one fails
set -u
here=$(cd "$(dirname "$0")" && pwd -P); real=$(cd "$here/../.." && pwd -P)
T=$(mktemp -d "${TMPDIR:-/tmp}/gmp-web-package-test.XXXXXX"); T=$(cd "$T" && pwd -P)
trap 'rm -rf "$T"' EXIT
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1 GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=test@example.org \
  GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=test@example.org
fail=0
check() { if eval "$2"; then echo "ok   $1"; else echo "FAIL $1"; fail=1; fi; }
app() { mkdir -p "$G/src/Grt.App"; printf '<Project><PropertyGroup><Version>%s</Version></PropertyGroup></Project>\n' "$1" \
  > "$G/src/Grt.App/Grt.App.csproj"; }

# fake GMP next to GMP Web (as ../GRT): v0.1.1, then v0.1.2, then uncommitted work towards 0.1.3
G=$T/GRT; mkdir -p "$G/tools" "$G/help" "$G/reports" "$G/validation/loads" "$G/validation/ref" "$T/stub"
for f in NOTICE LICENSE Directory.Build.props Directory.Build.targets global.json help/a reports/a validation/loads/a \
  validation/ref/a; do echo "GMP $f" > "$G/$f"; done
printf 'export PATH="%s:$PATH"\n' "$T/stub" > "$G/tools/dotnet-env.sh"
app 0.1.1; git -C "$G" init -q -b master && git -C "$G" add -A && git -C "$G" commit -qm one && git -C "$G" tag v0.1.1
app 0.1.2; git -C "$G" commit -qam two && git -C "$G" tag v0.1.2
app 0.1.3
echo not-the-real-secret > "$T/secret"; export GrtDbSecretFile=$T/secret
# GMP Web's scripts, pinned at v0.1.2, gmp-src.sh pointed at the fake GMP
W=$T/web; mkdir -p "$W/tools/pages" "$W/tools/package" "$W/sync"
cp "$real/tools/gmp-paths.sh" "$W/tools/"; cp "$real/tools/package/"* "$W/tools/package/"
sed "s|^GMP=.*|GMP=$G|" "$real/tools/pages/gmp-src.sh" > "$W/tools/pages/gmp-src.sh"; chmod +x "$W"/tools/*/*.sh
echo "GMP Web NOTICE" > "$W/NOTICE"; echo "LICENSE" > "$W/LICENSE"; echo v0.1.2 > "$W/sync/gmp-version"
cat > "$T/stub/dotnet" <<EOF
#!/bin/bash
case "\$1" in
  msbuild) sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' "\$2" ;;
  publish) for a; do case "\$a" in -p:GmpRoot=*) echo "\${a#-p:GmpRoot=}" > "$T/published-with" ;; esac; done
           while [ \$# -gt 0 ]; do [ "\$1" = -o ] && { mkdir -p "\$2"; echo app > "\$2/GmpWeb.dll"; }; shift; done ;;
  *) exit 1 ;;
esac
EOF
chmod +x "$T/stub/dotnet"
src=$W/dist/gmp-src/v0.1.2

echo "gmp-src.sh"
out=$("$W/tools/pages/gmp-src.sh"); rc=$?
check "it extracts the pinned tag" '[ "$rc" = 0 ] && [ "$out" = "$src" ] && grep -q ">0.1.2<" "$src/src/Grt.App/Grt.App.csproj"'
touch "$src/kept"; "$W/tools/pages/gmp-src.sh" >/dev/null
check "a copy of the same commit is kept" '[ -e "$src/kept" ]'
git -C "$G" tag -f v0.1.2 v0.1.1 >/dev/null; "$W/tools/pages/gmp-src.sh" >/dev/null
check "a moved tag makes it again" '[ ! -e "$src/kept" ] && grep -q ">0.1.1<" "$src/src/Grt.App/Grt.App.csproj"'
git -C "$G" tag -f v0.1.2 master >/dev/null; "$W/tools/pages/gmp-src.sh" >/dev/null; touch "$src/kept"
sed -i.bak 's|^GMP_PATHS=(src |GMP_PATHS=(src tools |' "$W/tools/gmp-paths.sh"; "$W/tools/pages/gmp-src.sh" >/dev/null
check "another path list makes it again" '[ ! -e "$src/kept" ] && [ -f "$src/tools/dotnet-env.sh" ]'
rm -f "$src/grt-db.secret"

echo "package.sh"
zip=$("$W/tools/package/package.sh" linux-x64 2>"$T/err"); rc=$?
check "it packages the pinned tag, not GMP's working tree" '[ "$rc" = 0 ] && [ "$(cat "$T/published-with")" = "$src/" ]'
check "the zip is named after the pin" '[ -f "$zip" ] && case "$zip" in *"GMP Web 0.1.2 linux-x64 "*) true ;; *) false ;; esac'
check "the secret's copy is gone after" '[ ! -e "$src/grt-db.secret" ]'
echo v0.1.1 > "$W/sync/gmp-version"; rm -f "$T/published-with"
GmpRoot="$G/" "$W/tools/package/package.sh" linux-x64 >/dev/null 2>"$T/err"; rc=$?
check "a GmpRoot of another version is refused" '[ "$rc" = 1 ] && grep -q "is 0.1.3, not the pinned 0.1.1" "$T/err" && [ ! -e "$T/published-with" ]'
mkdir -p "$T/pkg" && git -C "$G" archive v0.1.1 | tar -x -C "$T/pkg" && mkdir -p "$T/pkg/tools" &&
  cp "$G/tools/dotnet-env.sh" "$T/pkg/tools/"   # as a package build against an extract needs it
zip=$(GmpRoot="$T/pkg/" "$W/tools/package/package.sh" linux-x64 2>"$T/err"); rc=$?
check "a GmpRoot at the pin (the test server's) is packaged" '[ "$rc" = 0 ] && [ "$(cat "$T/published-with")" = "$T/pkg/" ] && [ -f "$zip" ]'

[ "$fail" = 0 ] && echo "all passed" || echo "some failed"
exit "$fail"
