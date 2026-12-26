"""Reserved slots and moving groups, with nearly full servers. Needs the ApiProbe plugin: test_groups.py"""
import random, re, socket, sys, time
from stack import GATEWAY, O
from bot_player import Bot, Crowd, ask, blob, slots

AGENT = {"alpha": O + 28971, "bravo": O + 28972, "charlie": O + 28975}; MAP = {"alpha": "mp_castle", "bravo": "mp_airfield", "charlie": "mp_makin"}
base = random.randrange(1000, 30000); crowd = Crowd(40); failed = 0
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
def probe(bot, text, seconds=15):
    mark = bot.reliable; bot.say_command("probe " + text); found = lambda: [c.decode("latin-1")[3:-1].lstrip("\x15") for n, c in bot.commands.items() if n > mark and b"probe " in c]
    crowd.run(seconds, found); return (found() or ["no answer"])[-1]
def enter(server, i, name):
    ask(AGENT[server], "import", payload=blob(base + i, 7, GATEWAY, name=name)); b = Bot(name, base + i, ("127.0.0.1", O + 28950), server_id=7); crowd.add(b); crowd.run(0.03); return b
def there(server, who): now = slots(AGENT[server]); return [b for b in who if now.get(b.qport, 0) > 1]
def together(server, who): crowd.run(6); return len(there(server, who)) == len(who) and all(b.map == MAP[server] and not b.dead for b in who)
def newcomer():
    """Which server someone logging in now is sent to, from the proxy's list of sessions."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s, socket.create_connection(("127.0.0.1", O + 28951), 5) as admin:
        s.connect(("127.0.0.1", O + 28950)); s.send(b"\xff" * 4 + b"getchallenge 0"); time.sleep(0.3); admin.sendall(b"main sessions\n"); admin.shutdown(socket.SHUT_WR)
        return re.search(rf" 127.0.0.1:{s.getsockname()[1]} on (\w+)", b"".join(iter(lambda: admin.recv(65535), b"")).decode())[1]

party = []
try:
    party = [enter("alpha", i, f"P{i}") for i in range(7)]; filler = [enter("bravo", 100 + i, f"F{i}") for i in range(27)]
    crowd.run(14, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(4); p = party; names = lambda n: " ".join(f"P{i}" for i in range(n))
    r = probe(p[6], "free alpha bravo charlie"); check("free slots are known", r == "probe free=25,5,32", r)

    r = probe(p[6], "group bravo " + names(6)); crowd.run(2); check("a group too big for the room stays together", "does not have room for 6" in r and len(there("alpha", p)) == 7, r)
    r = probe(p[6], "refuse P2"), probe(p[6], "group bravo " + names(4)); crowd.run(2); check("so does one with a member a plugin refuses", "P2: refused by the test" in r[1] and len(there("alpha", p)) == 7, r[1]); probe(p[6], "refuse nobody")

    r = probe(p[6], "reserve bravo 6 20"); check("more slots than there are cannot be reserved", "reserved=none" in r, r)
    r = probe(p[6], "reserve bravo 4 60"), probe(p[6], "free bravo"); check("four of five are", "reserved=4" in r[0] and "free=1" in r[1], r)
    p[5].say_command("server bravo"); crowd.run(5); check("someone else gets the last free one", bool(there("bravo", [p[5]])))
    before = p[4].maps; p[4].say_command("server bravo"); crowd.run(3); check("and the next is turned away, though four are empty", bool(there("alpha", [p[4]])) and p[4].maps == before and any(b"server is full" in c for c in p[4].commands.values()), probe(p[6], "free bravo"))
    maps = [b.maps for b in p[:3]]; r = probe(p[6], "group reserved " + names(3)); ok = together("bravo", p[:3]); check("a group takes its reserved slots, with one loading screen", "group=moved" in r and ok and [b.maps for b in p[:3]] == [m + 1 for m in maps], r)
    r = probe(p[3], "take"), probe(p[6], "left"); check("one player can take the fourth", "left=0" in r[1] and together("bravo", [p[3]]), r)
    r = probe(p[4], "take"); check("there is no fifth", "used up" in r, r)
    r = probe(p[6], "free bravo"); check("the server is now full", "free=0" in r and sum(s > 1 for s in slots(AGENT["bravo"]).values()) == 32, r)

    p[0].say_command("server charlie"); r = probe(p[6], "group charlie P0 P1 P2"); check("a group waits for a member who is still loading", "group=moved" in r and together("charlie", p[:3]), r)

    r = probe(p[6], "reserve charlie 10 3"), probe(p[6], "free charlie"); crowd.run(3.5); r += (probe(p[6], "free charlie"),); check("a reservation runs out", "free=19" in r[1] and "free=29" in r[2], r)
    r = probe(p[6], "reserve charlie 10 60"), probe(p[6], "dispose"), probe(p[6], "free charlie"); check("or can be given up", "free=29" in r[2], r)

    host = newcomer(); f = int(re.search(r"free=(\d+)", probe(p[6], f"free {host}"))[1]); r = probe(p[6], f"reserve {host} {f} 30"); other = newcomer(); check("new players are sent past a server that is all reserved", f > 0 and other != host, f"{host} -> {other}, {r}"); probe(p[6], "dispose")
    check("nobody was dropped", all(not b.dead for b in crowd.bots), [b.name for b in crowd.bots if b.dead])
finally:
    if party: probe(party[6], "dispose", 3)
    for b in crowd.bots:
        for a in AGENT.values(): ask(a, "release", str(b.qport))
sys.exit(bool(failed))
