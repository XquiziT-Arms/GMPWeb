#!/bin/bash
# Smoke test of a built GMP Web (dotnet build first):  tools/sync/smoke.sh [WEB_DIR] [GMP_DIR]
#   WEB_DIR  the GMP Web checkout or worktree whose bin/ to run (default: this one)
#   GMP_DIR  the GMP files it was built against, for validation/loads and validation/ref (default: $GmpRoot, else the GMP
#            checkout beside this one; GMP's public copy has no validation/loads)
# Starts the server on a free port with a scratch HOME (GMP's user database, session and recent files are never the
# real ones) and a scratch loads folder holding every validation load, then runs smoke.mjs against it: every load that
# has a validation/ref result, every registered tool, the page. SMOKE_LOADS="000 ...;001 ..." (names
# without .grtload, ;-separated) checks only those loads. The database: GMP_DB (a GordonsReloadingTool.db or a Database
# folder), else a tester's Database folder as GMP ships it (GMP_DATABASE, else GMP's git-ignored bundled-database).
set -u
here=$(cd "$(dirname "$0")" && pwd)
WEB=${1:-$(cd "$here/../.." && pwd)}
. "$here/../gmp-paths.sh"
GMP=${GMP:-$(find_gmp "$(cd "$here/../.." && pwd -P)")}
GMPDIR=${2:-${GmpRoot:-$GMP}}
DB=${GMP_DB:-$(gmp_database "$GMP")}
DLL=$WEB/src/GmpWeb/bin/Debug/net10.0/GmpWeb.dll
LOADS=()
[ -z "${SMOKE_LOADS:-}" ] || IFS=';' read -r -a LOADS <<< "$SMOKE_LOADS"

[ -f "$DLL" ] || { echo "FAIL  no build at $DLL (run dotnet build src/GmpWeb first)"; exit 1; }
[ -f "$DB" ] || [ -s "$DB/propellant.xml" ] || { echo "FAIL  no GMP database at $DB"; exit 1; }
NODE=$(command -v node || ls -d "$HOME"/.nvm/versions/node/*/bin/node 2>/dev/null | sort -V | tail -1)
[ -x "$NODE" ] || { echo "FAIL  node not found"; exit 1; }

tmp=$(mktemp -d "${TMPDIR:-/tmp}/gmpweb-smoke.XXXXXX")
mkdir "$tmp/home" "$tmp/loads"
cp "$GMPDIR"/validation/loads/*.grtload "$tmp/loads/" || { echo "FAIL  no validation loads in $GMPDIR/validation/loads"; rm -rf "$tmp"; exit 1; }
for l in ${LOADS[@]+"${LOADS[@]}"}; do
  [ -f "$tmp/loads/$l.grtload" ] || { echo "FAIL  validation load missing: $l"; rm -rf "$tmp"; exit 1; }
done
# One User line of H4350 in the scratch Kolbe powders file, for the list's Add / Delete / Use checks
case "$(uname -s)" in Darwin) cfg="$tmp/home/Library/Application Support";; *) cfg="$tmp/home/.config";; esac
mkdir -p "$cfg/GRTMultiPlatform" && cat > "$cfg/GRTMultiPlatform/bnp1-powders.json" <<'JSON'
{"Version":2,"Lines":{"hodgdon|h4350":[{"Base":"Single","Ba":0.9,"Source":"user","FittedFrom":null,"Date":"2026-12-01T00:00:00","Id":"a1","Name":"Smoke line"}]}}
JSON
port=$(/usr/bin/python3 -I -c 'import socket; s = socket.socket(); s.bind(("localhost", 0)); print(s.getsockname()[1])')

HOME=$tmp/home /usr/bin/env -u XDG_CONFIG_HOME dotnet "$DLL" --port "$port" --loads "$tmp/loads" --db "$DB" > "$tmp/server.log" 2>&1 &
server=$!
"$NODE" "$here/smoke.mjs" "$port" "$GMPDIR/validation" ${LOADS[@]+"${LOADS[@]}"}
rc=$?
kill "$server" 2>/dev/null; wait "$server" 2>/dev/null
if [ "$rc" != 0 ]; then echo "--- server log (last 40 lines)"; tail -40 "$tmp/server.log"; fi
rm -rf "$tmp"
exit $rc
