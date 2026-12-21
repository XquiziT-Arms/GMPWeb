# GMP Web's static build: no file under SITE may hold grt-db.secret's text or be named grt-db.secret or like a database or
# a load (*.db, *.db-journal, *.db-wal, *.db-shm, *.sqlite, *.grtload, *.gmpload; any case)
#   python3 -I tools/pages/secret-scan.py SECRET SITE      (tools/pages/build.sh runs it on the site it builds)
# Tests: python3 -I tools/pages/test_secret_scan.py
# The text is looked for as GrtSecret.targets reads it (Latin-1, line ends trimmed) and in UTF-16 (LE and BE), plus its
# UTF-8 reading if it is UTF-8, and as base64 (standard and URL-safe, at each of the three alignments) and hex. A file of
# any name that starts like a database is refused too: SQLite's "SQLite format 3\0", or the header Gordon's Reloading
# Tool's encrypted database keeps in clear (1 KB pages, 12 reserved bytes: bytes 16-23). Only the offending file's path is
# printed, never the text; exit 1 when one is found.
import base64, os, re, sys
raw = open(sys.argv[1], "rb").read()
text = raw.decode("latin-1").rstrip("\r\n")
if not text:
    sys.exit("pages: grt-db.secret is empty")
needles = {text.encode("latin-1"), text.encode("utf-16-le"), text.encode("utf-16-be")}
try:  # a UTF-8 file: its characters in UTF-16 too
    u = raw.decode("utf-8").rstrip("\r\n")
    needles |= {u.encode("utf-8"), u.encode("utf-16-le"), u.encode("utf-16-be")}
except UnicodeDecodeError:
    pass


def encoded(b):
    """B's base64 as it appears inside a longer base64 text, whatever B's offset there: the characters that depend on B
    alone, for each of the three alignments; and B's hex."""
    out = {b.hex().encode(), b.hex().upper().encode()}
    for pad in range(3):
        s = base64.b64encode(b"\0" * pad + b)
        start = (pad * 4 + 2) // 3          # characters that still mix in the padding
        end = len(s) - (-(pad + len(b)) % 3 and 4)   # the last group may mix in what follows
        if end - start >= 16:
            core = s[start:end]
            out |= {core, core.replace(b"+", b"-").replace(b"/", b"_")}
    return out


for x in list(needles):
    needles |= encoded(x)
SQLITE = b"SQLite format 3\0"
ENCRYPTED = re.compile(rb"\x04\x00[\x01\x02][\x01\x02]\x0c\x40\x20\x20")


def database(data):
    return data.startswith(SQLITE) or (len(data) >= 1024 and len(data) % 1024 == 0 and ENCRYPTED.fullmatch(data[16:24]) is not None)

NAMES = (".db", ".db-journal", ".db-wal", ".db-shm", ".sqlite", ".grtload", ".gmpload")
bad, n = [], 0
for root, dirs, files in os.walk(sys.argv[2]):
    for name in files:
        path = os.path.join(root, name)
        n += 1
        if name.lower() == "grt-db.secret" or name.lower().endswith(NAMES):
            bad.append(path + ": a file the site must not have")
            continue
        data = open(path, "rb").read()
        if database(data):
            bad.append(path + ": a database, whatever its name")
        elif any(x in data for x in needles):
            bad.append(path + ": holds grt-db.secret's text")
for b in bad:
    print("pages: " + b, file=sys.stderr)
if bad:
    sys.exit(f"pages: secret scan failed ({len(bad)} file(s))")
print(f"pages: secret scan: {n} files, none holds grt-db.secret's text or is named grt-db.secret or {', '.join('*' + x for x in NAMES)}")
