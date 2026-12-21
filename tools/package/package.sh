#!/bin/bash
# GMP Web as a zip that runs on its own: what users download.
# Usage: tools/package/package.sh [rid...]   default: win-x64   (also osx-arm64, osx-x64, linux-x64)
# Output: dist/GMP Web <GMP version> <rid> <date>.zip (dist/ is git-ignored). The database ships as GMP's does:
# a tester's Database folder (plain files) beside GmpWeb, copied from $GMP_DATABASE, else GMP's git-ignored
# bundled-database (tools/gmp-paths.sh gmp_database); GordonsReloadingTool.db itself is never shipped.
# GMP is the pinned tag (sync/gmp-version) out of GMP's git (tools/pages/gmp-src.sh), never GMP's working tree; a
# caller that has its own copy of GMP's files sets GmpRoot (and GrtDbSecretFile). Either way the zip is named after the
# pin, so a GMP whose version isn't the pin's is refused.
set -euo pipefail
# physical paths: ~/Projects is a symlink, and one GMP project named two ways is built twice at once (the copies clean each other)
here="$(cd "$(dirname "$0")" && pwd -P)"
web="$(cd "$here/../.." && pwd -P)"
tag="$(tr -d '[:space:]' <"$web/sync/gmp-version")"; ver="${tag#v}"
if [ -n "${GmpRoot:-}" ]; then gmp="$(cd "$GmpRoot" && pwd -P)"
else
  # gmp-src.sh copies the secret next to GMP's source; that copy goes when this ends, however it ends
  trap 'rm -f "$web/dist/gmp-src/$tag/grt-db.secret"' EXIT
  gmp="$("$here/../pages/gmp-src.sh" "$tag")"
fi
# GMP's .NET (the SDK in global.json): a copy of GMP's files may lack its tools/, then GMP's checkout has it
. "$web/tools/gmp-paths.sh"
if [ -f "$gmp/tools/dotnet-env.sh" ]; then source "$gmp/tools/dotnet-env.sh"; else source "$(find_gmp "$web")/tools/dotnet-env.sh"; fi
# A tester's database, from GMP's checkout (a copy of GMP's files made by git archive has none)
database="$(gmp_database "$(find_gmp "$web")")"
[ -s "$database/propellant.xml" ] || { echo "missing $database/propellant.xml (Charlie's Database folder: set GMP_DATABASE, or run GMP's packaging/grtmultiplatform/fetch-database.sh)" >&2; exit 1; }
# GRT's DB passphrase, compiled in scrambled by GMP's src/Grt.DbCodec/GrtSecret.targets. Without it the build still
# succeeds but can't open the DB, so refuse. A GmpRoot made by git archive has no copy: the caller sets GrtDbSecretFile.
secret="${GrtDbSecretFile:-$gmp/grt-db.secret}"
[ -s "$secret" ] || { echo "missing $secret (the passphrase of Gordon's Reloading Tool's database; not published, see README.md)" >&2; exit 1; }
gmp_ver="$(dotnet msbuild "$gmp/src/Grt.App/Grt.App.csproj" -getProperty:Version)"
[ "$gmp_ver" = "$ver" ] || { echo "GMP in $gmp is $gmp_ver, not the pinned $ver (sync/gmp-version)" >&2; exit 1; }
day="$(date +%Y-%m-%d)"
out="$web/dist"
if [ $# -gt 0 ]; then rids=("$@"); else rids=(win-x64); fi
mkdir -p "$out"
for rid in "${rids[@]}"; do
  stage="$out/stage-$rid"
  app="$stage/GMP Web"
  rm -rf "${stage:?}"
  dotnet publish "$web/src/GmpWeb" -c Release -r "$rid" --self-contained -p:DebugType=none \
    -p:GmpRoot="$gmp/" -p:GrtDbSecretFile="$secret" -o "$app" \
    >"$out/publish-$rid.log" || { tail -20 "$out/publish-$rid.log" >&2; exit 1; }
  # the GMP desktop program comes along with the project reference; GMP Web only uses its libraries
  rm -f "$app/GRTMultiPlatform" "$app/GRTMultiPlatform.exe"
  case "$rid" in
    win-*) sed 's/$/\r/' "$here/Start GMP Web.cmd" >"$app/Start GMP Web.cmd"
           sed 's/$/\r/' "$here/README.txt" >"$app/README.txt" ;;
    *)     cp "$here/start-gmp-web.sh" "$app/start-gmp-web.sh"; chmod +x "$app/start-gmp-web.sh"
           cp "$here/README.txt" "$app/README.txt" ;;
  esac
  # the database GMP ships (AppArgs.ShippedDbPath: the Database folder beside the program), found by AppState.DatabasePath
  copy_database "$database" "$app/Database"
  # GPL-3.0 (GMP's licence): the licence and the NOTICEs travel with every copy, GMP Web's NOTICE then GMP's
  cp "$web/LICENSE" "$app/LICENSE.txt"
  { cat "$web/NOTICE"; printf '\n\n'; cat "$gmp/NOTICE"; } >"$app/NOTICE.txt"
  if find "$app" -iname 'GordonsReloadingTool.db' -o -iname 'grt-db.secret' | grep -q .; then
    echo "the DB or its secret file landed in the package" >&2; exit 1
  fi
  zip_path="$out/GMP Web $ver $rid $day.zip"
  rm -f "$zip_path"
  (cd "$stage" && zip -qry "$zip_path" "GMP Web")
  rm -rf "${stage:?}" "$out/publish-$rid.log"
  echo "$zip_path"
done
