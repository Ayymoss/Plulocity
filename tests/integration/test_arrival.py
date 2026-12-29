"""Arrival with clashing map ids: test_arrival.py AGENT_PORT GAME_PORT SOURCE_IP"""
import re, sys, time
from fake_player import FakePlayer, ask, blob

agent, game, source = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3]
current = int(re.search(r"server_id=(\w+)", ask(agent, "status")[1])[1], 16)
failed = 0

def slot(qport):
    m = re.search(rf"slot=\d+ state=(\d) qport={qport} .*?reliable=(\d+)/(\d+) fragments=\d+ arriving=(\d)", ask(agent, "status")[1])
    return tuple(map(int, m.groups())) if m else None

def run(name, qport, old_id, drop=False, crowd=0, loads=0):
    global failed
    ok, text, _ = ask(agent, "import", payload=blob(qport, old_id, source))
    p = FakePlayer(("127.0.0.1", game), qport, old_id)
    held = drop
    end = time.time() + 7
    while ok and not p.gamestates and time.time() < end:
        p.send()
        before = len(p.log)
        p.receive(drop_gamestate=held)
        if held and any("dropped" in l for l in p.log[before:]):
            held = False
            # Others joining queue commands for this player, right after the loss.
            for i in range(crowd): ask(agent, "import", payload=blob(qport + 100 + i, 0x77, source))
            if crowd: p.reliable = slot(qport)[1]  # it receives and confirms those, still without a map
    if loads: time.sleep(loads); p.receive()  # says nothing meanwhile, and then reads all that has come
    state, sequence, _, arriving = slot(qport) or (None,) * 4
    held_back = state == 3 and arriving == 1
    # A real client now takes the id and command number from the map state.
    p.server_id, p.reliable = current, sequence or 0
    for _ in range(3 + 60 * bool(loads)): p.send(); p.receive()
    state2, _, _, arriving2 = slot(qport) or (None,) * 4
    good = ok and p.gamestates == 1 and held_back and state2 in (3, 4) and arriving2 == 0
    failed += not good
    print("PASS" if good else "FAIL", name, f"old={old_id:02x} current={current:02x}", text, [l for l in p.log if "statResponse" not in l],
          f"before ack: state={state} arriving={arriving}; after: state={state2} arriving={arriving2}")
    for q in [qport, *range(qport + 100, qport + 100 + crowd)]: ask(agent, "release", str(q))

run("different id     ", 5001, current ^ 0x70)
run("same high nibble ", 5002, current ^ 0x01)
run("identical id     ", 5003, current)
run("identical, map state lost", 5004, current, drop=True)
run("lost, then more commands ", 5005, current ^ 0x01, drop=True, crowd=4)
run("identical, loads for long", 5006, current, loads=8)
sys.exit(bool(failed))
