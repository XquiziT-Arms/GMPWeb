#!/bin/bash
# Threaded SQLite for the static build: tools/pages/sqlite.sh
# SQLitePCLRaw's browser e_sqlite3.a has no shared memory, so the threaded wasm link refuses it. This downloads the
# SQLite amalgamation pinned below into dist/cache/ (nothing of it is committed), checks its SHA3-256 and writes
# dist/cache/e_sqlite3.c, which GmpWeb.Static.csproj compiles in its place. Prints that file. Safe to run again.
# To move to a newer SQLite: change VER, YEAR and SHA3 to the line for sqlite-amalgamation-*.zip on
# https://sqlite.org/download.html (after "PRODUCT,").
set -euo pipefail
VER=3540100   # 3.54.1
YEAR=2026
SHA3=92281c86e2957f9b9305890f9ac04204caa7b677cc868dc326d942689df28e30
here="$(cd "$(dirname "$0")" && pwd -P)"
cache="$(cd "$here/../.." && pwd -P)/dist/cache"
name="sqlite-amalgamation-$VER"
out="$cache/e_sqlite3.c"
if [ ! -f "$cache/$name/sqlite3.c" ] || ! grep -q "$name/sqlite3.c" "$out" 2>/dev/null; then
  mkdir -p "$cache"
  zip="$cache/$name.zip"
  if [ ! -f "$zip" ]; then
    curl -sSfL --max-time 300 --retry 3 -o "$zip.part" "https://sqlite.org/$YEAR/$name.zip"
    mv "$zip.part" "$zip"
  fi
  got="$(python3 -I -c 'import hashlib, sys; print(hashlib.sha3_256(open(sys.argv[1], "rb").read()).hexdigest())' "$zip")"
  [ "$got" = "$SHA3" ] || { rm -f "$zip"; echo "$name.zip: SHA3-256 $got, expected $SHA3" >&2; exit 1; }
  rm -rf "${cache:?}/$name"
  unzip -q -o "$zip" "$name/sqlite3.c" "$name/sqlite3.h" "$name/sqlite3ext.h" -d "$cache"
  # Options follow SQLitePCLRaw's e_sqlite3 build; linked under the module name e_sqlite3 its P/Invokes use.
  cat >"$out" <<EOF
/* SQLite amalgamation $VER built for multithreaded wasm (written by tools/pages/sqlite.sh). */
#define SQLITE_THREADSAFE 1
#define SQLITE_ENABLE_COLUMN_METADATA 1
#define SQLITE_ENABLE_FTS3_PARENTHESIS 1
#define SQLITE_ENABLE_FTS4 1
#define SQLITE_ENABLE_FTS5 1
#define SQLITE_ENABLE_MATH_FUNCTIONS 1
#define SQLITE_ENABLE_RTREE 1
#define SQLITE_ENABLE_SNAPSHOT 1
#define SQLITE_DEFAULT_FOREIGN_KEYS 1
#include "$name/sqlite3.c"
EOF
fi
echo "$out"
