"""The plugin API: servers coming and going, and matches ending. Needs the ApiProbe plugin: test_api.py"""
import json, random, re, subprocess, sys, time
from stack import GATEWAY, O, PREFIX
from bot_player import Bot, Crowd, ask, blob, slots
from rcon import rcon

AGENT = {"alpha": O + 28971, "bravo": O + 28972, "charlie": O + 28975}; CHARLIE = f"127.0.0.1:{O + 28963} 127.0.0.1:{O + 28975}"
base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0; began = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
def events():
    r = subprocess.run(["docker", "logs", "--since", began, f"{PREFIX}-proxy"], capture_output=True, text=True); return re.findall(r"EVENT (.*\S)", r.stdout + r.stderr)
def probe(bot, text, seconds=12):
    mark = bot.reliable; bot.say_command("probe " + text); found = lambda: [c.decode() for n, c in bot.commands.items() if n > mark and b"probe " in c]
    crowd.run(seconds, found); return (found() or ["no answer"])[-1]
CONFIG = "config/networks/main/network.json"; original = open(CONFIG).read()
def write(text): subprocess.run(["sudo", "tee", CONFIG], input=text.encode(), stdout=subprocess.DEVNULL, check=True)
def configure(without): c = json.loads(original); del c["servers"][without]; write(json.dumps(c, indent=2))
def enter(server, i):
    ask(AGENT[server], "import", payload=blob(base + i, 7, GATEWAY, name=f"Api{i}")); b = Bot(f"Api{i}", base + i, ("127.0.0.1", O + 28950), server_id=7); crowd.add(b); return b
def on(name): return [b for b in bots if slots(AGENT[name]).get(b.qport) == 4]

try:
    bots = [enter("alpha", 0), enter("charlie", 1), enter("charlie", 2)]
    crowd.run(9, lambda: all(b.feed is not None for b in bots)); crowd.run(4); check("set up", len(on("alpha")) == 1 and len(on("charlie")) == 2)
    a = bots[0]

    check("a closed server takes nobody", "closed" in probe(a, "close charlie")); a.say_command("server charlie"); crowd.run(2); check("  not even who asks", a.map == "mp_castle" and any(b"not taking players" in c for c in a.commands.values())); probe(a, "open charlie")
    check("the default server cannot be removed", "InvalidOperation" in probe(a, "remove alpha"))
    check("removing a server", "removed=True" in probe(a, "remove charlie", 20)); crowd.run(5)
    check("  moved its players elsewhere", len(on("alpha") + on("bravo")) == 3 and all(not b.dead for b in bots), probe(a, "servers"))
    check("  and forgot it", "charlie" not in probe(a, "servers"))
    check("adding needs a free address", "InvalidOperation" in probe(a, f"add delta 127.0.0.1:{O + 28961} 127.0.0.1:1")); check("adding needs a valid name", "ArgumentException" in probe(a, "add a;b 127.0.0.1:1 127.0.0.1:1"))

    check("adding a server that is not there", "online=False" in probe(a, "add ghost 127.0.0.1:59998 127.0.0.1:59999")); crowd.run(3); check("  leaves it offline", "ghost:down:0:0" in probe(a, "servers")); probe(a, "remove ghost")
    check("adding a server", "added charlie" in probe(a, "add charlie " + CHARLIE)); crowd.run(3); check("  brings it online with its slots", "charlie:up:32:0" in probe(a, "servers") and "ServerUp charlie slots=32" in events())
    check("a console command", "run=ran False" in (r := probe(a, "run bravo status")) and "map: " in r, r[:200]); check("a setting is read", "dvar=mp_airfield" in probe(a, "dvar bravo mapname")); check("  and set", "set=True" in probe(a, "set bravo scr_probe two") and "dvar=two" in probe(a, "dvar bravo scr_probe"))
    r = probe(a, "facts bravo"); check("what is known about a server", f"127.0.0.1:{O + 28962} 127.0.0.1:{O + 28972} mod= without=False" in r, r)
    probe(a, "hear on"); crowd.run(1); a.say_command("say loud"); crowd.run(2); check("the game's log", any(re.search(r"GameLogged alpha .*say;\d+;\d+;Api0;loud", e) for e in events())); probe(a, "hear off")
    probe(a, "mute Api0 on"); crowd.run(1); mark = a.reliable; a.say_command("say unheard"); crowd.run(2); check("a muted player", any("PlayerChat Api0 team=False muted unheard" in e for e in events()) and not any(b"unheard" in c for n, c in a.commands.items() if n > mark)); probe(a, "mute Api0 off")
    # Take it out of the configuration, so that only the plugin's word for it is left when the proxy restarts.
    probe(a, "remove charlie"); probe(a, "add added1 " + CHARLIE); crowd.run(3); b = bots[1]; b.say_command("server added1"); crowd.run(5); check("  that players can move to", b.map == "mp_makin")
    configure(without="charlie"); subprocess.run(["docker", "restart", "-t", "10", f"{PREFIX}-proxy"], check=True, capture_output=True); crowd.run(6)
    check("  and is remembered when the proxy restarts", "added1:up:32:1" in probe(a, "servers") and not b.dead)
    ev = events(); check("events for servers", all(any(e.startswith(x) for e in ev) for x in ("ServerRemoved charlie", "ServerAdded charlie", "ServerAdded ghost", "ServerRemoved ghost")), "" if not failed else ev[-20:])
    # bravo's match ends while someone is on it
    b = bots[2]
    if b.map != "mp_airfield": b.say_command("server bravo"); crowd.run(5)
    probe(a, "next alpha"); before = b.maps; print("     ", rcon(O + 28962, "scr_dm_timelimit 0.1").strip()[:100])
    done = crowd.run(45, lambda: b.map == "mp_castle"); took = events()
    check("a match ending is noticed", any("MatchEnded bravo over=True" in e for e in took), took[-6:]); check("  and players can be moved then", done is not None and b.maps == before + 1, f"{b.map} after {b.maps - before} map loads")
    crowd.run(50, lambda: any("MatchStarted bravo over=False" in e for e in events())); check("the next match starting is noticed", any("MatchStarted bravo over=False" in e for e in events()))
    check("nobody was dropped", all(not b.dead for b in bots), [b.dead for b in bots])
    probe(a, "kick Api1"); crowd.run(6, lambda: any("PlayerLeft Api1" in e for e in events())); check("why somebody left", "PlayerLeft Api1 Kicked" in events(), [e for e in events() if "PlayerLeft" in e])
finally:
    rcon(O + 28962, "scr_dm_timelimit 0"); write(original); probe(a, "next none"); probe(a, "remove added1", 20); probe(a, "add charlie " + CHARLIE)
    for b in bots:
        for p in AGENT.values(): ask(p, "release", str(b.qport))
    subprocess.run(["docker", "restart", "-t", "10", f"{PREFIX}-proxy"], capture_output=True); time.sleep(3)
sys.exit(bool(failed))
