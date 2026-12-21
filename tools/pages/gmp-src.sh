#!/bin/bash
# GMP's source for the static build: tools/pages/gmp-src.sh [tag]   (default: the pinned tag in sync/gmp-version)
# Extracts GMP_PATHS (tools/gmp-paths.sh) at the tag out of GMP's git (git archive; $GMP, else the GMP checkout beside
# this one) into dist/gmp-src/<tag>/ and copies
# grt-db.secret next to them, so GmpWeb.Static, its tests and build.sh build with GmpRoot there and a browser-wasm
# restore never writes into GMP's checkout. Prints the folder. An existing copy of the tag is kept while it is of the
# same commit and GMP_PATHS (both in its .complete), else made again; the secret is copied again on every run (build.sh
# removes it when it ends).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd -P)"
web="$(cd "$here/../.." && pwd -P)"
. "$web/tools/gmp-paths.sh"   # GMP_PATHS, find_gmp
GMP="${GMP:-$(find_gmp "$web")}"
tag="${1:-$(tr -d '[:space:]' <"$web/sync/gmp-version")}"
git -C "$GMP" rev-parse -q --verify "$tag^{commit}" >/dev/null || { echo "no tag $tag in $GMP" >&2; exit 1; }
# GRT's DB passphrase (compiled in by GMP's src/Grt.DbCodec/GrtSecret.targets); without it the app can't open the DB
secret="${GrtDbSecretFile:-$GMP/grt-db.secret}"
[ -s "$secret" ] || { echo "missing $secret (the passphrase of Gordon's Reloading Tool's database; not published, see README.md)" >&2; exit 1; }
out="$web/dist/gmp-src/$tag"
paths=()   # those this GMP has at the tag: its public copy has no validation/loads
for p in "${GMP_PATHS[@]}"; do if git -C "$GMP" cat-file -e "$tag:$p" 2>/dev/null; then paths+=("$p"); fi; done
want="$(git -C "$GMP" rev-parse "$tag^{commit}") ${paths[*]}"   # what the copy is of: a moved tag or path list redoes it
if [ "$(cat "$out/.complete" 2>/dev/null)" != "$want" ]; then
  rm -rf "${out:?}"
  mkdir -p "$out"
  git -C "$GMP" archive --format=tar "$tag" -- "${paths[@]}" | tar -x -C "$out"
  printf '%s\n' "$want" > "$out/.complete"
fi
cp "$secret" "$out/grt-db.secret"
chmod 600 "$out/grt-db.secret"
echo "$out"
