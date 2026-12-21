# GMP's SqliteImage declares sqlite3_deserialize, sqlite3_serialize and sqlite3_malloc64 with unsigned arguments,
# SQLitePCLRaw with signed ones. The .NET 10.0.14 wasm P/Invoke table generator writes a C prototype for each, and C
# refuses two prototypes of one function. Both are one wasm signature (i32/i64 either way), so keep the first.
import re, sys
f = sys.argv[1]
lines = open(f).read().split('\n')
proto = re.compile(r'^\w[\w *]*[ *](\w+) \(.*\);$')
seen, out, dropped, head = set(), [], [], True
for line in lines:
    head = head and not line.startswith('static ')   # the prototypes come before the first table
    m = head and proto.match(line)
    if m and m.group(1) in seen:
        dropped.append(m.group(1))
        continue
    if m: seen.add(m.group(1))
    out.append(line)
assert seen, 'no prototypes in ' + f
if dropped:
    open(f, 'w').write('\n'.join(out))
    print('dropped second prototypes of', ', '.join(dropped), 'in', f)
