"""Can one Black Ops II server take a player over from another, mid-game?

An emulated player, straight to the servers of deploy/test/t6, without the proxy. Run it in that folder with
the .env loaded and tests/integration/support on PYTHONPATH. A header with nothing after it crashes T5, so every
packet has a body.
"""
import random, re, time
from fake_player import ask
from player import *
q = random.randrange(1000, 30000); print("alpha:", ask(ALPHA[1], "status")[:2]); print("bravo:", ask(BRAVO[1], "status")[:2])
def enter(p, server):
    p.run(10, lambda: p.states > p.seen); print("  map state:", p.states > p.seen, p.log[-3:], me(server, q)); p.server_id = ident(server); m = me(server, q); p.reliable = int(m["rel"]) if m else 0; p.run(1); p.server_id ^= 8; p.run(.5); p.server_id ^= 8; p.run(2); m = me(server, q); print("  then:", m); return bool(m) and m["state"] == "5"
print("import:", ask(ALPHA[1], "import", payload=blob(q, 7, "Traveller"))[:2]); p = Player(q, ALPHA[0], 7); p.seen = 0
one = enter(p, ALPHA); print("PASS" if one else "FAIL", "in the game on alpha")
p.run(5); before = me(ALPHA, q); n = p.packets; print("roster:", ask(ALPHA[1], "roster")[2])
ok, text, state = ask(ALPHA[1], "export", str(q)); print("export:", ok, text, len(state))
p.seen = p.states; ok2, text2, _ = ask(BRAVO[1], "import", payload=state); print("import:", ok2, text2); p.go(BRAVO[0]); two = enter(p, BRAVO); print("release:", ask(ALPHA[1], "release", str(q))[:2]); p.run(5); after = me(BRAVO, q)
print("before", before, "\nafter ", after); print("PASS" if two and after["state"] == "5" and int(after["out"]) > int(before["out"]) else "FAIL", "taken over by bravo mid-game"); print("roster:", ask(BRAVO[1], "roster")[1:])
ask(BRAVO[1], "release", str(q))
