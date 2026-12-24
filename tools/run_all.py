"""Every test, one after another: run_all.py [part of a name ...]"""
import subprocess, sys, time
from stack import GATEWAY, PREFIX
AGENT, GAME = 28975, 28963
from stack import O
TESTS = [["test_arrival.py", str(O + AGENT), str(O + GAME), GATEWAY], ["test_switching.py", GATEWAY, "30", "3"], ["test_admin.py", GATEWAY], ["test_admin_view.py", GATEWAY],
         ["test_rejoin.py", GATEWAY], ["test_identity.py"], ["test_api.py"], ["test_scripts.py"], ["test_groups.py"], *[["test_failures.py", c, GATEWAY] for c in ("full", "hang", "freeze", "crash", "kill")], ["test_restart.py"]]
from test_admin_common import rcon
for port in (28961, 28962, 28963): rcon(O + port, "scr_dm_timelimit 0")  # no map changes in the middle of a test
bad = 0
for test in TESTS:
    if sys.argv[1:] and not any(w in " ".join(test) for w in sys.argv[1:]): continue
    for n in range(8):  # a test may have killed it, and T4 does not always start
        if "Up" in subprocess.run(["docker", "ps", "-a", "--filter", f"name={PREFIX}-bravo", "--format", "{{.Status}}"], capture_output=True, text=True).stdout: break
        subprocess.run(["./start-server", "bravo"], capture_output=True)
    begin = time.time(); r = subprocess.run([sys.executable, "-u", *test], capture_output=True, text=True); lines = r.stdout.splitlines()
    failed = [l for l in lines if l.startswith("FAIL")] or (["no result"] if r.returncode else [])
    bad += bool(failed); print("FAIL" if failed else "PASS", *test[:2] if test[0] == "test_failures.py" else test[:1], f"{sum(l.startswith('PASS') for l in lines)} checks, {time.time() - begin:.0f}s", *failed, r.stderr[-300:] if failed else "", flush=True)
    time.sleep(5)  # for the last test's players to be forgotten
sys.exit(bool(bad))
