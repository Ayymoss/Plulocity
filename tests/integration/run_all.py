#!/usr/bin/env python3
"""Runs the tests, spread over every test stack there is: run_all.py [part of a name ...]

Tests in one stack run one after another. A stack takes the next test when it is done.
"""
import glob, os, subprocess, sys, threading, time

HERE = os.path.dirname(os.path.abspath(__file__))
STACKS = sorted(d for d in glob.glob(os.path.join(os.path.dirname(HERE), "test[0-9]*")) if os.path.exists(d + "/.env"))
# Longest first, so that no stack is left with a long one at the end.
TESTS = [["test_api.py"], ["test_restart.py", "restart", "crash"], ["test_restart.py", "switching", "killed"], ["test_groups.py"], ["test_restart.py", "rolling", "impostor"],
         ["test_rejoin.py", "{GATEWAY}"], ["test_tools.py", "{GATEWAY}"], ["test_failures.py", "freeze", "{GATEWAY}"], ["test_people.py"], ["test_log.py"], ["test_scripts.py"], ["test_admin.py", "{GATEWAY}"],
         ["test_switching.py", "{GATEWAY}", "30", "3"], ["test_arrival.py", "{AGENT}", "{GAME}", "{GATEWAY}"], ["test_failures.py", "hang", "{GATEWAY}"], ["test_failures.py", "pause", "{GATEWAY}"],
         ["test_failures.py", "crash", "{GATEWAY}"], ["test_failures.py", "quit", "{GATEWAY}"], ["test_identity.py"], ["test_failures.py", "kill", "{GATEWAY}"], ["test_failures.py", "full", "{GATEWAY}"],
         *(["test_flood.py", "{GATEWAY}", case] for case in ("queries", "logins", "address", "repeated")),
         *(["test_malformed.py", "{GATEWAY}", case] for case in ("claims", "packets", "names", "player", "admin"))]

def environment(stack):
    env = dict(l.strip().split("=", 1) for l in open(stack + "/.env") if "=" in l); offset = int(env["STACK_OFFSET"])
    env |= {"GATEWAY": env["STACK_GATEWAY"], "AGENT": str(28975 + offset), "GAME": str(28963 + offset), "PYTHONPATH": HERE + "/support"}
    return env

def start_missing(stack, env):
    """A test may have killed a server, and T4 does not always start."""
    for name in ("alpha", "bravo", "charlie"):
        for _ in range(8):
            if "Up" in subprocess.run(["docker", "ps", "-a", "--filter", f"name=^{env['STACK_PREFIX']}-{name}$", "--format", "{{.Status}}"], capture_output=True, text=True).stdout: break
            subprocess.run(["./start-server", name], cwd=stack, capture_output=True)

def work(stack):
    env = environment(stack); start_missing(stack, env); everything = {**os.environ, **env}
    # No map changes in the middle of a test.
    subprocess.run([sys.executable, "-c", "from rcon import rcon; from stack import O\nfor port in (28961, 28962, 28963): rcon(O + port, 'scr_dm_timelimit 0')"], cwd=stack, env=everything)
    while True:
        with lock:
            test = waiting.pop(0) if waiting else None
        if test is None: return start_missing(stack, env)  # leave it whole for whoever comes next
        start_missing(stack, env); begin = time.time()
        r = subprocess.run([sys.executable, "-u", f"{HERE}/{test[0]}", *(a.format(**env) for a in test[1:])], cwd=stack, env=everything, capture_output=True, text=True); lines = r.stdout.splitlines()
        failed = [l for l in lines if l.startswith("FAIL")] or (["no result"] if r.returncode else [])
        with lock:
            results.append(not failed)
            print("FAIL" if failed else "PASS", test[0].removesuffix(".py"), *(a for a in test[1:] if a.isalpha()), f"- {sum(l.startswith('PASS') for l in lines)} checks, {time.time() - begin:.0f}s, {os.path.basename(stack)}", *("\n     " + f[:400] for f in failed), *(["\n     " + r.stderr[-400:]] if failed and r.stderr else []), flush=True)
        time.sleep(5)  # for the last test's players to be forgotten

lock, results = threading.Lock(), []
waiting = [t for t in TESTS if not sys.argv[1:] or any(w in " ".join(t) for w in sys.argv[1:])]; total = len(waiting); begin = time.time()
if not STACKS: sys.exit("no test stacks: see deploy/test/make-test-stack")
threads = [threading.Thread(target=work, args=(s,)) for s in STACKS]
for t in threads: t.start()
for t in threads: t.join()
print(f"{sum(results)} of {total} passed in {time.time() - begin:.0f}s on {len(STACKS)} stacks"); sys.exit(sum(results) != total)
