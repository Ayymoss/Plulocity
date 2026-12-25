"""Can one Black Ops III (Ezz BOIII) server take a player over from another, mid-game?

An emulated player, straight to the servers of deploy/test/boiii, without the proxy. Run it in that folder with
the .env loaded and tests/integration/support on PYTHONPATH.
"""
import random
from player import *
from player import ask

q = random.randrange(1000, 30000); failed = []


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)


def enter(p, server):
    p.run(20, lambda: p.states > p.seen); print("  map state:", p.states > p.seen, p.log[-3:], me(server, q)); p.server_id = ident(server); p.run(1)
    p.server_id ^= 8; p.run(.5); p.server_id ^= 8; p.run(2); m = me(server, q); print("  then:", m, "has", p.reliable); return bool(m) and m["state"] == "5"


print("import:", ask(ALPHA[1], "import", payload=blob(q, 7, "Traveller"))[:2]); p = Player(q, ALPHA[0], 7); p.seen = 0
check(enter(p, ALPHA), "in the game on alpha"); p.run(5); before = me(ALPHA, q); print("roster:", ask(ALPHA[1], "roster")[1:])
check(before and int(before["ack"]) == p.reliable > 0 and not p.unreadable, "each reads what the other says")
ok, text, state = ask(ALPHA[1], "export", str(account(q))); print("export:", ok, text, len(state))
p.seen = p.states; print("import:", ask(BRAVO[1], "import", payload=state)[:2]); p.go(BRAVO[0]); two = enter(p, BRAVO); print("release:", ask(ALPHA[1], "release", str(account(q)))[:2]); p.run(5); after = me(BRAVO, q)
print("before", before, "\nafter ", after); check(two and after and after["state"] == "5" and int(after["out"]) > int(before["out"]), "taken over by bravo mid-game"); check(int(after["ack"]) == p.reliable and not p.unreadable, "still reading each other")
print("roster:", ask(BRAVO[1], "roster")[1:]); ask(BRAVO[1], "release", str(account(q))); print("PASS" if not failed else f"FAIL {len(failed)}")
