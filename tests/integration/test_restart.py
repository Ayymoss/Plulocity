"""Players stay on while the proxy or the servers are replaced: test_restart.py [restart|crash|switching|impostor|rolling ...]"""
import random, socket, struct, subprocess, sys, threading, time
from stack import GATEWAY, O, PREFIX
from bot_player import Bot, Crowd, ask, blob, slots
from link import Tool

AGENT = {"alpha": O + 28971, "bravo": O + 28972, "charlie": O + 28975}; MAP = {"alpha": "mp_castle", "bravo": "mp_airfield", "charlie": "mp_makin"}
base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
def docker(*a): subprocess.run(["docker", *a], check=True, capture_output=True)
def background(f, *a):
    """Runs something slow while the players keep playing."""
    t = threading.Thread(target=f, args=a); t.start()
    while t.is_alive(): crowd.run(0.1)
def where(b): return [n for n, a in AGENT.items() if now[n].get(b.qport, 0) > 1]
def look():
    global now; now = {n: slots(a) for n, a in AGENT.items()}
written = Tool((GATEWAY, O + 28952), "main", comes_back=True)
def view(): return {p["name"]: (s, p["connection"], p["slot"]) for s, x in written.states.items() for p in x["players"]}
def fresh():
    for b in crowd.bots: b.longest_gap = 0; b.last_packet = time.time(); b.before = b.maps
def alive(): return [b for b in crowd.bots if not b.dead and time.time() - b.last_packet < 1]
def place(n):
    for i in range(n):
        name = list(AGENT)[i % 3]; q = base + i
        ask(AGENT[name], "import", payload=blob(q, 0x07, GATEWAY, name=f"Stay{i}")); b = Bot(f"Stay{i}", q, ("127.0.0.1", O + 28950), server_id=0x07); b.home = name; crowd.add(b); crowd.run(0.02)
    crowd.run(9, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(4); look()

def unmoved(what, limit):
    crowd.run(6); look()
    ok = [b for b in alive() if where(b) == [b.home] and b.maps == b.before]
    check(f"{what}: everyone still on their server, no loading screen", len(ok) == len(crowd.bots), f"{len(ok)}/{len(crowd.bots)}, longest freeze {max(b.longest_gap for b in crowd.bots):.1f}s")
    check(f"{what}: freeze under {limit}s", max(b.longest_gap for b in crowd.bots) < limit)

def restart():
    before, seen = view(), len(written.events); fresh()
    background(docker, "restart", "-t", "10", f"{PREFIX}-proxy"); unmoved("restart", 5)
    check("restart: everyone is on the same visit", view() == before and len(before) == len(crowd.bots))
    crowd.run(16); new = [(m.server, m.type, m.body) for m in written.events[seen:] if m.type.startswith("player.")]; check("restart: nobody is told to leave or join", not new, new[:4]); check("restart: nothing is missing or there twice", not written.gaps and not written.repeats, (written.gaps, written.repeats))
    b = crowd.bots[0]; b.say_command("server bravo"); crowd.run(6); look(); check("restart: switching works afterwards", where(b) == ["bravo"]); b.say_command("server alpha"); crowd.run(6)

def crash():
    fresh(); background(docker, "kill", f"{PREFIX}-proxy"); background(docker, "start", f"{PREFIX}-proxy"); unmoved("crash", 5)

def switching(kill):
    what = "killed" if kill else "restarted"; order = list(AGENT); fresh(); look()
    for b in crowd.bots: b.home = where(b)[0]; b.say_command("server " + order[(order.index(b.home) + 1) % 3])
    crowd.run(0.33)
    if kill: background(docker, "kill", f"{PREFIX}-proxy"); background(docker, "start", f"{PREFIX}-proxy")
    else: background(docker, "restart", "-t", "10", f"{PREFIX}-proxy")
    crowd.run(14); look(); moved = [b for b in crowd.bots if where(b) and where(b) != [b.home]]
    ok = [b for b in alive() if len(where(b)) == 1 and now[where(b)[0]][b.qport] == 4 and b.map == MAP[where(b)[0]]]
    check(f"{what} mid-switch: everyone on exactly one server and playing", len(ok) == len(crowd.bots), f"{len(ok)}/{len(crowd.bots)}, {len(moved)} had moved")
    for b in crowd.bots:
        if b not in ok: print("   ", b.name, where(b), {n: now[n].get(b.qport) for n in now}, b.map, b.dead, round(time.time() - b.last_packet, 1))

def impostor():
    fresh(); crowd.run(2)
    def spray():
        for _ in range(4):  # in-game packets with every player's connection id, from strangers
            for b in crowd.bots:
                with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
                    s.sendto(b"\xff" * 4 + b"connect \"\\qport\\1\"", ("127.0.0.1", O + 28950))
                    for n in range(5): s.sendto(struct.pack("<IHBii", b.sequence + 1000 + n, b.qport & 0xFFFF, b.server_id, b.acknowledge, b.reliable) + b"\0" * 20, ("127.0.0.1", O + 28950))
            time.sleep(0.3)
    background(spray); unmoved("impostors", 1.5)
    # A router remapping someone's port looks similar, but their old one goes quiet.
    b = crowd.bots[0]; old = b.sock; crowd.selector.unregister(old); old.close(); crowd.bots.remove(b); fresh()
    b.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); b.sock.connect(("127.0.0.1", O + 28950)); b.sock.setblocking(False); crowd.add(b)
    unmoved("new port mid-game", 3)

def rolling():
    fresh(); look(); admin = lambda c: socket.create_connection(("127.0.0.1", O + 28951), 30)
    done = []; background(lambda: done.append(subprocess.run(["./update-agent"], capture_output=True, text=True)))
    crowd.run(6); look(); ok = [b for b in alive() if len(where(b)) == 1 and b.map == MAP[where(b)[0]]]
    check("rolling update: nobody dropped", len(ok) == len(crowd.bots), f"{len(ok)}/{len(crowd.bots)}, longest freeze {max(b.longest_gap for b in crowd.bots):.1f}s, {done[0].stdout.count('mapname')} servers updated {done[0].stderr[-200:]}")
    check("rolling update: all three servers updated", done[0].stdout.count("mapname") == 3 and "Not updated" not in done[0].stdout)

cases = {"restart": restart, "crash": crash, "switching": lambda: switching(False), "killed": lambda: switching(True), "impostor": impostor, "rolling": rolling}
try:
    place(15); look(); check("set up", all(where(b) == [b.home] for b in crowd.bots))
    for name in sys.argv[1:] or cases: cases[name](); look(); [setattr(b, "home", (where(b) or [None])[0]) for b in crowd.bots]
finally:
    for b in crowd.bots:
        for a in AGENT.values(): ask(a, "release", str(b.qport))
print("errors", sorted({e for b in crowd.bots for e in b.errors})[:4]); sys.exit(bool(failed))
