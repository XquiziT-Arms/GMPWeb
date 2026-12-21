# GMP Web

GMP Web is GRTMultiPlatform (GMP) in a web browser. GMP is a program for Windows, macOS and Linux that calculates
rifle and pistol loads and reads the load files of Gordon's Reloading Tool. A small ASP.NET Core server runs GMP's own
engine, so every number matches GMP. The browser only gets what's on screen.

**Use it in your browser: https://xquizit-arms.github.io/GMPWeb/** (nothing to install). That version runs GMP's
engine inside the browser itself, so your loads stay on your computer and nothing is sent anywhere.

Its results are calculations, not load data: check every load against a published source and work up from its start charge.

## Build

You need GMP's source in a folder named `GRT` beside this one (or pass its path: `-p:GmpRoot=<folder>/`), at the
version in `sync/gmp-version`, and the .NET SDK in `global.json`.

Gordon's Reloading Tool's database ships as GMP's does: Charlie's Database folder (plain files, kept up to
date by Charlie; GordonsReloadingTool.db itself is not shipped). `tools/package/package.sh` and `tools/pages/build.sh`
copy it from GMP's git-ignored `bundled-database` (GMP's `packaging/grtmultiplatform/fetch-database.sh` fills it; or set
`GMP_DATABASE` to the folder) and stop without it; it is never committed here. The passphrase GMP opens an imported
GordonsReloadingTool.db with (`grt-db.secret`) is not included either; both scripts stop when it is missing. The powder
pictures are John Perry's, in the public domain; never use them to identify an unknown powder.

## Run

```sh
source ../GRT/tools/dotnet-env.sh
dotnet run --project src/GmpWeb                 # http://localhost:5080, this computer only
dotnet run --project src/GmpWeb -- --lan        # also reachable from the home network
```

Options:

