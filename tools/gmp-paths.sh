# Where GMP is and which of its files GMP Web is built from (sourced by tools/pages/gmp-src.sh, tools/pages/build.sh,
# tools/package/package.sh and tools/sync/smoke.sh).

# Grt.App and everything its build reads, and what the smoke test reads (validation/ is not in every copy of GMP).
GMP_PATHS=(src help reports LICENSE NOTICE Directory.Build.props Directory.Build.targets global.json validation/loads validation/ref)

# find_gmp DIR: GMP's checkout for a GMP Web in DIR (a full path): the nearest folder named GRT or GRTMultiPlatform
# beside DIR or beside one of the folders above it, so a git worktree finds the same one. None: GRT beside DIR.
find_gmp() {
  local d=$1 n
  while [ "$d" != / ] && [ "$d" != . ]; do
    d=$(dirname "$d")
    for n in GRT GRTMultiPlatform; do
      if [ -f "${d%/}/$n/src/Grt.App/Grt.App.csproj" ]; then echo "${d%/}/$n"; return 0; fi
    done
  done
  echo "$(dirname "$1")/GRT"
}

# gmp_database GMP: the shipped database (the plain Database folder GMP ships): $GMP_DATABASE, else GMP's
# git-ignored bundled-database (GMP's packaging/grtmultiplatform/fetch-database.sh fills it). It is only ever copied
# into dist/ (git-ignored) or a scratch folder, never into GMP Web's tree.
gmp_database() { echo "${GMP_DATABASE:-$1/bundled-database}"; }

# copy_database FROM TO: the database files of FROM (its .xml files and pictures/*.jpg, nothing else lying there) into
# the new folder TO, as GMP's package.sh ships them; fails without FROM/propellant.xml (GMP's ReloadingDb.HasPlainFiles)
copy_database() {
  local from=$1 to=$2 f
  [ -s "$from/propellant.xml" ] || { echo "missing $from/propellant.xml (Charlie's Database folder: set GMP_DATABASE, or run GMP's packaging/grtmultiplatform/fetch-database.sh)" >&2; return 1; }
  mkdir -p "$to/pictures" || return 1
  for f in "$from"/*.xml; do cp "$f" "$to/" || return 1; done
  if [ -d "$from/pictures" ]; then
    find "$from/pictures" -maxdepth 1 -type f -name '*.jpg' -exec cp {} "$to/pictures/" \; || return 1
  fi
}
