# Emscripten 3.1.56's proxying.c (the threaded runtime's cross-thread calls), copied from the SDK and patched, linked in
# place of libc's: python3 -I fix-proxying.py <emscripten> <out folder> (writes proxying.c and its private headers there).
# A thread that busy-waits (the runtime's own thread: fix-native.py's can_block) runs its queued calls while it waits.
# do_proxy holds the system queue's lock while it allocates a thread's first queue; if malloc has to wait there, the
# waiting runs the queued calls, which take that same lock: the thread waits on itself (GMP's start hung about one
# time in five, at the first JS promise handed to .NET). So do_proxy sets the queue's recursion guard while it runs.
import os, sys
# the patch is for this version only: another one (an SDK update) stops the build until it is checked again
version = open(os.path.join(sys.argv[1], 'emscripten-version.txt')).read().strip().strip('"')
assert version == '3.1.56', 'fix-proxying.py is for emscripten 3.1.56, the SDK has ' + version + ': check the patch again'
lib, out = os.path.join(sys.argv[1], 'system', 'lib'), sys.argv[2]
src = os.path.join(lib, 'pthread', 'proxying.c')
s = open(src).read()

def rep(a, b):
    global s
    assert s.count(a) == 1, 'pattern not found in ' + src + ': ' + a.splitlines()[0]
    s = s.replace(a, b)

guard = "  static _Thread_local int executing_system_queue = 0;\n"
rep(guard, "")
rep("void emscripten_proxy_execute_queue(em_proxying_queue* q) {\n",
    "static _Thread_local int executing_system_queue = 0;\n\nvoid emscripten_proxy_execute_queue(em_proxying_queue* q) {\n")
rep("""static int do_proxy(em_proxying_queue* q, pthread_t target_thread, task t) {
  assert(q != NULL);
  pthread_mutex_lock(&q->mutex);
  em_task_queue* tasks = get_or_add_tasks_for_thread(q, target_thread);
  pthread_mutex_unlock(&q->mutex);
  if (tasks == NULL) {
    return 0;
  }

  return em_task_queue_send(tasks, t);
}
""", """static int do_proxy(em_proxying_queue* q, pthread_t target_thread, task t) {
  assert(q != NULL);
  // GMP Web: no queued calls run from a wait in here (they would take q->mutex, or the target queue's lock, held here)
  int guard = q == &system_proxying_queue && !executing_system_queue;
  if (guard) {
    executing_system_queue = 1;
  }
  pthread_mutex_lock(&q->mutex);
  em_task_queue* tasks = get_or_add_tasks_for_thread(q, target_thread);
  pthread_mutex_unlock(&q->mutex);
  int sent = tasks != NULL && em_task_queue_send(tasks, t);
  if (guard) {
    executing_system_queue = 0;
  }
  return sent;
}
""")
# as musl's src/include/features.h, which libc's own build has first on its include path
rep("#include <assert.h>\n", '#define hidden __attribute__((__visibility__("hidden")))\n#include <assert.h>\n')

# the private headers it includes, beside it (so no include folders: musl's internal one would shadow others' headers)
files = {'proxying.c': s}
for h in ['pthread/em_task_queue.h', 'pthread/thread_mailbox.h', 'pthread/threading_internal.h',
          'libc/musl/src/internal/proxying_notification_state.h']:
    files[os.path.basename(h)] = open(os.path.join(lib, h)).read().replace('#include <em_task_queue.h>', '#include "em_task_queue.h"')
os.makedirs(out, exist_ok=True)
for name, text in files.items():
    path = os.path.join(out, name)
    if not os.path.exists(path) or open(path).read() != text:   # unchanged: no new compile
        open(path, 'w').write(text)
print('patched', src, 'into', out)
