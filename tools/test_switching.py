"""Mass switching through the live proxy: test_switching.py SOURCE_IP [PLAYERS] [ROUNDS]"""
from stack import GATEWAY, O, PREFIX
import random, sys, time
from bot_player import Bot, Crowd, ask, blob, slots

source, count, rounds = sys.argv[1], int(sys.argv[2]) if len(sys.argv) > 2 else 30, int(sys.argv[3]) if len(sys.argv) > 3 else 4
AGENT = {"alpha": (O + 28971), "bravo": (O + 28972), "charlie": (O + 28975)}; MAP = {"alpha": "mp_castle", "bravo": "mp_airfield", "charlie": "mp_makin"}
NEXT = {"alpha": "bravo", "bravo": "charlie", "charlie": "alpha"}
base = random.randrange(1000, 30000)  # new ids, so runs never look like one player returning
crowd, where, failures = Crowd(), {}, 0
try:
    for i in range(count):
        q = base + i
        ok, text, _ = ask(AGENT["alpha"], "import", payload=blob(q, 0x07, source, name=f"Bot{i}"))
        if not ok: print("import", i, text); failures += 1; continue
        b = Bot(f"Bot{i}", q, ("127.0.0.1", (O + 28950)), server_id=0x07); crowd.add(b); where[q] = "alpha"
        crowd.run(0.03)
    def active(): return all(b.feed is not None or b.dead for b in crowd.bots)
    print("joined in", crowd.run(10, active)); crowd.run(1)
    states = slots(AGENT["alpha"]); print("active on alpha:", sum(states.get(b.qport) == 4 for b in crowd.bots), "/", len(crowd.bots))
    for r in range(rounds):
        # Spread out over the first two rounds, then everyone moves at once.
        movers = crowd.bots[: count * 2 // 3] if r == 0 else crowd.bots[: count // 3] if r == 1 else crowd.bots
        for b in crowd.bots: b.longest_gap = 0
        for b in movers:
            where[b.qport] = NEXT[where[b.qport]]
            b.before = b.maps; b.say_command(f"server {where[b.qport]}")
        took = crowd.run(8, lambda: all(b.maps > b.before or b.dead for b in movers) and active()); crowd.run(1)
        now = {s: slots(a) for s, a in AGENT.items()}
        good = [b for b in crowd.bots if not b.dead and now[where[b.qport]].get(b.qport) == 4 and b.map == MAP[where[b.qport]]]
        both = [b.qport for b in crowd.bots if sum(now[s].get(b.qport, 0) > 1 for s in now) > 1]
        failures += len(crowd.bots) - len(good) + len(both)
        print(f"round {r}: {len(movers)} at once, correct {len(good)}/{len(crowd.bots)}, all done in {took and round(took, 2)}s, longest silence {max(b.longest_gap for b in crowd.bots):.2f}s, on both {both}")
        for b in crowd.bots:
            if b not in good:
                detail = [part for x in AGENT.values() for part in ask(x, "status")[1].split("|") if f"qport={b.qport} " in part]
                print("  server side:", detail, "client side:", dict(id=b.server_id, ack=b.acknowledge, reliable=b.reliable, in_map=b.feed is not None, sent=b.sequence, parts=len(b.parts), last=round(time.time() - b.last_packet, 1)))
                print("  bad", b.name, "want", where[b.qport], "map", b.map, "dead", b.dead, {s: now[s].get(b.qport) for s in now})
                where[b.qport] = next((s for s in now if now[s].get(b.qport) == 4), where[b.qport])
    errors = [e for b in crowd.bots for e in b.errors]; print("protocol errors:", len(errors), sorted(set(errors)))
finally:
    for b in crowd.bots:
        for a in AGENT.values(): ask(a, "release", str(b.qport))
print("PASS" if not failures else f"FAIL {failures}")
