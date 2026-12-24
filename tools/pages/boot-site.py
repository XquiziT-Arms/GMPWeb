#!/usr/bin/env python3
# Makes a laid-out static site (GmpWeb's wwwroot, then src/GmpWeb.Static/web/ over it, and _framework) start through
# boot.js:  boot-site.py SITE_DIR GMP_ROOT VERSION STAMP   (STAMP: the site's build, tools/pages/build.sh)
#   - boot-strings.json: the GMP strings boot.js and sw.js show, in English and in each of GMP's languages where the
#     translation fits the English (GMP's own rule, GuiTranslation.Fits) and doesn't say "GRT";
#   - index.html: gmp-store.js and boot.js before app.js; app.js and the other scripts left unrun
#     (type="text/plain" data-gmp-src), boot.js runs them once GMP has started; "?v=0" becomes "?v=STAMP"; the STAMP
#     in <meta name="gmp-web-build"> too (Help ▸ About shows it);
#   - app.js and js/*.js: "/api/..." URLs become "api/...", so they stay inside the service worker's scope in a site in a
#     subfolder (navigations and new tabs too; fetches would reach it anyway);
#   - locales/: GMP's GUI languages (gmp.<code>.locale, beside the program on the desktop) and their list, locales.json;
#     gmp-worker.js puts them where GuiLanguages looks;
#   - sw.js: its VERSION, the STAMP (the cache per build).
# Every pattern is asserted: a change in GmpWeb's files stops it with a message.
import json
import pathlib
import re
import shutil
import sys
import xml.etree.ElementTree as ET

KEYS = ["App_StartFailed", "PageEdit_SaveFailed", "Web_Starting", "Web_Updating", "Web_OtherTab", "Web_Lacks", "Web_NotRunning"]
MARKS = "{};|\n[]"


def fail(msg):
    sys.exit("boot-site.py: " + msg)


def gmp_id(key):  # GmpTexts.Id
    i = key.find("_")
    return f"GMP_{key[:i]}.k{key[i + 1:]}" if i > 0 else "GMP.k" + key


def fits(en, text):  # GuiTranslation.Fits
    holes = lambda s: sorted(re.findall(r"{[^{}]*}", s))
    return all(en.count(m) == text.count(m) for m in MARKS) and holes(en) == holes(text)


def strings(gmp):
    resx = gmp / "src/Grt.App/Strings.resx"
    english = {d.get("name"): d.findtext("value") or "" for d in ET.parse(resx).getroot().iter("data")}
    missing = [k for k in KEYS if k not in english]
    if missing:
        fail(f"{resx} has no {', '.join(missing)}")
    out = {"en": {k: english[k] for k in KEYS}}
    for f in sorted((gmp / "src/Grt.App/Translations").glob("gmp.*.locale")):
        code = f.name[len("gmp."):-len(".locale")].lower()
        consts = {c.get("name"): c.get("value") or "" for c in ET.parse(f).getroot().iter("constant")}
        got = {}
        for k in KEYS:
            text = consts.get(gmp_id(k))
            if text and text.strip() and fits(english[k], text) and not re.search(r"\bGRT\b", text):
                got[k] = text
        if got:
            out[code] = got
    return out


def main():
    if len(sys.argv) != 5:
        fail("usage: boot-site.py SITE_DIR GMP_ROOT VERSION STAMP")
    site, gmp, version, stamp = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2]), sys.argv[3], sys.argv[4]
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version):
        fail(f"version {version!r}: not n.n.n")
    if not re.fullmatch(r"[A-Za-z0-9._+-]+", stamp) or not stamp.startswith(version + "-"):
        fail(f"stamp {stamp!r}: {version}-..., letters, digits and . _ + - only")
    for f in ["index.html", "app.js", "boot.js", "gmp-store.js", "gmp-worker.js", "sw.js", "_framework/dotnet.js"]:
        if not (site / f).is_file():
            fail(f"{site / f} missing (lay out wwwroot, web/ and _framework first)")

    (site / "boot-strings.json").write_text(json.dumps(strings(gmp), ensure_ascii=False, indent=0), encoding="utf-8")

    index = site / "index.html"
    html = index.read_text(encoding="utf-8")
    tags = re.findall(r'<script src="([^"]+)"></script>', html)
    if not tags or tags[0] != "app.js?v=0":
        fail(f'{index}: expected the scripts to start with <script src="app.js?v=0"></script>, found {tags[:1]}')
    html = re.sub(r'<script src="([^"]+)"></script>', r'<script type="text/plain" data-gmp-src="\1"></script>', html)
    html = html.replace('<script type="text/plain" data-gmp-src="app.js?v=0">',
                        '<script src="gmp-store.js?v=0"></script>\n<script src="boot.js?v=0"></script>\n'
                        '<script type="text/plain" data-gmp-src="app.js?v=0">', 1)
    if "?v=0" not in html:
        fail(f"{index}: no ?v=0 to stamp")
    # the stamp the page's files were built with, for Help ▸ About ("GMP Web <stamp>", js/reports.js)
    if html.count("</title>") != 1:
        fail(f"{index}: expected one </title>")
    html = html.replace("</title>", f'</title>\n<meta name="gmp-web-build" content="{stamp}">', 1)
    index.write_text(html.replace("?v=0", "?v=" + stamp), encoding="utf-8")

    n = 0
    for js in [site / "app.js", *sorted((site / "js").glob("*.js"))]:
        text = js.read_text(encoding="utf-8")
        new, k = re.subn(r'(["`])/api/', r"\1api/", text)
        if re.search(r"""['"`]/api/""", new):
            fail(f"{js}: an /api/ URL in a form this script doesn't rewrite")
        if k:
            js.write_text(new, encoding="utf-8")
        n += k
    if n == 0:
        fail("no /api/ URLs in app.js or js/*.js")

    shipped = sorted((gmp / "src/Grt.App/Translations").glob("gmp.*.locale"))
    if not shipped:
        fail(f"{gmp / 'src/Grt.App/Translations'}: no gmp.*.locale")
    (site / "locales").mkdir(exist_ok=True)
    for f in shipped:
        shutil.copyfile(f, site / "locales" / f.name)
    # each file's size: gmp-worker.js makes a lazy file of it (only the chosen language is downloaded)
    (site / "locales" / "locales.json").write_text(json.dumps({f.name: f.stat().st_size for f in shipped}), encoding="utf-8")

    sw = site / "sw.js"
    text = sw.read_text(encoding="utf-8")
    if text.count("__GMP_VERSION__") != 1:
        fail(f"{sw}: expected one __GMP_VERSION__")
    sw.write_text(text.replace("__GMP_VERSION__", stamp), encoding="utf-8")
    print(f"boot-site.py: {site}: version {version}, stamp {stamp}, {n} /api/ URLs, {len(tags)} scripts deferred, {len(shipped)} languages")


main()
