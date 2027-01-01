"""An agent that is told to restart its server does so only while nobody is on or on the way. In t6, or with a game's run.py: run.py test_agent_restart. The servers have to be started by a Plutainer
that starts them again, and without the proxy: it hands out the agent they have, so nobody else may restart them. Then Plutainer waits 15 seconds for it each time, so this takes some minutes."""
import random, sys, threading, time
import player as t
from link import ADMIN, AsProxy, one, unpack

TIMES, failed, port = 10, [], t.ALPHA[1]; host = {**getattr(t, "AGENTS", {}), **getattr(t, "SERVERS", {})}.get(port); at = (28970, host) if host else (port, "127.0.0.1")
known = t.account if "boiii" in t.__file__ else lambda n: n  # what a server calls them
def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)
def lane():
    end = time.time() + 90
    while time.time() < end:
        try:
            if not one((l := AsProxy(*at, ADMIN, since=(0, 0))).hello, 10): return l
            l.close()
        except OSError: pass
        time.sleep(.3)
    sys.exit("FAIL the server is not back")
def restart():
    l = lane()
    try: return l.ask("agent.restart", b"")[:2]
    except OSError: return 0, "it stopped"
    finally: l.close()
def ready():
    """Not while it loads a map, when it takes nobody."""
    for _ in range(300):
        try:
            if t.ask(port, "status")[0]: return time.sleep(2)
        except Exception: pass
        time.sleep(.3)
def born():
    """Which start of the server this is."""
    l = lane(); l.close(); return one(unpack(one(l.hello, 7, b"")), 2)

ready(); l = lane(); l.close(); check(b"agent.restart" in l.hello.get(5, []), "the server says that it is started again")
t.ask(port, "import", "-", t.blob(5001, 7, "Looker")); check(restart() == (1, "someone is on the way"), "not with somebody on the way")
p = t.Player(5001, t.ALPHA[0], 7); p.run(30, lambda: p.states); p.server_id = t.ident(t.ALPHA); p.run(3); check(restart() == (1, "someone is on"), "nor with somebody on"); t.ask(port, "release", str(known(5001))); time.sleep(1)
was = born(); refused, why = restart(); time.sleep(3); ready(); check(not refused and born() != was, f"but once they have left ({why})")
stopped = thrown_out = 0
for q in range(5100, 5100 + TIMES):  # someone comes at that very moment
    got = {}; blob = t.blob(q, 7, "Looker"); l = lane(); was = born()
    def come():
        try: got["in"] = t.ask(port, "import", "-", blob)[0]
        except Exception: got["in"] = False
    def stop():
        try: got["stop"] = not l.ask("agent.restart", b"")[0]
        except OSError: got["stop"] = True
    first, second = random.sample([threading.Thread(target=come), threading.Thread(target=stop)], 2); first.start(); time.sleep(random.random() * .06); second.start(); first.join(); second.join(); l.close()
    if got["stop"]: time.sleep(3)
    ready(); again = born() != was; stopped += again; thrown_out += got["in"] and again
    if not again: t.ask(port, "release", str(known(q))); time.sleep(.5)
check(not thrown_out, f"nobody whom the server has taken in is thrown out, whenever they come ({thrown_out})"); check(0 < stopped < TIMES, f"which was tried both ways: it stopped {stopped} of {TIMES} times")
print("PASS" if not failed else f"FAIL {len(failed)}")
