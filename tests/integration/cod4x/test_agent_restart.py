"""An agent that is told to restart its server does so only while nobody is on or on the way: run.py test_agent_restart. As the others here, and the servers have to be started by a Plutainer that starts them again. Without the proxy, as it hands out the agent they have, so that nobody else may restart them."""
import random, struct, threading, time
import player as t
from link import ADMIN, AsProxy, one, text

failed = []
def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)
def lane():
    end = time.time() + 60
    while time.time() < end:
        try:
            if not one((l := AsProxy(28970, t.game_address(t.ALPHA)[0], ADMIN, since=(0, 0))).hello, 10): return l
            l.close()
        except OSError: pass
        time.sleep(.3)
    raise SystemExit("the server is not back")
def restart():
    l = lane()
    try: return l.ask("agent.restart", b"")[:2]
    except OSError: return 0, "it stopped"
    finally: l.close()
def ready():
    for _ in range(100):
        try: t.ident(t.ALPHA); return time.sleep(1)
        except Exception: time.sleep(.3)

ready(); said = one(lane().hello, 14); check(any(c == b"agent.restart" for c in lane().hello.get(5, [])), "the server says that it is started again")
t.ask(t.ALPHA[1], "import", "-", t.blob(5001, 7, "Looker")); check(restart() == (1, "someone is on the way"), "not with somebody on the way")
p = t.Player(5001, t.ALPHA[0], 7); p.run(20, lambda: p.states); p.server_id = t.ident(t.ALPHA); p.run(3); check(restart() == (1, "someone is on"), "nor with somebody on"); t.ask(t.ALPHA[1], "release", "5001"); time.sleep(1)
done, why = restart(); check(not done, f"but once they have left ({why})"); time.sleep(1); ready(); lost = both = refused = 0
for q in range(5100, 5110):  # someone comes at that very moment
    got = {}; blob = t.blob(q, 7, "Looker"); l = lane()
    def come():
        try: got["in"] = t.ask(t.ALPHA[1], "import", "-", blob)[0]
        except Exception: got["in"] = False
    def stop():
        try: got["stop"] = l.ask("agent.restart", b"")[0] == 0
        except OSError: got["stop"] = True
    first, second = random.sample([threading.Thread(target=come), threading.Thread(target=stop)], 2); first.start(); time.sleep(random.random() * .06); second.start(); first.join(); second.join()
    both += got["in"] and got["stop"]; refused += not got["stop"]
    if got["stop"]: time.sleep(1)
    ready(); t.ask(t.ALPHA[1], "release", str(q)); time.sleep(.5)
check(not both, f"nobody whom the server has taken in is thrown out, whenever they come (it stopped {10 - refused} of 10 times)")
print("PASS" if not failed else f"FAIL {len(failed)}")
