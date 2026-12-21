"""Checks GMP's parity manifest against GMP Web's parity map.

GMP's release writes parity-manifest.json (tools/parity/parity-manifest.py in GMP): every command, main-window menu item,
toolbar button, key binding, tab-menu item, Cmd_/Menu_ text key and window. parity/parity-map.json says where each one
lives in GMP Web:

  menu:<Menu_X|toolbar|tab>[/<key>...]  an item of GMP's MenuModel that GMP Web shows: the menus are the
                       manifest's Menu_ keys, and the last key (or its entry's command) is filled in wwwroot js
  tool:<name>          a tool registered with Tools.Register("<name>", ...)
  route:<METHOD> <path> an /api route (MapGet/MapPost/MapDelete/MapPut; /api may be left out)
  generic:<how>        served by a generic layer (free text)
  na:<why>             not applicable in a browser (free text)
  todo:<why>           a known gap (free text)

An entry the manifest marks desktopOnly (MenuModel: no such item in a browser) is na unless the map says otherwise.
Exit 1 with a list when the manifest has any other id the map lacks, or the map has a bad target. Map ids the manifest no
longer has are only warned about. Usage: parity-check.py MANIFEST MAP --web WEB_TREE [-o UNMAPPED.txt]

parity-check.py --added OLD_MAP NEW_MAP prints each id NEW_MAP maps to na: or todo: that OLD_MAP didn't (sync.sh
logs what an unattended session gave up on).
"""
import argparse
import json
import os
import re
import sys

FREE = ('generic', 'na', 'todo')
DESKTOP = 'na:desktop only (desktopOnly in GMP\'s MenuModel)'


def read_tree(web, exts):
    out = []
    for base, dirs, files in os.walk(os.path.join(web, 'src')):
        dirs[:] = [d for d in dirs if d not in ('bin', 'obj', 'node_modules')]
        for f in files:
            if f.endswith(exts):
                with open(os.path.join(base, f), encoding='utf-8', errors='replace') as fh:
                    out.append(fh.read())
    return '\n'.join(out)


def describe(e):
    bits = [e.get('kind', '?')]
    for k in ('key', 'command', 'parameter', 'class', 'file'):
        if e.get(k):
            bits.append(f'{k}={e[k]}')
    if e.get('path'):
        bits.append('path=' + '/'.join(e['path']))
    g = e.get('gesture')
    if isinstance(g, dict) and g.get('default'):
        bits.append('gesture=' + g['default'])
    return ', '.join(bits)


def added(old, new):
    o = json.load(open(old, encoding='utf-8')).get('map', {})
    n = json.load(open(new, encoding='utf-8')).get('map', {})
    for i, t in sorted(n.items()):
        if t and t.partition(':')[0] in ('na', 'todo') and o.get(i) != t:
            print(f'{i} -> {t}')
    return 0


def main():
    if sys.argv[1:2] == ['--added']:
        if len(sys.argv) != 4:
            sys.exit('usage: parity-check.py --added OLD_MAP NEW_MAP')
        return added(sys.argv[2], sys.argv[3])
    ap = argparse.ArgumentParser()
    ap.add_argument('manifest')
    ap.add_argument('map')
    ap.add_argument('--web', required=True)
    ap.add_argument('-o', dest='out')
    a = ap.parse_args()

    entries = json.load(open(a.manifest, encoding='utf-8'))['entries']
    m = json.load(open(a.map, encoding='utf-8'))
    if m.get('schema') != 1:
        sys.exit(f'parity-check: {a.map}: schema {m.get("schema")!r}, expected 1')
    m = m['map']
    ids = {e['id']: e for e in entries}
    m = {i: t for i, t in m.items()} | {i: DESKTOP for i, e in ids.items() if e.get('desktopOnly') and not m.get(i)}
    menus = {e['path'][0] for e in entries if e.get('kind') == 'menu' and e.get('path')} | {'toolbar', 'tab'}

    cs = read_tree(a.web, ('.cs',))
    js = read_tree(a.web, ('.js', '.mjs'))
    tools = set(re.findall(r'Register(?:<[^>]*>)?\("([^"]+)"', cs))
    routes = {(v.upper(), p) for v, p in re.findall(r'\.Map(Get|Post|Delete|Put)\("([^"]*)"', cs)}

    def word(w):
        return re.search(r'(?<![\w$])' + re.escape(w) + r'(?![\w$])', js) is not None

    def bad(target):
        kind, sep, rest = target.partition(':')
        if not sep or not rest.strip():
            return 'no target after the prefix'
        if kind in FREE:
            return None
        if kind == 'menu':
            parts = rest.split('/')
            if parts[0] not in menus:
                return f'menu "{parts[0]}" is not one of {sorted(menus)}'
            if len(parts) == 1:
                return None
            item = ids.get(f'{parts[0]}:{"/".join(parts[1:])}' if parts[0] in ('toolbar', 'tab') else target) or {}
            if item.get('desktopOnly'):
                return f'{target} is desktopOnly in GMP\'s MenuModel'
            if word(parts[-1]) or (item.get('command') and word(item['command'])):
                return None
            # a model sub-menu: app.js shows it when one of its items is filled
            if any(i.startswith(target + '/') and i.count('/') == target.count('/') + 1 and not bad(i) for i in ids):
                return None
            return f'"{parts[-1]}" is not in wwwroot js'
        if kind == 'tool':
            return None if rest in tools else f'no Register("{rest}") in src'
        if kind == 'route':
            verb, _, path = rest.partition(' ')
            path = path[4:] if path.startswith('/api/') else path
            return None if (verb.upper(), path) in routes else f'no Map{verb.title()}("{path}") in src'
        return f'unknown prefix "{kind}" (menu, tool, route, generic, na, todo)'

    unmapped = [i for i in ids if not m.get(i)]
    wrong = [(i, t, why) for i, t in sorted(m.items()) if i in ids and t and (why := bad(t))]
    stale = sorted(set(m) - set(ids))

    lines = []
    if unmapped:
        lines.append(f'{len(unmapped)} manifest entr{"y" if len(unmapped) == 1 else "ies"} not in parity/parity-map.json:')
        lines += [f'  {i}  ({describe(ids[i])})' for i in sorted(unmapped)]
    if wrong:
        lines.append(f'{len(wrong)} map target{"" if len(wrong) == 1 else "s"} not found in GMP Web:')
        lines += [f'  {i} -> {t}: {why}' for i, t, why in wrong]
    if a.out:
        with open(a.out, 'w', encoding='utf-8') as fh:
            fh.write('\n'.join(lines) + ('\n' if lines else ''))

    count = {}
    for i in ids:
        k = (m.get(i) or '').partition(':')[0]
        count[k] = count.get(k, 0) + 1
    summary = ', '.join(f'{k} {count[k]}' for k in ('menu', 'tool', 'route', 'generic', 'na', 'todo') if k in count)
    for i in stale:
        print(f'parity-check: warning: {i} is mapped but GMP no longer has it', file=sys.stderr)
    if lines:
        print('\n'.join(lines))
        print(f'parity-check: FAILED ({len(ids)} entries; {summary})')
        return 1
    print(f'parity-check: ok, {len(ids)} entries mapped ({summary})')
    return 0


if __name__ == '__main__':
    sys.exit(main())