| Option | Default |
|---|---|
| `--port <n>` | 5080 |
| `--lan` | off (listen on localhost only) |
| `--loads <folder>` | the folder chosen in File ▸ Loads folder… (remembered in the user's settings folder, `GMP Web/loads-folder.txt`; used from the next start, on this computer only, not with `--lan` or `--host`), else `~/Documents/GMP Web loads` (created if missing; an older `~/Documents/GRT-Web-UI loads` is used while it's the only one). `--loads` wins over the chosen folder |
| `--db <file>` | as GMP: the copy Extras ▸ Edit database made (in the user database folder), else the `Database` folder beside the program, else `~/Projects/GRT/GordonsReloadingTool.db`. Takes a GordonsReloadingTool.db or a Database folder |
| `--open` | off (open the page in the default browser once the server listens; the start scripts pass it) |
| `--host <name>` | none (the domain name a reverse proxy in front sends as the Host, e.g. `gmp.example.org`; other names are refused) |
| `--userdb <folder>` | GMP's own user database folder (your powders, bullets, …), as GMP's `--userdb` |
| `--selftest` | off (GMP's self test of this build, without starting the server: computes the load given or a new one, opens the DB, reads the user database, lays out the default report and its PDF, checks the page's files; prints counts only and exits 0 ok, 1 failed, 2 usage. Takes `--db`, `--userdb`, `--loads` and one load) |
| `<file> …` | none (loads or projects to open after the last session, as GMP's file arguments; they go on the recent list) |
| `--token <password>` | none (a password every browser must type once, at `/login`; at least 12 characters. Better set as the environment variable `GMPWEB_TOKEN`, which other users of the computer can't read in the process list. See Privacy) |

## Package

`tools/package/package.sh [rid...]` (default `win-x64`; also `osx-arm64`, `osx-x64`, `linux-x64`) writes
`dist/GMP Web <GMP version> <rid> <date>.zip`: a self-contained build with `Start GMP Web.cmd` (or `start-gmp-web.sh`),
a README for the user, LICENSE, NOTICE and Charlie's `Database` folder beside `GmpWeb.exe` (GordonsReloadingTool.db
is never shipped).

The site carries the same Database folder: the page reads its XML files at start and each powder picture only when it
is shown (the service worker keeps what was fetched). A GordonsReloadingTool.db imported in the browser comes first, as
in GMP; one that can't be read is dropped with a notice.

`tools/pages/build.sh` builds and tests the browser-only site (`src/GmpWeb.Static`: GMP as WebAssembly, no server) in
`dist/pages/`. It needs Chrome, Node and Python 3 too; the top of the script lists the steps.

## What it does

- Open loads from the loads folder and its subfolders (listed as `subfolder/name`), upload a `.grtload`, or start a new load. Save as `subfolder/name` puts a load into a subfolder.
- The three input grids, as in GMP: edit values, choices and check boxes; folded rows; unlock;
  GMP's measured ✓ (red / orange / green); click a unit to change it; Metric / Imperial / Default.
- Choose a caliber, projectile or powder from Gordon's Reloading Tool's database plus GMP's user database on this computer
  (projectiles filtered by diameter, like GMP).
- GMP's field assistants (★ next to a field): powder mass, initial pressure, projectile tail, ladder
  steps, effective cross section with the bore picture, temperature coefficients, gas-leakage editor,
  UBCS chart, friction and bullet-material info.
- Results: summary headline (the markup from "Choose which results are shown…"), warnings, loading
  ladder, and the chart (pressure left axis, velocity right, Travel or Time, Pmax bands, markers,
  compared loads, v/p/e/t/x readout on hover).
- Cartridge drawing pane (Cartridge | Chamber, dimension lines, values table, zoom) and the appendix
  tabs under the results: notes, measurement ladders, pictures, shot groups.
- Extras: unit converter, burn rate chart, parametric powder search, black powder calculator,
  optimal barrel time (OBT, with a calibrated copy saved to the loads folder), ballistic calculator,
  gun database (apply a gun to the load).
- Reports (Load Data ▸ Report, page editor, print to PDF through the browser), the handbook (F1),
  Doku syntax and About.
- Undo / redo, Save to the loads folder, Download the `.grtload`.
- Tool states (converter, black powder, OBT, ballistic, powder search, result values) persist in
  `gmp-web-prefs.json` next to the loads.

## Licence

GMP Web is under GMP's licence, the GNU General Public License v3.0 only (`LICENSE`). `NOTICE` says what it covers:
GMP's NOTICE applies to all of GMP Web (credits, what the GPL does not cover, components), and GMP Web adds its own
components. The package, the static site (`LICENSE.txt`, `NOTICE.txt`) and Help ▸ About carry GMP Web's NOTICE
followed by GMP's. Our source files carry GMP's copyright header: `python3 -I tools/add-headers.py` adds it to new files
(`--check` lists the ones without it).

## Privacy

- The server never sends an imported GordonsReloadingTool.db or its key to the browser (the shipped Database folder is
  plain files, in the package and the site alike).
- There is no login unless you set a password. With `--lan` and no password, anyone on the home network can use it.
  Don't forward the port.
- To ask for a password, start the server with the environment variable `GMPWEB_TOKEN` set (or `--token`), e.g.
  `GMPWEB_TOKEN='a long passphrase' dotnet run --project src/GmpWeb -- --lan`. Each browser then types it once at
  `/login` and gets a login cookie (HttpOnly, SameSite=Strict, Secure over https) for 30 days; `/logout` drops it, and
  a new password logs every browser out. The server never prints the password. Without a password set, nothing changes.
- `--host` without a password relies on the proxy in front to check who comes in. Never put GMP Web on the internet with neither.
- Uploaded files go to a temp folder. An unchanged load closes after 8 hours idle; one with changes is kept, and after
  7 days idle it is saved as a recovered copy (beside its file, or in the loads folder's `Recovered` folder) and closed. At most 50 loads are open at once.

## Layout

- `src/GmpWeb/Program.cs`: options and the HTTP API
- `src/GmpWeb/LoadSession.cs`: one open load (GMP's view model), plus the session store
- `src/GmpWeb/StateJson.cs`: what the page draws, as JSON
- `src/GmpWeb/WebDialogs.cs`: answers GMP's dialogs for the web
- `src/GmpWeb/wwwroot/`: the page (plain HTML, CSS and JS, no build step)

## Tests

GMP Web is built from a fixed GMP version, the tag in `sync/gmp-version` (`parity/parity-map.json` says where each of GMP's
features is in GMP Web). `tools/sync/smoke.sh` smoke-tests a build (`dotnet build src/GmpWeb` first): every sample load
with a reference result has its peak pressure and muzzle velocity within 1 % of Gordon's Reloading Tool's, every
registered tool opens, and the page opens a load with no script errors.

The smoke test, the golden tests and `tests/GmpWeb.Static.Tests` need Charlie's Database folder (GMP's
`bundled-database`, or its path in `GMP_DATABASE`) and GMP's sample loads (`validation/`); the tests of an imported
GordonsReloadingTool.db use a synthetic one, as GMP's own tests do. The sample
loads are people's own and are not in GMP's public repository.

Golden tests: `tests/GmpWeb.Golden.Tests` drives GMP's own view models and GMP Web's HTTP API (hosted in-process) through the same steps and compares what both show, number for number and text for text: every validation load (opened, units button, a smaller charge, the next ladder row) and the tools (powder mass, ladder, powder temperature, bulk density, black powder, OBT, ballistic calculator, powder search, powder calibration). They build against a copy of GMP's files with its database passphrase, never GMP's checkout (a restore would write into it), and take about two minutes:

```sh
tools/pages/gmp-src.sh                       # dist/gmp-src/<pinned tag>/, with grt-db.secret
source ../GRT/tools/dotnet-env.sh
dotnet test tests/GmpWeb.Golden.Tests -p:GmpRoot=$PWD/dist/gmp-src/$(cat sync/gmp-version)/
```
