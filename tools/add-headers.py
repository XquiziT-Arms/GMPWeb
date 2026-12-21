"""Adds our copyright header (GMP's, tools/add-headers.py there) to every .cs, .js, .mjs, .css and .html file under
src/ and tests/ that lacks it.

Run from anywhere:  python3 -I tools/add-headers.py          (adds headers, lists the files it changed)
                    python3 -I tools/add-headers.py --check  (changes nothing; exit 1 if a file lacks the header)
Re-running is safe: a file that has the header is left as it is. Skipped: obj/, bin/, TestResults/, node_modules/ and
generated files (*.Designer.cs, *.g.cs, *.g.i.cs). The header goes after a #! line or an HTML doctype.
Tests: python3 -I tools/test_add_headers.py
"""
import os
import sys

NOTE = 'Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.'
ROOTS = ('src', 'tests')
SKIP_DIRS = {'obj', 'bin', 'TestResults', 'node_modules'}
GENERATED = ('.Designer.cs', '.g.cs', '.g.i.cs')
# extension: (comment start, comment end, a blank line after it)
STYLES = {'.cs': ('// ', '', True), '.js': ('// ', '', True), '.mjs': ('// ', '', True),
          '.css': ('/* ', ' */', True), '.html': ('<!-- ', ' -->', False)}
BOM = '﻿'


def style(path):
    return STYLES.get(os.path.splitext(path)[1])


def wanted(rel):
    name = os.path.basename(rel)
    return style(name) is not None and not name.endswith(GENERATED)


def files(repo):
    for root in ROOTS:
        for d, dirs, names in os.walk(os.path.join(repo, root)):
            dirs[:] = sorted(x for x in dirs if x not in SKIP_DIRS)
            for n in sorted(names):
                rel = os.path.relpath(os.path.join(d, n), repo)
                if wanted(rel):
                    yield rel


def with_header(path, text):
    """The text with the header added, or None if it has it already. Keeps a BOM and the line ending; a #! line or an
    HTML doctype stays first."""
    if NOTE in text:
        return None
    bom = BOM if text.startswith(BOM) else ''
    body = text[len(bom):]
    nl = '\r\n' if '\r\n' in body else '\n'
    start, end, blank = style(path)
    line = start + NOTE + end + nl + (nl if blank else '')
    first = ''
    if body.startswith('#!') or body.lower().startswith('<!doctype'):
        cut = body.find('\n') + 1 or len(body)
        first, body = body[:cut], body[cut:]
        if not first.endswith('\n'):
            first += nl
    return bom + first + line + body


def run(repo, check=False):
    """Returns the repo-relative paths that lacked the header (and now have it, unless check)."""
    changed = []
    for rel in files(repo):
        full = os.path.join(repo, rel)
        with open(full, encoding='utf-8', newline='') as f:
            new = with_header(rel, f.read())
        if new is None:
            continue
        changed.append(rel)
        if not check:
            with open(full, 'w', encoding='utf-8', newline='') as f:
                f.write(new)
    return changed


def main(argv):
    check = '--check' in argv
    repo = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    changed = run(repo, check)
    for rel in changed:
        print(('missing: ' if check else 'added: ') + rel)
    print(f'{len(changed)} file(s) {"lack the header" if check else "changed"}')
    return 1 if check and changed else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
