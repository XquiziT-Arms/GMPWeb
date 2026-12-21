# Spike workaround for the .NET 10.0.14 MT runtime in a Web Worker: DOTNET.setup copies its ENVIRONMENT_IS_WORKER
# override before the runtime fills it in, so in a classic worker emscripten marks the runtime's own (UI) thread as
# "not the main thread" and mono runs the pthread hooks on it. Read the override after initializeReplacements.
# (And can_block for that thread, below:, "Third part"; the fourth is tools/pages/fix-proxying.py.)
import sys, glob
assert glob.glob(sys.argv[1] + '/dotnet.native.*.js'), 'no dotnet.native.*.js in ' + sys.argv[1]
for f in glob.glob(sys.argv[1] + '/dotnet.native.*.js'):
    s = open(f).read()
    a = "  ENVIRONMENT_IS_WORKER = dotnet_replacements.ENVIRONMENT_IS_WORKER;\n  Module.__dotnet_runtime.initializeReplacements(dotnet_replacements);\n"
    b = "  Module.__dotnet_runtime.initializeReplacements(dotnet_replacements);\n  ENVIRONMENT_IS_WORKER = dotnet_replacements.ENVIRONMENT_IS_WORKER;\n"
    if b not in s:
        assert s.count(a) == 1, 'pattern not found in ' + f
        s = s.replace(a, b); print('patched', f)
    else: print('already patched', f)
    # The runtime's own thread in a worker is set up as one that may block (Atomics.wait): a lock wait there then stops
    # it running the file calls the other threads proxy to it, and one that holds the lock waits on such a call (GMP's
    # start hung about one time in ten). Busy-wait there as on a page's main thread, which runs them while it waits.
    c = "/*can_block=*/ !ENVIRONMENT_IS_WEB,"
    if c in s:
        assert s.count(c) == 1, 'can_block pattern found more than once in ' + f
        s = s.replace(c, "/*can_block=*/ 0,"); print('patched can_block in', f)
    else:
        assert "/*can_block=*/ 0," in s, 'can_block pattern not found in ' + f
        print('can_block already patched', f)
    open(f, 'w').write(s)

# Firefox: the jiterpreter compiles its traces from a Uint8Array view of the (shared) wasm heap; Firefox's
# WebAssembly.Module rejects SharedArrayBuffer-backed views ("first argument must be an ArrayBuffer or typed array"),
# so every trace fails and code stays in the slow interpreter. Copy the bytes into a plain buffer first.
import re
assert glob.glob(sys.argv[1] + '/dotnet.runtime.*.js'), 'no dotnet.runtime.*.js in ' + sys.argv[1]
for f in glob.glob(sys.argv[1] + '/dotnet.runtime.*.js'):
    s = open(f).read()
    if 'new WebAssembly.Module(new Uint8Array(' in s: print('already patched', f); continue
    s2, n = re.subn(r'new WebAssembly\.Module\((\w+)\)', r'new WebAssembly.Module(new Uint8Array(\1))', s)
    assert n == 3, 'expected 3 WebAssembly.Module calls in %s, found %d' % (f, n)
    open(f, 'w').write(s2); print('patched', n, 'calls in', f)
