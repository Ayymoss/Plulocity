"""Several networks in one proxy, with simulated servers and players: test_networks.py [FOLDER_OF_THE_PROXY [files|isolation|listing|rescue|alone|permanent|plain|logs|agents|keys|maps|mods|hours|downloads|waits|asks|crowds|stays|leaves|forged|again|returns|claims|beside|wrapped|between|comeback|counted|greeted|rescued|crowded|many|tickets|swaps|flooded]]

Each part can run at the same time as the others.
"""
import base64, hashlib, http.server, json, os, re, shutil, socket, struct, sys, threading, time, urllib.error, urllib.parse, urllib.request
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from link import Tool, one, pack
from simulation import *
from real import Person, Real, signed
import packing

PARTS = ["files", "isolation", "listing", "rescue", "alone", "permanent", "plain", "logs", "agents", "keys", "maps", "mods", "hours", "downloads", "waits", "asks", "crowds", "stays", "leaves", "forged", "again", "returns", "claims", "beside", "wrapped", "between", "comeback", "counted", "greeted", "rescued", "crowded", "many", "tickets", "swaps", "flooded", "borrowed", "certain", "patient", "emptied", "pauses", "updates", "blamed", "shared", "unheard", "meanwhile", "believed", "rights", "mute", "quits"]; PART = sys.argv[2] if len(sys.argv) > 2 else None
if PART not in (None, *PARTS): sys.exit(f"there is no part {PART}")
SOURCE = sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"
# Below 32768, from where on Linux gives ports to connections, which may then have the one a server wants.
def port(part): return 27100 + 95 * PARTS.index(part)


def files(proxy, P):
    """Mistakes are named, and only cost the network they are in."""
    s = [Server(P + 10 + 2 * i, i % 16) for i in range(8)]; good = {"a": s[0], "b": s[1]}
    proxy.network("good", P + 3, good, default="a"); proxy.network("home", P + 8, {"a": s[7]}, onlineMode=False)
    def bad(folder, expected, servers=None, /, **settings):
        proxy.network(folder, settings.pop("port", P + 4), servers or {"a": s[2]}, **settings); wrong[folder] = expected
    wrong = {}
    bad("nodefault", "'default' has to say", {"a": s[2], "b": s[3]}); bad("typo", "there is no setting 'defualt'", defualt="a"); bad("nogame", "there is no game 't9'", game="t9"); bad("elsewhere", "default server 'x' is not", default="x")
    bad("rescuer", "rescue server 'x' is not", rescue=["x"]); bad("noserver", "it has no servers", {}); bad("Upper", "small letters"); bad("twice", "two of its servers", {"a": s[2], "b": s[2]}, default="a")
    bad("older", "there is no setting 'listedServer'", listedServer=s[3].config); bad("bo", "by the default server, which has the key", game="t5mp", announce=True); bad("offline", "'announce' is true and 'onlineMode' is false", announce=True, onlineMode=False); bad("longname", "'name' is 1 to 64", name="x" * 65); bad("quoted", "'description' is 1 to 128", description='a "b"')
    wrong["noserver"] = "it has no servers"; proxy.write("networks/half/network.json", {"game": "t4mp", "listen": f"127.0.0.1:{P + 4}"}); wrong["half"] = "it has to have 'servers'"; proxy.write("networks/noserver/network.json", {"game": "t4mp", "listen": f"127.0.0.1:{P + 4}", "servers": {}}); os.makedirs(proxy.path("networks/empty")); wrong["empty"] = "there is no network.json"
    bad("twin1", "twin2 also has port", {"a": s[4]}, port=P + 5); bad("twin2", "twin1 also has port", {"a": s[5]}, port=P + 5); bad("same1", "same2 also has the server at", {"a": s[6]}, port=P + 6); bad("same2", "same1 also has the server at", {"a": s[6]}, port=P + 7)
    proxy.start(); time.sleep(.5)
    for name, expected in wrong.items(): line = next((l for l in proxy.news.split("\n") if f"network {name} does not run" in l), "nothing"); check(expected in line, f"{name}: {line[-160:]}")
    check(any("offline mode" in l and "home" in l for l in proxy.news.split("\n")), "a network in offline mode runs, and says what that means")
    check("good on" not in proxy.news and "networks" and re.search(r"good t4mp on .*, 2 of 2 servers up, 0 players", proxy.control("networks")), "the good one runs"); check("typo is not running" in proxy.control("typo sessions"), "the control port says who does not")
    proxy.network("typo", P + 4, {"a": s[2]}); check(proxy.control("typo restart") == "ok" and query(P + 4)[0]["sv_maxclients"] == "4", "a corrected one starts without a restart of the proxy")
    proxy.network("typo", P + 3, {"a": s[2]}); check("good also has port" in proxy.control("typo restart") and query(P + 4)[0] is not None, "not if that takes what another has; it goes on as it was")
    proxy.write("networks/typo/network.json", "{ nonsense"); check("network.json" in proxy.control("typo restart") and query(P + 4)[0] is not None, "nor with a broken file")
    check("commands" in proxy.control("nobody sessions") and "commands" in proxy.control("good nonsense"), "the control port explains itself")


def isolation(proxy, P):
    """Each has its own players, plugins, state and view, and what happens to one does not matter to the other."""
    red, blue = [Server(P + 10, 1), Server(P + 12, 2)], [Server(P + 14, 1), Server(P + 16, 2)]
    proxy.network("red", P + 3, {"one": red[0], "two": red[1]}, default="one", tools=f"127.0.0.1:{P + 5}"); proxy.network("blue-1", P + 4, {"one": blue[0], "two": blue[1]}, default="one", tools=f"127.0.0.1:{P + 6}", name="Blue")
    probe = plugin("Probe", '''context.Network.AddCommand("who", "test", async (call, ct) => await call.ReplyAsync($"{context.Network.Name} {context.Network.Game} {++_count} {context.Network.Players.Count} {_text}", ct));
        _text = context.LoadConfig(new Config("default")).Text; context.Network.AddCommand("crash", "test", async (call, ct) => { await Task.Yield(); context.SaveState(new Config(context.Network.Name)); });''', more='public sealed record Config(string Text);', members="private static int _count; private string _text = \"\";")
    proxy.write("plugins/Probe.cs", probe); proxy.write("shared/plugins/Probe.json", '{ "text": "shared" }'); proxy.write("networks/blue-1/plugins/Probe.json", '{ "text": "own" }'); proxy.write("shared/plugins/ServerCommand.json", "{}")
    proxy.write("plugins/Zombies.cs", plugin("Zombies", say('"zombies"'), members='public override IReadOnlyCollection<string> Games => ["t4sp"];')); proxy.write("shared/plugins/Zombies.json", "{}"); proxy.write("networks/red/plugins/Zombies.json", "{}")
    a, b = Player("Ann", 5, red[0], P + 3), Player("Bob", 5, blue[0], P + 4); proxy.start(); check(until(lambda: "red t4mp on" in proxy.control("networks") and proxy.control("networks").count(" 1 players") == 2), "a player in each, with the same id: " + proxy.control("networks").replace("\n", " | "))
    def types(server, what): server.told.clear(); server.typed.append(f"5 {what}"); until(lambda: server.told, 3); return server.told[-1][1] if server.told else None
    until(lambda: types(red[0], "who"), 4); first = types(red[0], "who"); types(red[0], "who"); second = types(blue[0], "who"); check(first.startswith("red t4mp") and first.endswith("1 shared") and second and second.startswith("Blue t4mp 1 1 own"), f"each has its own copy of a plugin, with its own settings and nothing shared, not even static fields: {first} / {second}")
    check("Zombies is for t4sp, and not for t4mp" in proxy.said and proxy.said.count("is for t4sp") == 1 and "zombies" not in proxy.said, "a plugin for another game is left out, which is only a mistake in a network's own folder")
    types(red[0], "crash"); check(until(lambda: os.path.exists(proxy.path("networks/red/state/plugins/Probe.json"))) and not os.path.exists(proxy.path("networks/blue-1/state/plugins/Probe.json")), "state is kept for each")
    check("two" in (types(red[0], "server list") or "") and red[0].typed == [], "the bundled plugins are there"); red[0].typed.append("5 server two"); check(until(lambda: 5 in red[1].players) and until(lambda: a.maps) and not b.maps, "a move in one"); check(5 in blue[0].players and 5 not in blue[1].players, "the other's player with the same id stays")
    see = Tool(("127.0.0.1", P + 6), "blue-1", key=proxy.key, since={"one": (0, 0), "two": (0, 0)}); see.wait(lambda: len(see.states) == 2 and see.states["one"]["players"]); told = {n: see.states[n] for n in ("one", "two")}
    check((see.hello[12][0], see.hello[8][0]) == (b"Blue", b"run") and see.hello[13][0].endswith(f":{P + 4}".encode()) and all(told["one"][k] == v for k, v in dict(map="mp_castle", mode="dm", slots=4, online=1, open=1, first=1, address=f"127.0.0.1:{P + 14}", game="t4mp").items()) and [(p["id"], p["name"]) for p in told["one"]["players"]] == [("1005", "Bob")] and told["two"]["players"] == [], f"a tool is told what is in the network: {see.hello} {told}")
    line = proxy.control("blue-1 tools"); check(f"plulocity://127.0.0.1:{P + 6}/{proxy.key.fingerprint}.{proxy.key.tool('blue-1')}" in line and proxy.key.tool("blue-1") not in proxy.said and proxy.key.agents not in proxy.said, f"a command shows the line for it, which is never in the log {line}")
    who = lambda: see.who("Bob") or ("", {}); move = lambda to, **by: see.command("", "move", pack((1, by.get("connection", 0)), (2, by.get("id", "")), (3, to)))
    blue[0].told.clear(); check(see.command("one", "say", pack((1, "hello  you all")))[0] == 0 and blue[0].told == [(5, "hello  you all")], f"a message to one server {blue[0].told}"); check(see.command("one", "exec", pack((1, "status"), (2, 1))) == (0, "", b"ran status"), "a console command")
    check(move("two", connection=who()[1]["connection"])[0] == 0 and see.wait(lambda: who()[0] == "two"), f"a move by the number of their visit {who()}"); m = [x for x in see.of("player.joined", "two")][-1].fields; check(one(m, 6) == 1 and one(m, 7) == b"one" and one(m, 1) == who()[1]["connection"], "of which the next server says where they came from"); check(see.wait(lambda: see.of("player.left", "one")), "and the last that they left")
    check(move("one", id="1005")[0] == 0 and see.wait(lambda: who()[0] == "one"), "moves go by id too"); check(all(x[0] == 1 and x[1] for x in (move("one", id="1005"), move("one", id="77"), move("x", id="1005"), move("two", connection=5), see.command("", "dance"), see.command("x", "say", pack((1, "a"))))), "and why not")
    other = Tool(("127.0.0.1", P + 5), "red", key=proxy.key); other.wait(lambda: len(other.states) == 2); check(other.who("Ann") and not other.who("Bob"), "the other's shows its own players"); other.leave()
    for network, secret, what in (("blue-1", proxy.key.tool("red"), "another network's"), ("blue-1", proxy.key.agents, "the servers'"), ("blue-1", "x" * 32, "a made-up")):
        try: Tool(("127.0.0.1", P + 6), network, key=proxy.key, secret=secret); check(False, f"{what} secret is refused")
        except (OSError, IndexError): check(True, f"{what} secret is refused")
    watcher = Tool(("127.0.0.1", P + 6), "blue-1", role="read", key=proxy.key); watcher.wait(lambda: watcher.states); check(watcher.command("one", "say", pack((1, "x")))[0] == 1 and watcher.command("", "move", pack((2, "1005"), (3, "two")))[0] == 1, "one that may only watch cannot do anything"); watcher.leave(); see.leave()
    proxy.control("blue-1 sessions"); move = None; b.maps.clear()

    library = os.path.join(proxy.folder, "plugins", "ServerCommand", "ServerCommand.dll"); data = open(library, "rb").read()
    with open(library, "wb") as f: f.write(data)  # not possible, or fatal, if it were in use
    b.longest = 0; red[1].slots = 5; check(proxy.control("red restart") == "ok", "one restarts"); check(until(lambda: "1 players" in proxy.control("networks").split("\n")[1]) and a.gone is None and len(a.maps) == 1 and 5 in red[1].players, "its player stays on"); check(b.longest < .5, f"the other's notices nothing: {b.longest:.2f} s")
    # What it listens on taken away, it cannot start.
    b.longest = 0; proxy.listen(); taken = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); taken.bind(("127.0.0.1", P + 7)); proxy.network("red", P + 7, {"one": red[0], "two": red[1]}, default="one"); said = proxy.control("red restart"); check("ok" not in said and len(said) > 10, f"one that cannot start says why: {said}")
    check(proxy.wait(r"red has stopped. Starting it again in 1 s", 6) and proxy.wait(r"red has stopped. Starting it again in 2 s", 8), "and is tried again, less and less often"); check(b.longest < .5 and "red is not running" in proxy.control("networks"), f"which the other does not notice: {b.longest:.2f} s"); taken.close(); check(until(lambda: "red t4mp on" in proxy.control("networks"), 12), "until it works")
    a.to = ("127.0.0.1", P + 7); check(until(lambda: "red t4mp on" in proxy.control("networks") and proxy.control("networks").count(" 1 players") == 2, 10) and a.gone is None, "and its player is back")
    a.leave(); b.leave()


def logs(proxy, P):
    """Every server's events reach those who watch, whatever happens in between."""
    s = [Server(P + 10, 1), Server(P + 12, 2)]; proxy.network("logs", P + 3, {"new": s[0], "old": s[1]}, default="new", tools=f"127.0.0.1:{P + 5}"); proxy.start(); until(lambda: "logs t4mp on" in proxy.control("networks")); time.sleep(1)  # each server writes a line as it starts
    def Watch(**more): t = Tool(("127.0.0.1", P + 5), "logs", key=proxy.key, **more); t.wait(lambda: len(t.states) == 2 and all(x["online"] for x in t.states.values())); return t
    a, b = Watch(comes_back=True), Watch(); check(a.events == [], f"it begins with what happens next {[(x.type, one(x.fields, 1), x.sequence) for x in a.events]}"); took = []
    for i in range(20): began = time.time(); s[0].log += f"  0:01 say;1;0;Ann;{i} caf".encode() + b"\xe9\n"; until(lambda: len(a.lines("new")) > i, 2); took.append(a.times[i] - began)
    check(a.lines("new")[0] == "  0:01 say;1;0;Ann;0 caf\u00e9" and len(a.lines()) == 20 and max(took) < .15, f"a line is there {1000 * sorted(took)[10]:.0f} ms after the game wrote it, {1000 * max(took):.0f} at most"); check(until(lambda: b.lines() == a.lines()), "for everyone who watches")
    # Those who come back.
    since = dict(b.since); b.leave(); s[0].log += b"while away\n"; b = Watch(since=since); check(until(lambda: b.lines() == ["while away"]) and not b.gaps, "who was away gets what they missed")
    dan = Player("Dan", 9, s[0], P + 3); proxy.wait(r"Dan \(1009\) was already on new"); c = Watch(); s[1].slow = .5; c.send(link.message(link.COMMAND, pack((1, c.who("Dan")[1]["connection"]), (3, "old")), "move", "new", request=99)); until(lambda: any(m.type == "agent.import" for m in s[1].asked_for), 3); c.leave()
    check(until(lambda: 9 in s[1].players and 9 not in s[0].players, 4) and dan.gone is None, f"a move is finished if whoever asked for it is gone {9 in s[0].players} {9 in s[1].players}"); s[1].slow = 0; dan.leave(); s[1].players.pop(9, None); until(lambda: not a.who("Dan")); time.sleep(.5); a.events.clear(); b.events.clear()
    s[0].cuts += 1; s[0].log += b"cut off\n"; check(until(lambda: a.lines()[-1:] == ["cut off"]) and not a.gaps and not a.repeats, "a cut between the proxy and the server loses and repeats nothing")
    since = dict(b.since); b.leave(); s[0].log += b"x" * 999 + b"\n"; s[0].log += (b"y" * 999 + b"\n") * 4500; until(lambda: len(a.lines()) > 4500, 20); b = Watch(since=since); check(until(lambda: b.lines()[-1:] == ["y" * 999] and b.gaps, 10) and 0 < b.gaps < 1000 and not a.gaps, f"and what is too old is said to be missing {b.gaps} of {len(a.lines())}, {a.gaps}")
    seen = len(a.lines()); s[0].stop(); time.sleep(1.5); s[0].log = b"  0:00 InitGame\n"; s[0].start(); check(until(lambda: a.lines()[seen:] == ["  0:00 InitGame"], 6) and not a.gaps, f"after a restart of the server it goes on by itself, from its first line {a.lines()[seen:]}"); check(until(lambda: [(x.type, one(x.fields, 1)) for x in a.events if x.type.startswith("server.")][-2:] == [("server.down", b"new"), ("server.up", b"new")]), f"and says that it was down and is up {[(x.type, x.server, x.body) for x in a.events if x.type.startswith('server.')]}")
    # Machines whose clocks are wrong.
    s[0].clock, s[1].clock = -300, 300; time.sleep(4); a.events.clear(); a.ages.clear(); since = {"old": (0, 0), **a.since}; c = Watch(); s[0].log += b"now\n"; s[1].log += b"now\n"; check(until(lambda: len(a.lines()) == len(c.lines()) == 2) and all(x is not None and abs(x) < .5 for x in a.ages + c.ages), f"how old an event is does not depend on the clocks {a.ages} {c.ages}"); c.leave(); time.sleep(3)
    c = Watch(since=since); check(until(lambda: c.lines().count("now") == 2) and all(2.5 < x < 5 for m, x in zip(c.events, c.ages) if one(m.fields, 1) == b"now"), f"also for who comes back {c.ages}"); c.leave(); s[0].clock = s[1].clock = 0; time.sleep(4)
    ann = Player("Ann", 5, s[0], P + 3); check(until(lambda: a.of("player.joined")), "and who joins"); talking = True; seen = len(a.lines())
    def talk():
        i = 0
        while talking: s[0].log += f"  0:10 say;1005;0;Ann;word {i}\n".encode(); i += 1; time.sleep(.02)
        talk.said = i
    t = threading.Thread(target=talk); t.start(); time.sleep(.5); proxy.control("logs restart"); time.sleep(3); talking = False; t.join(); words = lambda: [int(l.rsplit("word ", 1)[1]) for l in a.lines()[seen:]]
    check(until(lambda: len(words()) >= talk.said) and words() == list(range(talk.said)) and not a.repeats, f"a restart of the network loses and repeats nothing of {talk.said} lines, {len(words())} came"); check(not a.of("player.left"), "and nobody seems to leave")
    # The proxy starts again, and those who watch are back before the servers are.
    s[0].late = 1.5; before, repeats = len(a.lines()), a.repeats; s[0].log += b"just before\n"; until(lambda: a.lines()[-1:] == ["just before"]); proxy.stop(); proxy.start(); check(until(lambda: a.states["new"]["online"] and a.problem is not None, 8), "a restart of the proxy, whose servers take longer to be back"); s[0].log += b"and after\n"
    check(until(lambda: a.lines()[-1:] == ["and after"], 8) and a.lines()[before:] == ["just before", "and after"] and a.repeats == repeats and not a.gaps, f"repeats nothing either {a.lines()[before:][-4:]}, {a.repeats - repeats} came twice"); s[0].late = 0; time.sleep(1)
    # One hop after the other is cut while lines come: all have to arrive, once and in order.
    talking = True; seen = len(a.lines()); t = threading.Thread(target=talk); t.start()
    for i in range(6): time.sleep(.3); s[0].cuts += 1; time.sleep(.2); a.stream.shutdown(socket.SHUT_RDWR)
    talking = False; t.join(); check(until(lambda: len(words()) >= talk.said) and words() == list(range(talk.said)) and not a.gaps and not a.repeats, f"nor do cuts everywhere: {len(words())} of {talk.said}")
    # Someone comes and goes while nobody watches.
    since = dict(a.since); a.leave(); ann.leave(); s[0].players.clear(); bob = Player("Bob", 6, s[0], P + 3); time.sleep(.5); s[0].players.pop(6); time.sleep(.5); a = Watch(since=since); check(until(lambda: [x.type for x in a.events if x.type != "log"] == ["player.left", "player.joined", "player.left"]), f"who came and went meanwhile is told {[x.type for x in a.events]}"); bob.leave(); a.leave(); b.leave()


def keys(proxy, P):
    """The proxy changes its key without anyone being without it."""
    s = Server(P + 10, 1); proxy.network("main", P + 3, {"one": s}, tools=f"127.0.0.1:{P + 5}"); proxy.start(); up = lambda: "1 of 1" in proxy.control("networks"); until(up)
    old = proxy.key; ann = Player("Ann", 5, s, P + 3); tool = Tool(("127.0.0.1", P + 5), "main", key=old); check(proxy.control("agents").count(".") == 1 and old.line in proxy.control("agents"), "the line for servers")
    proxy.control("agents new"); both = proxy.control("agents"); check(old.line in both and both.count(".") >= 2, "both keys are in it while it is being changed"); new = both.replace(old.line, "").split("PLULOCITY_PROXY=")[-1].strip(" ,\n").split("\n")[0].strip(","); fingerprint, secret = new.split("."); SECRETS[fingerprint] = secret
    ann.longest = 0; proxy.control("agents change"); check(until(up) and ann.gone is None and ann.longest < 1, "no player notices the change"); check(until(lambda: tool.problem is not None), "tools have to come back, so that nobody stays with a line that others have seen"); tool.leave(); s.cuts += 1; time.sleep(1); check(up(), "servers that know the new one stay when they connect again")
    del SECRETS[old.fingerprint]; proxy.stop(); proxy.start(); check(until(up), "also after a restart, when only the new one is known"); now = link.Key(os.path.join(proxy.config, "keys")); check(now.fingerprint == fingerprint and now.agents == secret, "which is the only one then")
    try: Tool(("127.0.0.1", P + 5), "main", key=old); check(False, "a tool with the old line finds out that it is another proxy")
    except (PermissionError, OSError): check(True, "a tool with the old line finds out that it is another proxy")
    SECRETS.clear(); s.stop(); s.start(); check(proxy.wait("one is there but does not know this proxy", 8), "a server that knows neither is named"); ann.leave(); tool.leave()


def listing(proxy, P):
    """What browsers and lists are told."""
    s = [Server(P + 10, 1, 40), Server(P + 12, 2, 40, map="mp_makin", mode="war")]; lone = Server(P + 16, 1, 30); same = [Server(P + 20 + 2 * i, n) for i, n in enumerate((3, 3, 4))]
    proxy.network("big", P + 3, {"one": s[0], "two": s[1]}, default="two", name="The Big One"); proxy.network("lone", P + 4, {"it": lone}); proxy.network("same", P + 5, dict(zip("abc", same)), default="a", name="Same"); proxy.start(); time.sleep(1.5)
    info, who = query(P + 3); check(info["sv_hostname"] == "The Big One" and info["sv_maxclients"] == "64" and not who and info["mapname"] == "mp_makin", f"name, slots up to the most, and the default server's map: {info}")
    info, _ = query(P + 4); check(info["sv_hostname"] == "Server 1" and info["sv_maxclients"] == "30" and info["mapname"] == "mp_castle", "a server on its own speaks for itself")
    s[0].bots = 9; few = [Player(f"R{i}", 90 + i, s[i % 2], P + 3) for i in range(3)]
    check(until(lambda: sorted(re.findall('"(.*?)"', "".join(query(P + 3)[1]))) == ["R0", "R1", "R2"], 6) and query(P + 3, "getinfo")[0]["clients"] == "3", f"three people and nine bots: only the people are told of {query(P + 3)[1]}")
    for p in few: p.leave(); [x.players.pop(p.number, None) for x in s]
    s[0].bots = 0
    everyone = [Player(f"P{i}", 100 + i, s[i % 2], P + 3) for i in range(72)]
    check(until(lambda: len(query(P + 3)[1]) == 63, 6), f"72 on 80 slots: {len(query(P + 3)[1])} shown, so that people can still join")
    everyone += [Player(f"P{i}", 100 + i, s[i % 2], P + 3) for i in range(72, 80)]; check(until(lambda: len(query(P + 3)[1]) == 64, 6), "80 on: full")
    check(query(P + 5)[0]["sv_maxclients"] == "12" and "takes no players" not in proxy.said, "all servers count")
    for p in everyone: p.leave()


def rescue(proxy, P):
    """Where players go when their server dies."""
    modes = {"hub": "lobby", "sd1": "sd", "sd2": "sd", "sd3": "sd", "gun": "gun"}; s = {n: Server(P + 10 + 2 * i, i, 8, mode=m) for i, (n, m) in enumerate(modes.items())}; t = {n: Server(P + 30 + 2 * i, i, 8, mode=m) for i, (n, m) in enumerate(modes.items())}
    proxy.network("modes", P + 3, s, default="hub"); proxy.network("order", P + 4, t, default="hub", rescue=["gun", "sd2"])
    for i in range(3): s["sd3"].players[900 + i] = {"id": str(900 + i), "name": f"Sitting{i}", "address": "-"}
    players = [Player(f"M{i}", i, s["sd1"], P + 3) for i in range(6)]; ordered = [Player(f"O{i}", i, t["sd1"], P + 4) for i in range(2)]  # 0 is a number like any other
    proxy.start(); check(until(lambda: "6 players" in proxy.control("networks") and "2 players" in proxy.control("networks")), "everyone is on"); time.sleep(4.5)
    zero = re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d\b" % ordered[0].sock.getsockname()[1], proxy.control("order sessions"))[1]
    for x in ("sd3", "sd1"): said = proxy.control(f"order switch {zero} {x}"); check(until(lambda: 0 in t[x].players, 5), f"whoever has the number 0 is moved like anybody else ({said.strip()})"); time.sleep(1)
    s["sd1"].stop(); t["sd1"].stop(); here = lambda server, group: [p.name for p in group if p.number in server.players]
    check(until(lambda: sum(len(here(x, players)) for x in s.values() if x.up) == 6, 10), "all six are saved"); check(not here(s["hub"], players) and not here(s["gun"], players), f"on servers with the same mode: {({n: here(x, players) for n, x in s.items() if x.up})}")
    check(len(here(s["sd2"], players)) >= len(here(s["sd3"], players)) > 0, "spread out by where there is room"); check(until(lambda: len(here(t["gun"], ordered)) == 2), "or in the order the owner gave"); check(until(lambda: any("went down, so you were moved to gun" in text for _, text in t["gun"].told), 5), "and told so")
    # The rest of that mode dies too, with one place left elsewhere and the owner's choice gone.
    time.sleep(4); t["gun"].stop(); check(until(lambda: len(here(t["sd2"], ordered)) == 2, 10), "the next in that order"); s["sd2"].stop(); check(until(lambda: len(here(s["sd3"], players)) == 5 and len(here(s["hub"], players)) == 1, 12), f"when the same mode is full, the default server: {({n: here(x, players) for n, x in s.items() if x.up})}")
    check(all(p.gone is None for p in players + ordered), "nobody was dropped")
    for p in players + ordered: p.leave()


def alone(proxy, P):
    """A server that is on its own dies and comes back."""
    it = Server(P + 10, 1, 8); proxy.network("lone", P + 3, {"it": it}); pair = [Server(P + 12, 1), Server(P + 14, 2)]; proxy.network("pair", P + 4, {"x": pair[0], "y": pair[1]}, default="x")
    a, b, c = Player("Ann", 5, it, P + 3), Player("Bob", 6, it, P + 3), Player("Cat", 7, pair[0], P + 4); proxy.start(); check(until(lambda: "2 players" in proxy.control("networks")), "two are on"); time.sleep(4.5)
    it.stop(); check(proxy.wait("lone .* it is down"), "it dies"); time.sleep(12); began = time.time(); it.start(); check(until(lambda: set(it.players) == {5, 6}, 10) and until(lambda: a.maps and b.maps), f"both are back in it {time.time() - began:.1f} s after it is"); check(len(a.maps) == len(b.maps) == 1 and a.gone is None, "with one loading screen"); time.sleep(5); check(len(a.maps) == 1 and it.asked.count("import") == 2, "and only taken in once")
    check(until(lambda: any("restarted, and you are back on it" in text for _, text in it.told), 5), "and told so")
    # It loads a map in the moment that someone leaves it, and lets nobody go until it has.
    x, y = pair; x.loading = True; proxy.control("pair switch %s y" % re.search(r"#?(\d+)", proxy.control("pair sessions"))[1]); check(until(lambda: 7 in y.players and x.asked.count("release") > 2, 8), "someone leaves a server that is loading a map"); time.sleep(1); stays = 7 in x.players
    x.loading = False; check(stays and until(lambda: 7 not in x.players, 3) and 7 in y.players, "which lets go of them once it has loaded it"); n = x.asked.count("release"); time.sleep(1); check(x.asked.count("release") == n, "and is not asked again")
    # So quick that the proxy never thinks of it as down.
    pair[0].stop(); pair[0].start(); check(until(lambda: 7 in pair[0].players or 7 in pair[1].players, 8) and until(lambda: c.maps, 3) and c.gone is None, "a restart too quick to notice does not lose anyone either")
    # Kicked, but the game goes on sending.
    server = next(s for s in pair if 7 in s.players); server.players.pop(7); check(until(lambda: re.search("pair .* 0 players", proxy.control("networks")), 16), "someone the server has dropped does not count, even if their game goes on")
    # Admin tools look at someone's address as soon as they join.
    new = [Player(f"N{i}", 20 + i, it, P + 3) for i in range(5)]
    for p in new: it.players[p.number].update(address="-", emulated=1)
    until(lambda: len(it.addressed) == 5); waits = [round(it.addressed.get(p.number, 1e12) - it.first.get(p.number, 0), 2) for p in new]; check(max(waits) < .3, f"a server learns someone's address when they start playing, {waits} s after")
    for p in (a, b, c, *new): p.leave()


def permanent(proxy, P):
    """Plugins add and remove servers for good, or until they say otherwise, and what else the owner set stays."""
    s = [Server(P + 10 + 2 * i, i) for i in range(7)]; where = lambda i: f"{s[i].config['game']} {s[i].config['agent']}"; entry = lambda n, i: f'"{n}": {{ "game": "{s[i].config["game"]}", "agent": "{s[i].config["agent"]}" }}'
    proxy.write("plugins/Hands.cs", plugin("Hands", """context.Network.AddCommand("add", "test", async (call, ct) => await Try(call, async () => (await context.Network.AddServerAsync(call.Arguments[0], System.Net.IPEndPoint.Parse(call.Arguments[1]), System.Net.IPEndPoint.Parse(call.Arguments[2]), call.Arguments[3] == "good", ct)).Name, ct));
        context.Network.AddCommand("take", "test", async (call, ct) => await Try(call, async () => (await context.Network.RemoveServerAsync(_gone[call.Arguments[0]] = context.Network.FindServer(call.Arguments[0]) ?? _gone.GetValueOrDefault(call.Arguments[0]) ?? throw new ArgumentException("no such server"), call.Arguments[1] == "good", ct)).ToString(), ct));""",
        members="""private readonly Dictionary<string, Plulocity.Api.Servers.IGameServer> _gone = [];
    private static async Task Try(CommandCall call, Func<Task<string>> what, CancellationToken ct) { string said; try { said = await what(); } catch (Exception e) when (e is InvalidOperationException or ArgumentException) { said = e.Message; } await call.ReplyAsync(said, ct); }""").replace("using Plulocity.Api.Plugins;", "using Plulocity.Api.Plugins;\nusing Plulocity.Api.Players;")); proxy.write("shared/plugins/Hands.json", "{}")
    written = f"""{{
  // Ours. \u00e4\u20ac
  "game": "t4mp",
  "listen": "127.0.0.1:{P + 3}",
  "name": "Caf\u00e9",

  "rescue": ["two", "one"], // in this order
  "default": "one",
  "servers": {{
    {entry("one", 0)},   // the first
    /* for , later */
    {entry("two", 1)} // the last
  }}
}}
"""
    path = "networks/main/network.json"; read = lambda name=path: open(proxy.path(name), encoding="utf-8", newline="").read(); proxy.write(path, written); proxy.network("other", P + 4, {"it": s[5]})
    player = Player("Ann", 5, s[0], P + 3); proxy.start(); until(lambda: "main t4mp on" in proxy.control("networks") and " 1 players" in proxy.control("networks"))
    def types(what, seconds=4): s[0].told.clear(); s[0].typed.append(f"5 {what}"); until(lambda: s[0].told, seconds); return s[0].told[-1][1] if s[0].told else None
    def ready(): until(lambda: "know" not in (types("take nobody no", 1) or "know"), 8)  # after a restart it first finds out who is on
    data = lambda: json.loads(read()); ready(); names = lambda network="main": [l.split()[0] for l in proxy.control(f"{network} servers").split("\n")]

    check(types(f"add brief {where(2)} no") == "brief" and names() == ["one", "two", "brief"] and read() == written, "one that comes and goes is not in the file")
    check(types(f"add three {where(3)} good") == "three" and data() == {"game": "t4mp", "listen": f"127.0.0.1:{P + 3}", "name": "Caf\u00e9", "rescue": ["two", "one"], "default": "one", "servers": {"one": s[0].config, "two": s[1].config, "three": s[3].config}} and "\u00e9" in read() and "\n  " in read(), f"a permanent one is, and all settings are as they were {read()}")
    for what, expected in ((f"add three {where(4)} good", "already a server"), (f"add x {where(5)} good", "network other has the server"), (f"add x {where(1)} good", "already has that address"), ("take one good", "default server")):
        before = read(); said = types(what); check(said and expected in said and read() == before and "x" not in names(), f"not: {said}")
    proxy.write(path, read().replace('"listen"', '"lisen"')); broken = read(); said = types(f"add four {where(4)} good"); check("network.json" in said and "lisen" in said and read() == broken and "four" not in names(), f"nor into a file with a mistake: {said}")
    said = types("take three good"); check("network.json" in said and "three" in names(), f"or out of it, and the server stays: {said}"); proxy.write(path, broken.replace('"lisen"', '"listen"'))
    proxy.stop(); proxy.start(); check(until(lambda: names() == ["one", "two", "three", "brief"]) and until(lambda: " 1 players" in proxy.control("networks")) and player.gone is None, f"both are there after a restart, and nobody left {names()}"); ready()

    check(types("take two no") == "True" and "two" not in names() and "two" in data()["servers"], "one of the owner's can be taken out for now"); check(proxy.control("main restart") == "ok" and until(lambda: "two" in names()), "and is back after a restart"); ready()
    check(types("take two no") == "True" and types("take two good") == "True" and "two" not in data()["servers"] and data()["rescue"] == ["one"], f"or for good, also afterwards, and is no place to take people any more {read()}")
    check(types("take three good") == "True" and types("take brief good") == "True" and names() == ["one"] and list(data()["servers"]) == ["one"] and data()["name"] == "Caf\u00e9", "until only one is left")
    check(proxy.control("main restart") == "ok" and until(lambda: names() == ["one"] and " 1 players" in proxy.control("networks")) and player.gone is None, "and it starts with that"); ready()

    # The shapes people write. A lone server needs no default until it gets company.
    for shape in (f'{{"Game":"t4mp","Listen":"127.0.0.1:{P + 3}","Servers":{{{entry("one", 0)}}}}}', f'{{ "game": "t4mp", "listen": "127.0.0.1:{P + 3}", "servers": {{ {entry("one", 0)}, }}, }}', f'{{\r\n\t"servers": {{\r\n\t\t{entry("one", 0)} // x\r\n\t}},\r\n\t"game": "t4mp", "listen": "127.0.0.1:{P + 3}"\r\n}}'):
        with open(proxy.path(path), "w", encoding="utf-8", newline="") as f: f.write(shape)
        proxy.control("main restart"); ready(); added = types(f"add six {where(6)} good"); text = read(); fine = added == "six" and "six" in text and proxy.control("main restart") == "ok" and names() == ["one", "six"] and '"default": "one"' in text
        ready(); gone = types("take six good"); check(fine and gone == "True" and "six" not in read() and proxy.control("main restart") == "ok" and names() == ["one"], f"{shape[:34]!r}: {added} {gone} {read()!r}"); ready()
    if os.name != "nt": os.chmod(proxy.path(path), 0o640); types(f"add six {where(6)} good"); check(os.stat(proxy.path(path)).st_mode & 0o777 == 0o640, "who may read it stays the same")
    player.leave()


def plain(proxy, P):
    """Servers whose agent does not work, as after an update of the game. People can still play there, if nowhere better."""
    s = [Server(P + 10 + 2 * i, i) for i in range(2)]; proxy.network("main", P + 3, {"one": s[0], "two": s[1]}, default="one"); proxy.start(); until(lambda: "2 of 2" in proxy.control("networks"))
    def joins(number):
        """Logs in and plays. Returns the server they got onto."""
        for x in s: x.players[number] = {"id": str(1000 + number), "name": "Ann", "address": "-"}; x.first.pop(number, None)
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
            sock.settimeout(.3); sock.bind(("127.0.0.1", 0)); end = time.time() + 5; sequence = 1; got = b""
            while time.time() < end and b"play" not in got:
                sock.sendto(OOB + b'connect "\\name\\x"' if b"connectResponse" not in got else struct.pack("<IhBii", sequence, number, 7, 0, 0) + b"\1", ("127.0.0.1", P + 3)); sequence += 1
                try: got += sock.recv(65535)
                except OSError: pass
        return [x.number for x in s if number in x.first]
    s[0].stop(agent_only=True); check(until(lambda: "1 of 2" in proxy.control("networks"), 5) and joins(5) == [1], "one without its agent is not used while another has it")
    s[1].stop(agent_only=True); check(until(lambda: "0 of 2" in proxy.control("networks"), 5) and "without" not in proxy.control("main servers"), "one that only just lost it may be starting")
    check(proxy.wait("one runs, but its agent does not answer", 25) and until(lambda: proxy.control("main servers").count("runs without its agent") == 2, 5), "after a while it counts as running without")
    check(joins(6) == [0], "people can join it then")
    s[0].stop()
    s[0].start(); check(until(lambda: "1 of 2" in proxy.control("networks"), 5) and joins(8) == [0], "until an agent is back"); time.sleep(1.5); said = proxy.news.count("but its agent does not answer"); check(said == 2, f"it is said once for each {said}")
    s[0].stop(agent_only=True)
    settings = os.path.join(proxy.config, "networks/main/network.json"); text = json.load(open(settings)); json.dump({**text, "withoutAgent": False}, open(settings, "w")); check(proxy.control("main restart") == "ok" and joins(8) == [], "unless the owner does not want that")
    check(until(lambda: "runs without its agent" in proxy.control("main servers"), 30) and joins(9) == [], "also once it is known for sure"); json.dump(text, open(settings, "w")); proxy.control("main restart"); check(until(lambda: joins(10) == [0], 40), "and again when it is taken back")


def agents(proxy, P):
    """Servers that wait for their agent get it, and those with another are named."""
    a, b, c = Server(P + 10, 1), Server(P + 12, 2), Server(P + 14, 3); folder = os.path.join(proxy.folder, "agents"); shutil.rmtree(folder, ignore_errors=True); code = os.urandom(700_000) + b"plulocity build " + b"2" * 64 + b"\0"
    for name, content in {"VERSION": b"v2\n", "BUILDS": b"need t4mp x\n", "t4mp/agent.dll": code, "t6mp/agent.dll": b"other"}.items():
        path = os.path.join(folder, name); os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f: f.write(content)
    a.version, b.version = "v2", "v1"; a.build, b.build = "2" * 64, "1" * 64; b.speaks = 2; b.lacks = ["login check", "muting"]; c.stop(); proxy.network("main", P + 3, {"a": a, "b": b, "c": c}, default="a"); proxy.start()
    def waiting(game, asked, seconds=8):
        """What Plutainer has at the agent's port before the game starts."""
        files = {}; door = soon(lambda: socket.create_server(("127.0.0.1", c.agent))); door.settimeout(1); end = time.time() + seconds
        while time.time() < end:
            try: s, _ = door.accept()
            except OSError: continue
            command = None
            try:
                s.settimeout(3); lane = link.Lane(link.client_context().wrap_socket(s)); lane.send(link.message(link.HELLO, pack((1, 1), (2, proxy.key.agents), (4, game), (10, 1)))); asked.append("agent"); lane.read()
                while command != "done":
                    m = lane.read(); f = m.fields
                    if m.kind != link.COMMAND: continue
                    command = m.type.removeprefix("agent."); asked.append(command)
                    if command == "file": files[link.text(f, 1)] = one(f, 2, b"")
                    lane.send(link.message(link.RESULT, request=m.request))
            except (OSError, IndexError): pass
            s.close()
            if command == "done": door.close(); return files, link.text(f, 1)
        door.close(); return files, None
    check(proxy.wait(r"b has another agent \(v1, build 11111111\) than this proxy \(v2, build 22222222\)\. It gets this one when it is restarted, unless") and "a has another" not in proxy.news, "a server with another agent is named, and only that")
    check(proxy.wait("the agent of b may not fit this proxy: it speaks version 2 of the link and this proxy version 1") and "agent of a may" not in proxy.news and proxy.news.count("may not fit") == 1, "one that speaks another version of the link as well, once"); check(proxy.wait(r"the agent of b did not find all that it needs in the game: login check, muting\.") and proxy.news.count("did not find all") == 1, "and one that did not find everything in its game, with what"); check(until(lambda: "2 of 3 servers up" in proxy.control("networks")), "but it counts as up")
    asked = []; files, version = waiting("t4mp", asked); check(files == {"agent.dll": code, "BUILDS": b"need t4mp x\n"} and version == "v2", f"one that waits gets its agent, and what builds it works with ({sorted(files)}, {version})")
    check(until(lambda: "2 of 3 servers up" in proxy.control("networks"), 3), "it does not count as up meanwhile"); check(proxy.wait("gave c its agent, version v2"), "which is said")
    c.version, c.build = "v2", "2" * 64; c.start(); check(until(lambda: "3 of 3 servers up" in proxy.control("networks")), "then it comes up"); c.stop(); proxy.listen()
    asked = []; files, version = waiting("t6mp", asked); check(not files and asked.count("agent") > 1 and proxy.news.count("it is a server for t6mp, and this network is for t4mp") == 1, f"not one for another game, which is said once ({sorted(files)})")
    shutil.rmtree(folder); proxy.listen(); files, version = waiting("t4mp", [], 5); check(not files and proxy.wait("came without agents"), "a proxy without agents says so")



OLD, NEW, NEWER = "1" * 64, "2" * 64, "3" * 64
def has_agent(proxy, build):
    """What this proxy hands out from its next start on. It restarts servers that are empty for 2 seconds, believes in an agent after 3, gives up on a server after 6, and expects it to stop within 2."""
    path = os.path.join(proxy.folder, "agents", "t4mp", "agent.dll"); os.makedirs(os.path.dirname(path), exist_ok=True); proxy.configure("AgentUpdateSeconds", "2,3,6,2")
    with open(path, "wb") as f: f.write(b"code plulocity build " + build.encode() + b"\0 more")


def updates(proxy, P):
    """Servers with another agent than the proxy's are restarted, one after the other, while nobody is on."""
    a, b, c, d = [Renewed(P + 10 + 2 * i, 1 + i) for i in range(4)]; d.restarts = False; has_agent(proxy, NEW); proxy.network("main", P + 3, dict(a=a, b=b, c=c, d=d), default="a"); ann = Player("Ann", 5, c, P + 3)
    b.away = a.away = 1.5; proxy.start(); began = time.time(); check(until(lambda: b.restarted, 9) and not a.restarted, "the default server is not the first"); check(b.restarted[0] - began > 2, f"it was empty for a while {b.restarted[0] - began:.1f}")
    check(until(lambda: a.restarted, 12) and a.restarted[0] - b.restarted[0] > 4.4, "the next one waits until the last has run for a while"); who = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); who.sendto(OOB + b"getchallenge 1", ("127.0.0.1", P + 3))
    check(until(lambda: b.logins + c.logins, 3) and not a.logins, f"whoever comes just then gets another server ({a.logins}, {b.logins}, {c.logins})"); time.sleep(7); check(not c.restarted and not d.restarted, "not the one with somebody on, nor one that nothing starts again")
    check("d has another agent" in proxy.news and re.search(r"d has another agent.*unless you install", proxy.news) and re.search(r"c has another agent.*It is restarted", proxy.news), "the log says what becomes of each")
    c.no = "someone is on"; c.players.pop(5); ann.quiet = True; check(until(lambda: c.asked.count("restart") == 2, 14) and proxy.news.count("c was to restart") == 1 and "someone is on" in proxy.news, f"the server has the last word, and is asked again ({c.asked.count('restart')})")
    c.no = None; check(until(lambda: c.restarted, 6) and until(lambda: proxy.news.count("runs with the agent of this proxy") == 3, 8), "until it does"); time.sleep(4); check([len(x.restarted) for x in (a, b, c, d)] == [1, 1, 1, 0], "each once")
    # Slots that a plugin keeps, and a network that wants none of this.
    proxy.stop(); has_agent(proxy, NEWER); proxy.write("plugins/Hold.cs", plugin("Hold", """_ = Task.Run(async () => { while (context.Network.FindServer("b")!.Reserve(1, TimeSpan.FromMinutes(1)) is null) await Task.Delay(100); });""")); proxy.write("shared/plugins/Hold.json", "{}"); proxy.start(); check(until(lambda: len(c.restarted) == 2, 9) and until(lambda: len(a.restarted) == 2, 9) and len(b.restarted) == 1, f"not one where a plugin keeps slots {[len(x.restarted) for x in (a, b, c)]}"); time.sleep(3)
    proxy.stop(); [setattr(x, "build", OLD) or x.stop() or x.start() for x in (a, b, c)]; before = [len(x.restarted) for x in (a, b, c)]; proxy.network("main", P + 3, dict(a=a, b=b, c=c), default="a", updateAgents=False); proxy.start(); time.sleep(6); check([len(x.restarted) for x in (a, b, c)] == before, "nor any with that turned off")


def blamed(proxy, P):
    """An agent that does not work gets no further than the first server, and there is no second try, whatever happens."""
    a, b, c = servers = [Renewed(P + 10 + 2 * i, 1 + i) for i in range(3)]; has_agent(proxy, NEW); proxy.network("main", P + 3, dict(a=a, b=b, c=c), default="a"); count = lambda: [x.asked.count("restart") for x in servers]
    b.gets = OLD; proxy.start(); check(proxy.wait("b was restarted for the agent of this proxy, but still has another", 15), "a server that comes back with its last agent is named"); time.sleep(7); check(count() == [0, 1, 0], f"it is left alone, and so are the others {count()}")
    proxy.stop(); proxy.start(); time.sleep(8); check(count() == [0, 1, 0], f"also by the next proxy {count()}")
    c.away = 1000; b.stop(); b.build = NEW; b.start(); check(until(lambda: count() == [0, 1, 1], 14), f"once somebody has solved it, it goes on {count()}"); check(proxy.wait("c was restarted for the agent of this proxy, and is not back", 14), "a server that does not come back is named"); check(count() == [0, 1, 1], f"and nobody else is restarted {count()}")
    # The proxy ends just as it has told a server, which restarts. The next one knows of it only from what was written down.
    def ends(): proxy.stop(); threading.Thread(target=b.again, args=(OLD,), daemon=True).start()
    proxy.stop(); c.build = NEW; c.start(); has_agent(proxy, NEWER); a.gets = b.gets = c.gets = NEWER; [x.asked.clear() for x in servers]; b.on_restart = ends; proxy.start(); until(lambda: count() == [0, 1, 0], 10); b.on_restart = None
    until(lambda: proxy.process is None); time.sleep(1); proxy.start(); check(proxy.wait("still has another", 9), "the next proxy sees that it was restarted"); time.sleep(5); check(count() == [0, 1, 0], f"and does not tell it again {count()}")


def unheard(proxy, P):
    """Restarts that do not happen, though the server was told, and a disk on which nothing can be written down."""
    a, b = servers = [Renewed(P + 10 + 2 * i, 1 + i) for i in range(2)]; has_agent(proxy, NEW); proxy.network("main", P + 3, dict(a=a, b=b), default="a"); count = lambda: [x.asked.count("restart") for x in servers]
    stuck = proxy.path("networks/main/state/agent-updates.json.new"); os.makedirs(stuck); proxy.start(); check(proxy.wait("no server is restarted for a newer agent while", 9), "it is said that it cannot be written down"); time.sleep(6)
    check(count() == [0, 0] and proxy.news.count("no server is restarted") == 1 and "2 of 2 servers up" in proxy.control("networks"), f"once, no server is told, and the network goes on {count()}")
    b.on_restart = lambda: None; os.rmdir(stuck); check(proxy.wait("b was told to restart for the agent of this proxy, but goes on", 14), "a server that goes on is named"); who = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); who.sendto(OOB + b"getchallenge 1", ("127.0.0.1", P + 3)); a.no = "someone is on"
    check(until(lambda: count()[1] == 2, 9), "told again"); check(proxy.wait("b was told 3 times to restart", 20), "and given up after the third time"); time.sleep(8); check(count()[1] == 3, f"for good {count()}")
    proxy.stop(); proxy.start(); time.sleep(8); check(count()[1] == 3, f"also by the next proxy {count()}"); b.on_restart = None; a.no = None; b.stop(); b.build = NEW; b.start(); check(until(lambda: a.build == NEW, 14), "until somebody restarts it")
    # Its connection is lost at that moment, once.
    proxy.stop(); has_agent(proxy, NEWER); a.no = "someone is on"; b.asked.clear(); b.on_restart = b.hang_up; proxy.start(); check(proxy.wait("b was told to restart for the agent of this proxy, but goes on", 14), "one whose connection is lost just then goes on too"); b.on_restart = None
    check(until(lambda: b.build == NEWER, 9) and until(lambda: "b runs with the agent" in proxy.news, 6), "and restarts the next time")


def shared(proxy, P):
    """Two proxies with different agents in front of the same servers do not take turns."""
    a, b = servers = [Renewed(P + 10 + 2 * i, 1 + i) for i in range(2)]; other = Proxy(SOURCE, P + 8)
    try:
        for p, build, at in (proxy, NEW, P + 3), (other, NEWER, P + 4): has_agent(p, build); p.network("main", at, dict(a=a, b=b), default="a")
        count = lambda: [len(x.restarted) for x in servers]; a.gets = b.gets = NEW; proxy.start(); check(until(lambda: proxy.news.count("runs with the agent of this proxy") == 2, 25), "the first one gives them its agent")
        other.start(); check(other.wait("is from another proxy", 12), "the other one is told why not"); time.sleep(9); check(count() == [1, 1], f"they keep it for as long as the first is there {count()}")
        proxy.stop(); a.gets = b.gets = NEWER; check(until(lambda: other.news.count("runs with the agent of this proxy") == 2, 25), "once it is gone, they get the other's"); proxy.start(); time.sleep(12); check(count() == [2, 2], f"and keep that when the first is back {count()}")
        # Both at once, with whoever is first when a server asks for its agent.
        proxy.stop(); other.stop(); [os.remove(p.path("networks/main/state/agent-updates.json")) for p in (proxy, other)]; [setattr(x, "build", OLD) or x.stop() or x.start() or x.restarted.clear() for x in servers]; a.gets, b.gets = NEW, NEWER
        proxy.start(); other.start(); time.sleep(30); before = count(); time.sleep(12); check(max(before) <= 2 and count() == before, f"nor do they take turns if both begin at the same time {before}, {count()}")
    finally: other.close()



def meanwhile(proxy, P):
    """What plugins and players want of a server just as it restarts for a newer agent."""
    a, b = [Renewed(P + 10 + 2 * i, 1 + i) for i in range(2)]; b.away = 2; b.mutes = False; has_agent(proxy, NEW); proxy.network("main", P + 3, dict(a=a, b=b), default="a")
    proxy.write("plugins/Busy.cs", plugin("Busy", """var b = context.Network.FindServer("b")!; context.Network.AddServerChooser(async (who, ct) => { await Task.Delay(300, ct); return b; });
        context.Network.Subscribe<ServerDown>(async (e, ct) => { var began = DateTime.UtcNow; var said = await b.AskScriptsAsync("busy", "x", TimeSpan.FromSeconds(1), ct); var ran = await b.RunCommandAsync("status", false, ct);
            context.Logger.LogInformation("asked {Said}, ran {Ran}, in {Seconds} s", said ?? "nobody", ran.GetType().Name, (int)(DateTime.UtcNow - began).TotalSeconds); });""")); proxy.write("shared/plugins/Busy.json", "{}")
    def comes():
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as who: before = a.logins, b.logins; who.sendto(OOB + b"getchallenge 1", ("127.0.0.1", P + 3)); time.sleep(.8); return a.logins - before[0], b.logins - before[1]
    proxy.start(); time.sleep(1); b.mutes = True; b.says_again(); check(comes() == (0, 1), "a plugin has newcomers start on b"); check(until(lambda: b.restarted, 12), "which restarts all the same, having said later what else it can do")
    check(comes() == (1, 0), "meanwhile they start where everyone does"); check(proxy.wait("asked nobody, ran", 5) and re.search(r"asked nobody, ran \w+, in [012] s", proxy.news), "whoever asks it something is told so soon " + " ".join(re.findall("asked nobody.*", proxy.news)))
    check(until(lambda: comes() == (0, 1), 7), "and then on b again"); check(until(lambda: a.build == NEW, 12), "the other one follows")


class Fetcher(Server):
    """A Black Ops III server, as far as someone sees of it whose game lacks its map."""
    def __init__(self, *a, **more): self.logins = 0; self.entered = []; self.questions = []; self.changes = None; self.challenge = 1; self.strict = False; super().__init__(*a, **more)
    def reply(self, game, p, sender):
        if self.changes and p[:4] != OOB: self.send(game, OOB + f"loadingnewmap\n{self.changes}\nzom".encode(), sender); self.changes = None
        if p[4:] in (b"connectReq", b"moddl_list"): self.questions.append(p[4:].decode()); return
        if p.startswith(OOB + b"getchallenge"): self.logins += 1; return self.send(game, OOB + b"challengeResponse %d" % self.challenge, sender)
        if self.strict and p.startswith(OOB + b"connect ") and b"\\challenge\\%d\\" % self.challenge not in p: return self.send(game, OOB + b"error\nNo or bad challenge for address.", sender)
        if p.startswith(OOB + b"connect "): self.entered.append(not self.players)
        if p[1:2] == b"\xe0": return self.send(game, b"\4\xe0" + p[10:18] + p[2:10], sender) if struct.unpack_from("<q", p, 10)[0] in self.players else None
        super().reply(game, p, sender)



class Renewed(Fetcher):
    """One that starts again when its agent is told to, with the one it then gets."""
    build, restarts, gets, no, away, on_restart = "1" * 64, True, None, None, .5, None
    def __init__(self, *a, **more): self.restarted = []; super().__init__(*a, **more)
    def answer(self, command, m):
        if command != "restart": return super().answer(command, m)
        self.asked.append(command); mine = next((x for x in self.lanes if x.hands_out and x.hands_out == self.build), None)
        if self.on_restart: self.on_restart(); return "", None
        if self.no or self.players: raise LookupError(self.no or "someone is on")
        if mine: raise LookupError("its agent is from another proxy, which is connected as well")
        gets = self.gets or max((x.hands_out for x in self.lanes if hasattr(x, "hands_out")), default=self.build); self.restarted.append(time.time()); threading.Thread(target=self.again, args=(gets,), daemon=True).start(); return "", b""
    def again(self, build): self.stop(); time.sleep(self.away); self.build = build; self.start()


class Fan:
    """Someone in Black Ops III, whose game keeps its port."""
    def __init__(self, number, server, to):
        self.s = bound(0); self.s.settimeout(1); self.number, self.to = number, ("127.0.0.1", to)
        server.players[number] = {"id": str(1000 + number), "name": f"Fan{number}", "address": "127.0.0.1:%d" % self.s.getsockname()[1]}
    def play(self, seconds):
        """Until told to load a map, which it returns."""
        end = time.time() + seconds
        while time.time() < end:
            self.s.sendto(struct.pack("<BBqq", 0, 0xE0, 0, self.number) + b"\x80" + bytes(20), self.to); time.sleep(.05)
            self.s.setblocking(False)
            try:
                while True:
                    if b"loadingnewmap" in (data := self.s.recv(9999)): return data.split(b"\n")[1].decode()
            except OSError: pass
            finally: self.s.settimeout(1)
    def ask(self, what):
        try:
            while True: self.s.setblocking(False); self.s.recv(9999)
        except OSError: self.s.settimeout(1)
        self.s.sendto(OOB + what, self.to)
        try: return self.s.recv(9999).decode("latin-1")
        except OSError: return ""
    def map(self): found = re.search(r"\\mapname\\(\w+)", self.ask(b"getinfo abc")); return found and found[1]


def mods(proxy, P):
    """Someone is moved to a mod that their game does not have. It asks that server for the files, and logs in again without a question."""
    lobby, custom = Fetcher(P + 10, 1, map="nazi_zombie_factory"), Fetcher(P + 12, 2, map="nazi_zombie_custom"); custom.mod = "mods/custom"; proxy.network("zm", P + 3, {"lobby": lobby, "custom": custom}, game="t4sp", default="lobby")
    ann, bob = Player("Ann", 50, lobby, P + 3), Player("Bob", 51, lobby, P + 3); proxy.start(); time.sleep(3)
    def move(who, server): ident = re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d\b" % who.sock.getsockname()[1], proxy.control("zm sessions"))[1]; proxy.control(f"zm switch {ident} {server}")
    def send(who, *what): [(who.sock.sendto(OOB + w, who.to), time.sleep(.3)) for w in what]
    move(ann, "custom"); check(until(lambda: ann.maps) and ann.maps == ["plulocity_other_mod"], f"a player is moved, and told a map that makes their game join again, as only then it takes on another mod {ann.maps}"); ann.quiet = True; time.sleep(2)
    send(ann, b"connectReq"); time.sleep(12); send(ann, b"connectReq", b"getchallenge 1"); check((lobby.logins, custom.logins) == (0, 1), f"their game fetches the mod and logs in again, on the same server ({lobby.logins}, {custom.logins})")
    check("import" not in custom.asked and 50 not in custom.players and 50 not in lobby.players, "until then that server knows nothing of them, as its scripts would see someone come and leave"); ann.sock.sendto(OOB + b'connect "\\name\\x"', ann.to)
    check(until(lambda: custom.entered == [True]) and "release" not in custom.asked, f"so there is nobody to let go of ({custom.entered})")
    # Someone who does not want the download is not sent to it for ever.
    cat = Player("Cat", 52, lobby, P + 3); time.sleep(1.5); move(cat, "custom"); until(lambda: cat.maps); cat.quiet = True; time.sleep(2); before = lobby.logins, custom.logins
    send(cat, b"connectReq", b"moddl_list"); time.sleep(3); send(cat, b"connectReq"); time.sleep(16); send(cat, b"connectReq", b"moddl_list"); time.sleep(16); send(cat, b"connectReq"); time.sleep(16)
    send(cat, b"connectReq", b"getchallenge 1"); check((lobby.logins - before[0], custom.logins - before[1]) == (1, 0), f"three tries, then whoever does not want the download starts where everyone does ({lobby.logins}, {custom.logins})"); custom.players.pop(52, None)
    # Back to where everyone starts, their game reloads as well, and that server has them from the move too.
    dan = Player("Dan", 53, custom, P + 3); time.sleep(1.5); move(dan, "lobby"); until(lambda: dan.maps); dan.quiet = True; time.sleep(2); lobby.entered.clear(); before = lobby.logins
    lobby.players.pop(51, None); bob.quiet = True; send(dan, b"connectReq", b"getchallenge 1", b'connect "\\name\\x"'); check(lobby.logins == before + 1 and until(lambda: lobby.entered == [True]), f"the first server lets them in as well ({lobby.entered})"); before = lobby.logins
    bob.quiet = False; lobby.players[51] = {"id": "1051", "name": "Bob", "address": "127.0.0.1:%d" % bob.sock.getsockname()[1]}; time.sleep(3)
    bob.quiet = True; lobby.players.pop(51, None); time.sleep(2); send(bob, b"connectReq", b"getchallenge 1"); check((lobby.logins, custom.logins) == (before + 1, 1), f"someone who just left and comes back starts where everyone does ({lobby.logins}, {custom.logins})")
    # Their game still has the mod loaded, and drops it only if the server it joins says that it has none.
    eve = Player("Eve", 54, custom, P + 3); time.sleep(1.5); check(re.search(r"127\.0\.0\.1:%d on custom" % eve.sock.getsockname()[1], proxy.control("zm sessions")), "someone plays with the mod"); lobby.questions.clear(); custom.questions.clear()
    send(eve, b"moddl_list"); check((lobby.questions, custom.questions) == ([], ["moddl_list"]), f"nobody is cut off by such a question while they play ({lobby.questions}, {custom.questions})"); custom.questions.clear()
    eve.quiet = True; custom.players.pop(54, None); time.sleep(2); before = lobby.logins, custom.logins; send(eve, b"connectReq", b"moddl_list", b"getchallenge 1")
    check((lobby.questions, custom.questions) == (["connectReq", "moddl_list"], []) and (lobby.logins, custom.logins) == (before[0] + 1, before[1]), f"after leaving, their game hears of the mod of the server it logs in to, not of the one it left ({lobby.questions}, {custom.questions})")
    # A server's own next map has the same mod, so whoever leaves then does not do so for a download.
    gil = Player("Gil", 55, custom, P + 3); time.sleep(4); custom.changes = "nazi_zombie_next"; check(until(lambda: gil.maps == ["nazi_zombie_next"]), "a server changes its own map"); time.sleep(1)
    gil.quiet = True; custom.players.pop(55, None); time.sleep(2); before = lobby.logins, custom.logins; send(gil, b"connectReq", b"moddl_list", b"getchallenge 1"); check((lobby.logins, custom.logins) == (before[0] + 1, before[1]), f"whoever leaves just then and comes back starts where everyone does ({lobby.logins}, {custom.logins})")
    # Modern Warfare 3 is told of a mod in another way, but asks the same before it logs in.
    here, there = Fetcher(P + 30, 1, map="mp_dome"), Fetcher(P + 32, 2, map="mp_dome"); there.mod = "mods/custom"; proxy.network("mw3", P + 23, {"here": here, "there": there}, game="iw5mp", default="here")
    hal = Player("Hal", 56, there, P + 23); proxy.stop(); proxy.start(); time.sleep(4); send(hal, b"moddl_list"); played = here.questions[:], there.questions[:]; there.questions.clear()
    hal.quiet = True; there.players.pop(56, None); time.sleep(2); send(hal, b"connectReq", b"moddl_list", b"getchallenge 1")
    check(played == ([], ["moddl_list"]) and (here.questions, there.questions) == (["connectReq", "moddl_list"], []) and (here.logins, there.logins) == (1, 0), f"in Modern Warfare 3 too, whoever left hears of the mod of the server they log in to ({played}, {here.questions}, {there.questions}, {here.logins}, {there.logins})")


def maps(proxy, P):
    """Someone is moved to a map that their game does not have, and has to download it first."""
    lobby, custom = Fetcher(P + 10, 1, map="zm_zod"), Fetcher(P + 12, 2, map="zm_custom"); custom.mod = "usermaps"; proxy.network("bo", P + 3, {"lobby": lobby, "custom": custom}, game="boiii", default="lobby")
    ann, bob, cat = Fan(50, lobby, P + 3), Fan(51, lobby, P + 3), Fan(52, lobby, P + 3); proxy.start(); time.sleep(1.5)
    def move(who, server): ident = re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d\b" % who.s.getsockname()[1], proxy.control("bo sessions"))[1]; proxy.control(f"bo switch {ident} {server}")
    for who in (ann, bob, cat): who.play(1.2)
    # In the game, it does not matter what they ask.
    check(ann.map() == "zm_zod", "someone who plays is told the usual map"); move(ann, "custom"); check(ann.play(3) == "zm_custom" and until(lambda: 50 in custom.players), "a player is moved"); check(ann.map() == "zm_custom", "their game asks at once, which is not one of its tries")
    time.sleep(2.5); check(ann.map() == "zm_custom", "their game lacks the map, asks what is on, and is told that one"); check(bob.map() == "zm_zod" and query(P + 3, "getinfo")[0]["mapname"] == "zm_zod", "nobody else is, at the same address")
    # Their game can take its time between the last answer and the login, and the server still has them from the move.
    time.sleep(3.5); check(ann.map() == "zm_custom", "again after the download"); time.sleep(33); ann.ask(b"getchallenge 1"); check((lobby.logins, custom.logins) == (0, 1), f"and joins there ({lobby.logins}, {custom.logins})")
    ann.ask(b"connect " + struct.pack("<QII", 1, 1, 0) + b'connect "\\xuid\\32"\0'); check(until(lambda: custom.entered) and "release" not in custom.asked, f"where the game gives them their slot from the move ({custom.entered})"); check(ann.map() == "zm_custom", "a third time, if they need it")
    time.sleep(3.5); check(ann.map() == "zm_zod", "whoever cannot join even then is told the usual map"); ann.s.close(); before = custom.logins
    # What they are told and where they join always go together, or their game has prepared for another map.
    eve = Fan(54, lobby, P + 3); time.sleep(.5); eve.play(1.2); move(eve, "custom"); eve.play(3); time.sleep(2.5); told = [eve.map()]
    for _ in range(3): time.sleep(3.2); told.append(eve.map())
    eve.ask(b"getchallenge 1"); check(told == ["zm_custom"] * 3 + ["zm_zod"] and custom.logins == before and lobby.logins == 1, f"and joins where that is ({told}, {lobby.logins}, {custom.logins - before})")
    bob.ask(b"getchallenge 1"); check(custom.logins == before, "others do not end up there")
    # With the map, they play on, and later leave as from anywhere else.
    move(cat, "custom"); cat.play(3); cat.play(6); custom.players.pop(52, None); time.sleep(1.5); check(cat.map() == "zm_zod", "someone who had the map starts anew after leaving"); before = custom.logins; cat.ask(b"getchallenge 1"); check(custom.logins == before and lobby.logins, "where everyone does")
    # Their server is gone by the time they are back.
    dan = Fan(53, lobby, P + 3); time.sleep(.5); dan.play(1.2); move(dan, "custom"); dan.play(3); custom.stop(); check(proxy.wait("custom is down"), "the server goes down"); told = [dan.map()]; until(lambda: told[-1] or told.append(dan.map()), 3); check(told[-1] == "zm_zod" and len(told) < 3, f"then they are told the usual map, or nothing for the moment in which they are rescued {told}")


def hours(proxy, P):
    """The longest a download may take, an hour otherwise. Whoever comes later starts where everyone does, and is told that one's map."""
    lobby, custom = Fetcher(P + 10, 1, map="zm_zod"), Fetcher(P + 12, 2, map="zm_custom"); custom.mod = "usermaps"; proxy.shorten_downloads(12); proxy.network("bo", P + 3, {"lobby": lobby, "custom": custom}, game="boiii", default="lobby")
    first, modded = Fetcher(P + 16, 4, map="nazi_zombie_factory"), Fetcher(P + 18, 5, map="nazi_zombie_custom"); modded.mod = "mods/custom"; proxy.network("zm", P + 4, {"first": first, "modded": modded}, game="t4sp", default="first")
    ann, bob, cat = Fan(50, lobby, P + 3), Fan(51, lobby, P + 3), Player("Cat", 52, first, P + 4); proxy.start(); time.sleep(3)
    def move(net, port, server): ident = re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d\b" % port, proxy.control(net + " sessions"))[1]; proxy.control(f"{net} switch {ident} {server}")
    for who in (ann, bob): who.play(1.2)
    began = time.time(); move("bo", ann.s.getsockname()[1], "custom"); ann.play(1); move("bo", bob.s.getsockname()[1], "custom"); bob.play(1); move("zm", cat.sock.getsockname()[1], "modded"); until(lambda: cat.maps); cat.quiet = True
    time.sleep(2.5); cat.sock.sendto(OOB + b"connectReq", cat.to); check(ann.map() == bob.map() == "zm_custom", "two lack the map"); time.sleep(max(0, began + 10 - time.time())); check(ann.map() == "zm_custom", "one asks again just before the time is up")
    time.sleep(max(0, began + 17 - time.time())); ann.ask(b"getchallenge 1"); check((lobby.logins, custom.logins) == (0, 1), f"and joins there after it, as that is the map their game has ready ({lobby.logins}, {custom.logins})")
    check(bob.map() == "zm_zod", "the other asks after it, and is told the usual map"); bob.ask(b"getchallenge 1"); check((lobby.logins, custom.logins) == (1, 1), f"and joins where that is ({lobby.logins}, {custom.logins})")
    for what in (b"connectReq", b"getchallenge 1"): cat.sock.sendto(OOB + what, cat.to); time.sleep(.4)
    check((first.logins, modded.logins) == (1, 0), f"someone with a mod is told of none there, and starts there ({first.logins}, {modded.logins})")


class Host(Fetcher):
    """A Modern Warfare 2 server (IW4x), with the files of a custom map or a mod. It takes no login from someone it still has."""
    def __init__(self, port, number, map, custom=None, mod="", files=None):
        super().__init__(port, number, slots=8, map=map); self.files, self.requests, self.mod, self.more = files or {}, [], mod, str(custom or "")
        host = self
        class Web(http.server.BaseHTTPRequestHandler):
            def log_message(self, *_): pass
            def do_GET(self):
                host.requests.append(f"{self.command} {self.path} {self.headers.get('Host')} {len(self.headers)}"); path = self.path.split("?")[0]; files = {k: v for k, v in host.files.items() if k.startswith("mod") != (path != "/list")}
                data = json.dumps([{"name": n, "size": len(d), "hash": hashlib.sha256(d).hexdigest()} for n, d in files.items()]).encode() if path in ("/map", "/list") else host.files.get(urllib.parse.unquote(path.split("/")[-1]))
                self.send_response(200 if data else 404); self.send_header("Content-Length", str(len(data or b""))); self.end_headers()
                try: self.wfile.write(data or b"")
                except OSError: pass  # called off
        self.web = http.server.ThreadingHTTPServer(("127.0.0.1", port), Web); self.web.daemon_threads = True; threading.Thread(target=self.web.serve_forever, daemon=True).start()
    def reply(self, game, p, sender):
        if p.startswith(OOB + b"getinfo"): return self.send(game, OOB + f"infoResponse\n\\hostname\\x\\mapname\\{self.map}\\fs_game\\{self.mod}\\clients\\1\\sv_maxclients\\8\\challenge\\{p[4:].split()[1].decode()}".encode() + (b"\\usermaphash\\%d" % (int(self.more) & 0xFFFFFFFF) if self.more else b""), sender)
        super().reply(game, p, sender)


class Soldier:
    """Someone in Modern Warfare 2 with IW4x, whose game does what the source of its client says: Maps.cpp, Party.cpp and Download.cpp."""
    def __init__(self, number, server, to, maps=(), mods=()):
        self.s = bound(0); self.s.settimeout(1); self.number, self.to, self.sequence, self.maps, self.mods, self.mod, self.got = number, ("127.0.0.1", to), 1, dict(maps), set(mods), "", {}
        server.players[number] = {"id": str(1000 + number), "name": f"Soldier{number}", "address": "127.0.0.1:%d" % self.s.getsockname()[1]}
    def play(self, seconds):
        """Until told to load a map, of which it returns the lines."""
        end = time.time() + seconds
        while time.time() < end:
            self.s.sendto(struct.pack("<IhBii", self.sequence, self.number, 7, 0, 0) + b"\1", self.to); self.sequence += 1; time.sleep(.05)
            self.s.setblocking(False)
            try:
                while True:
                    if (data := self.s.recv(9999)).startswith(OOB + b"loadingnewmap"): return data[4:].rstrip(b"\0").decode().split("\n")[1:]
            except OSError: pass
            finally: self.s.settimeout(1)
    def loads(self, told): return int(told[2]) in (0, self.maps.get(told[0], 0)) and (told[0].startswith("mp_stock") or told[0] in self.maps)
    ask = Fan.ask
    def fetch(self, path, source="127.0.0.1"):
        with socket.create_connection(self.to, 5, (source, 0)) as s:
            s.sendall(f"GET {path} HTTP/1.1\r\nHost: {self.to[0]}\r\nUser-Agent: IW4x\r\n\r\n".encode()); data = bytearray()
            while piece := s.recv(1 << 20): data += piece
        head, _, body = bytes(data).partition(b"\r\n\r\n"); return body if b" 200 " in head.split(b"\r\n")[0] else None
    def download(self, listed, prefix):
        for f in json.loads(self.fetch(listed)):
            self.got[f["name"]] = data = self.fetch(prefix + f["name"].replace(" ", "%20"))
            if hashlib.sha256(data).hexdigest() != f["hash"]: return False
        return True
    def connect(self, challenge): self.s.sendto(OOB + b"connect" + b' \x01\x02"\\cg_predictItems\\1\\challenge\\' + challenge.encode() + b'\\qport\\%d"' % self.number, self.to)
    def join(self):
        """Reconnects. Returns the map it joined on, having fetched what it lacks."""
        for _ in range(6):
            time.sleep(3.2); found = self.ask(b"getinfo abc").split("\n")[1].split("\\"); info = dict(zip(found[1::2], found[2::2])); hash = int(info.get("usermaphash") or 0); hash -= (hash >> 31) << 32
            if hash and self.maps.get(info["mapname"]) != hash:
                if not self.download("/map", "/file/map/"): return "failed"
                self.maps[info["mapname"]] = hash
            elif info["fs_game"] != self.mod:
                if info["fs_game"] and not self.download("/list", "/file/"): return "failed"
                self.mod = info["fs_game"]
            else: self.connect(self.ask(b"getchallenge 1").split()[-1]); time.sleep(1); return info["mapname"]
        return "never"


def downloads(proxy, P):
    """Servers with custom maps and mods that players' games get from them, at the port they play on, by HTTP."""
    big = os.urandom(1 << 20) * 48; yard, both, modded = {"mp_yard.ff": big, "mp_yard.iwd": b"yard" * 999}, {"mp_pool.ff": b"pool" * 999, "mod.ff": b"mod2" * 99}, {"mod.ff": b"mod" * 99, "mod one.iwd": b"more" * 5}
    lobby = Host(P + 10, 1, "mp_stock1"); custom = Host(P + 12, 2, "mp_yard", -77, files=yard); full = Host(P + 14, 3, "mp_pool", 88, "mods/two", both); mod = Host(P + 16, 4, "mp_stock2", mod="mods/one", files=modded)
    proxy.network("mw", P + 3, {"lobby": lobby, "custom": custom, "full": full, "mod": mod}, game="iw4x", default="lobby"); servers = (lobby, custom, full, mod)
    ann, bob, cat = Soldier(50, lobby, P + 3), Soldier(51, lobby, P + 3, {"mp_yard": -77}), Soldier(52, lobby, P + 3); proxy.start(); time.sleep(2)
    def move(who, server): ident = re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d\b" % who.s.getsockname()[1], proxy.control("mw sessions"))[1]; proxy.control(f"mw switch {ident} {server}"); return who.play(3)
    def on(who, server): server.players.setdefault(who.number, {"id": str(1000 + who.number), "name": "x", "address": "127.0.0.1:%d" % who.s.getsockname()[1]}); who.play(1.5); return who.number in server.players
    def logins(): return tuple(s.logins for s in servers)
    for who in (ann, bob, cat): who.play(1.2)
    told = move(ann, "custom"); check(told == ["mp_yard", "dm", "-77"] and not ann.loads(told), f"a player is moved, and told of the map's files {told}"); joined = ann.join(); check(joined == "mp_yard" and ann.got == yard and logins() == (0, 1, 0, 0), f"their game gets the {len(big) >> 20} MB from there and joins there ({joined}, {logins()})")
    check("release" in custom.asked and custom.entered[-1:] == [True], "where it lets go of who they were first"); check(proxy.wait("was sent /file/map/mp_yard.ff of custom"), "the log tells of it"); on(ann, custom)
    told = move(bob, "custom"); check(bob.loads(told) and not any(bob.got), "someone who has the files just loads it"); bob.play(6); told = move(bob, "lobby"); check(told == ["mp_stock1", "dm", "0"] and bob.loads(told), "and the game's own map after it"); bob.play(6)
    told = move(ann, "full"); check(not ann.loads(told) and ann.join() == "mp_pool" and ann.mod == "mods/two" and {k: ann.got.get(k) for k in both} == both and logins() == (0, 1, 1, 0), f"to another map with a mod, both of which it fetches ({logins()})"); on(ann, full)
    told = move(ann, "mod"); check(told == ["mp_stock2", "dm", "1"], f"to another mod on the game's own map, for which it has to leave {told}"); check(ann.join() == "mp_stock2" and ann.mod == "mods/one" and ann.got["mod.ff"] == modded["mod.ff"] and logins() == (0, 1, 1, 1), f"and gets that ({logins()})"); on(ann, mod)
    told = move(ann, "lobby"); check(told[2] == "1" and ann.join() == "mp_stock1" and ann.mod == "" and logins() == (1, 1, 1, 1), f"without a mod again, it leaves that behind ({logins()})"); on(ann, lobby)
    bob.play(1); move(bob, "custom"); bob.play(6); time.sleep(1.5); custom.players.pop(51, None); check(bob.join() == "mp_stock1" and logins()[0] == 2, "someone who leaves and comes back starts where everyone does")

    # A mod of many small files, as fast as they come, for someone who was moved and for someone who joins by themselves.
    many = {**{f"mod{i}.iwd": b"x" * (100 + i) for i in range(14)}, "mod.ff": b"mod" * 9}; mod.files = many; mod.mod = "mods/three"; time.sleep(1.5); fay = Soldier(53, lobby, P + 3); fay.play(1.2); move(fay, "mod")
    try: joined = fay.join()
    except OSError as e: joined = repr(e)
    check(joined == "mp_stock2" and fay.got == many, f"a mod of {len(many)} small files comes whole ({joined}, {len(fay.got)})"); on(fay, mod); move(fay, "lobby")
    lobby.files, lobby.mod = many, "mods/four"; time.sleep(1.5); gus = Soldier(54, custom, P + 3); custom.players.pop(54)
    try: joined = gus.join()
    except OSError as e: joined = repr(e)
    check(joined == "mp_stock1" and gus.got == many, f"also for someone new, if slower ({joined}, {len(gus.got)})"); lobby.files, lobby.mod = {}, ""; time.sleep(1.5)

    # A slow one, and one that is called off.
    move(cat, "custom"); time.sleep(2); cat.ask(b"getinfo abc"); slow = socket.create_connection(cat.to, 5); slow.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 4096); slow.sendall(b"GET /file/map/mp_yard.ff HTTP/1.1\r\n\r\n"); slow.recv(100); time.sleep(2)
    began = time.time(); check(cat.fetch("/file/map/mp_yard.ff") == big and time.time() - began < 5, "a slow download holds nobody up"); slow.close(); check(proxy.wait("mp_yard.ff of custom, [0-9]{5,7} bytes .*and broke off"), "one that is called off ends"); check(cat.join() == "mp_yard", "and can be done again")


def patient(proxy, P):
    """A move to another mod, with games that send a packet each second while they wait to join again, as a real IW4x does. Each time it is told
    to load a map, it begins to wait anew: ten seconds there, and three here."""
    files = {"mod.ff": b"mod" * 99}; lobby, mod = Host(P + 10, 1, "mp_stock1"), Host(P + 12, 2, "mp_stock2", mod="mods/one", files=files); proxy.network("mw", P + 3, {"lobby": lobby, "mod": mod}, game="iw4x", default="lobby")
    ann, bob, cat = (Soldier(50 + i, lobby, P + 3) for i in range(3)); proxy.start(); time.sleep(2)
    def told(who, seconds, every, until_told=99):
        """How often, while they send that often."""
        n, end, who.last = 0, time.time() + seconds, time.time(); who.s.setblocking(False); at = 0
        while time.time() < end and n < until_told:
            if time.time() >= at: who.s.sendto(struct.pack("<IhBii", who.sequence, who.number, 7, 0, 0) + b"\1", who.to); who.sequence += 1; at = time.time() + every
            try:
                if who.s.recv(9999).startswith(OOB + b"loadingnewmap"): n += 1; who.last = time.time()
            except OSError: time.sleep(.005)
        who.s.settimeout(1); return n
    def move(who, server): ident = re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d\b" % who.s.getsockname()[1], proxy.control("mw sessions"))[1]; proxy.control(f"mw switch {ident} {server}")
    for who in (ann, bob, cat): who.play(1.2)
    # A question just after it was told, and what it downloads then.
    dan = Soldier(54, lobby, P + 3); dan.play(1.5); threading.Thread(target=move, args=(dan, "mod"), daemon=True).start(); told(dan, 3, .01, 1); time.sleep(.3); found = dan.ask(b"getinfo abc"); got = dan.fetch("/list"); check("mods/one" in found and got and b"mod.ff" in got, f"a game that asks at once gets the files as well ({got})")
    move(ann, "mod"); first = told(ann, 2, .01, 1); more = told(ann, 9, 1.02); check((first, more) == (1, 0), f"a game that waits is told once ({first}, then {more} times more)")
    joined = ann.join(); check(joined == "mp_stock2" and ann.got == files, f"and gets the mod and joins, eleven seconds after it was told ({joined}, {list(ann.got)})")
    # It has not heard it, and plays on. Then it has.
    move(bob, "mod"); again = told(bob, 2.8, .02); quiet = told(bob, 6, 1.02); joined = bob.join(); check(2 <= again <= 4 and quiet == 0 and joined == "mp_stock2", f"one that plays on is told again, until it waits ({again}, {quiet}, {joined})")
    move(cat, "mod"); often = told(cat, 9, .02); late = told(cat, 5, .02); after = told(cat, 16, .02); check(3 <= often <= 4 and 1 <= late <= 4 and after == 0, f"but not for ever ({often}, later {late}, then {after})")
    # Few packets on a bad line, the first of which are lost with what it was told. And one that has asked something else since.
    lou = Soldier(57, lobby, P + 3); lou.play(1.5); move(lou, "mod"); told(lou, 1, .25); lou.s.sendto(OOB + b"getstatus abc", lou.to); early = told(lou, 8, .25); late = told(lou, 6, .25); check((early, late) == (0, 1), f"somebody with few packets is told once more, after a while ({early}, {late})")
    # A game that waits so long, and then asks: not again after that.
    max_ = Soldier(58, lobby, P + 3); max_.play(1.5); move(max_, "mod"); told(max_, 2, .01, 1); waits = told(max_, 9, 1.02); max_.ask(b"getinfo abc"); then = told(max_, 8, 1.02); check((waits, then) == (0, 0), f"nor is a game that waits for eleven seconds and has asked by then ({waits}, {then})")
    eve = Soldier(55, lobby, P + 3); eve.play(1.5); move(eve, "mod"); time.sleep(1.5)
    for _ in range(6): eve.ask(b"getinfo abc"); told(eve, 3.2, 1.02)
    last = eve.ask(b"getinfo abc"); check("mp_stock1" in last and "mods/one" not in last, f"whoever asks again and again ends up where everyone starts ({last[17:70]!r})")



def crowds(proxy, P):
    """What else someone may send there, and how many at a time."""
    big = os.urandom(1 << 20) * 48; yard = {"mp_yard.ff": big, "mp_yard.iwd": b"yard" * 999}; lobby = Host(P + 10, 1, "mp_stock1"); custom = Host(P + 12, 2, "mp_yard", -77, files=yard); servers = (lobby, custom)
    proxy.network("mw", P + 3, {"lobby": lobby, "custom": custom}, game="iw4x", default="lobby"); cat = Soldier(52, lobby, P + 3); proxy.start(); time.sleep(2); cat.play(1.2)
    def move(who, server): ident = re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d\b" % who.s.getsockname()[1], proxy.control("mw sessions"))[1]; proxy.control(f"mw switch {ident} {server}"); return who.play(3)
    move(cat, "custom"); time.sleep(2); cat.ask(b"getinfo abc"); check(cat.fetch("/map") is not None, "someone who was moved gets files")
    def closed(data, wait=3):
        with socket.create_connection(cat.to, 5) as s:
            s.settimeout(wait)
            try: s.sendall(data); return s.recv(99) == b""
            except ConnectionError: return True
            except TimeoutError: return False
    before = len(custom.requests + lobby.requests); get = b" HTTP/1.1\r\n\r\n"; wrong = [b"GET /info", b"GET /serverlist", b"GET /", b"GET /list/", b"GET /mapx", b"POST /map", b"GET /file/map/../../x.ff", b"GET /file/%2e%2e/x.iwd", b"GET /file/server.cfg", b"GET /file/a\\b.iwd", b"GET /map?x=1", b"GET http://x/map", b"GET /map\nX: y"]
    left = [w for w in wrong if not closed(w + get)]; check(not left and len(custom.requests + lobby.requests) == before, f"anything else reaches no server {left}"); check(closed(b"GET /map HTTP/1.1\r\nX: " + b"x" * 5000), "nor something long"); began = time.time(); check(closed(b"GET /map", 8) and time.time() - began < 7, "nor something that never ends")
    dan = Soldier(53, lobby, P + 3); time.sleep(.5); dan.play(1.2); move(dan, "custom"); time.sleep(2); dan.ask(b"getinfo abc"); dan.fetch("/map?password=" + "a" * 64); check(custom.requests[-1] == f"GET /map?password={'a' * 64} 127.0.0.1:{P + 12} 2", f"a file is asked for in the proxy's own words: {custom.requests[-1]}")
    # Few at a time.
    check(closed(b"", 1) is False and until(lambda: socket.create_connection(dan.to, 5, ("127.0.0.9", 0)).recv(1) == b"", 2), "a stranger gets nothing while the server where they would start has nothing"); lobby.more = "7"; time.sleep(.5)
    def hold(source):
        s = socket.create_connection(dan.to, 5, (source, 0)); s.setblocking(False); time.sleep(.05)
        try: return s if s.recv(1) else None
        except BlockingIOError: return s
        except OSError: return None
    def alive(s):
        try: return s is not None and s.recv(1) != b""
        except BlockingIOError: return True
        except OSError: return False
    held = [hold("127.0.0.9") for _ in range(5)] + [hold(f"127.0.0.{20 + i // 4}") for i in range(16)]; time.sleep(3.5); left = [alive(h) for h in held]  # they wait 3 s, and nobody may say nothing for 5
    check(sum(left[:5]) == 4, f"each address has only so many at once {left[:5]}"); check(sum(left) == 16, f"all strangers together too, and the rest wait a little for a place ({sum(left)})")
    check(dan.fetch("/map") is not None, "which leaves room for those who were moved"); time.sleep(3); check(alive(hold("127.0.0.9")) and not any(map(alive, held)), "and nobody keeps it for long without asking for something")
    # Those who take their time have to make room.
    lobby.files = yard; slow = []
    for i in range(16): s = socket.create_connection(dan.to, 5, (f"127.0.0.{40 + i // 4}", 0)); s.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 4096); s.sendall(b"GET /file/map/mp_yard.ff HTTP/1.1\r\n\r\n"); slow.append(s); time.sleep(.05)
    time.sleep(6); began = time.time(); check(dan.fetch("/file/map/mp_yard.ff", "127.0.0.60") == big and time.time() - began < 5, f"a newcomer gets their files though all places are taken by slow ones ({time.time() - began:.1f} s)"); [s.close() for s in slow]
    # The port is only open for as long as there is something to get.
    for s in servers: s.more = s.mod = ""
    def refused():
        try: socket.create_connection(dan.to, 3).close()
        except OSError: return True
    check(not refused(), "it stays open while a server may just be restarting"); check(until(refused, 35), "but without a custom map or a mod, nothing listens"); custom.more = "5"; check(until(lambda: not refused()), "until there is one again")


def waits(proxy, P):
    """Moves to a server that stands still, as one does that is just starting its next game."""
    a, b, c = (Server(P + 10 + 2 * i, i + 1, 8) for i in range(3)); proxy.network("w", P + 3, {"a": a, "b": b, "c": c}, default="a", game="t4mp"); proxy.write("shared/plugins/ServerCommand.json", "{}"); proxy.write("shared/plugins/Mover.json", "{}")
    proxy.write("plugins/Mover.cs", plugin("Mover", """context.Network.Subscribe<PlayerChat>((e, stop) => { _ = Go(); return ValueTask.CompletedTask;
            async Task Go() { var to = context.Network.FindServer(e.Text.Split(' ')[1])!; context.Logger.LogInformation("{Who} by plugin: {Result}", e.Player.Name, await e.Player.MoveToAsync(to) switch { Plulocity.Api.Players.NotMoved no => no.Reason, _ => "moved" }); } });"""))
    ann, bob, cat, dan, eve = everyone = [Player(n, 50 + i, a, P + 3) for i, n in enumerate(("Ann", "Bob", "Cat", "Dan", "Eve"))]; proxy.start(); time.sleep(3.5)
    def told(who): return [t for n, t in a.told + b.told + c.told if n == who.number]
    def on(who, server): return who.number in server.players and bool(who.maps)
    for p in everyone: p.longest = 0
    b.frozen = time.time() + 3; a.typed.append("50 server b"); a.typed.append("! 51 all go b"); began = time.time()
    check(until(lambda: on(ann, b) and on(bob, b), 8), f"both get there once it goes on, after {time.time() - began:.1f} s"); time.sleep(.5)
    check(told(ann) == ["b is restarting, moving you in a moment"], f"who asked for it is told once {told(ann)}"); check(told(bob) == [] and "Bob by plugin: moved" in proxy.news, f"who did not is told nothing {told(bob)}"); check(max(ann.longest, bob.longest) < .6, f"they played on meanwhile ({ann.longest:.2f} s, {bob.longest:.2f} s)")
    # Another one instead, and someone who leaves.
    b.frozen = time.time() + 30; a.typed.append("52 server b"); a.typed.append("! 53 all go b"); a.typed.append("54 server b"); time.sleep(1.5); a.typed.append("52 server c"); check(until(lambda: on(cat, c), 3), "another command takes the place of one that waits")
    eve.leave(); a.players.pop(54); began = time.time(); check(until(lambda: "Dan by plugin: b did not come back" in proxy.news, 14), f"it gives up in the end, and says so in plain words ({time.time() - began:.1f} s)"); check(53 in a.players and told(dan) == [] and dan.longest < .6, "the player has noticed nothing")
    check(told(cat) == ["b is restarting, moving you in a moment"] and 52 in c.players and 52 not in b.players, f"the first command is forgotten {told(cat)}"); check(len(told(eve)) == 1 and 54 not in b.players, f"and so is that of someone who left {told(eve)}")
    b.frozen = 0; time.sleep(.6); b.frozen = time.time() + 30  # by now it counts as down
    a.typed.append("53 server b"); check(until(lambda: len(told(dan)) == 2, 14) and told(dan)[1] == "b did not come back, try again in a moment", f"with a command they are told {told(dan)}")
    b.frozen = 0; c.slots = 1; time.sleep(1); a.told.clear(); began = time.time(); a.typed.append("53 server c"); check(until(lambda: told(dan), 3) and "full" in told(dan)[0] and time.time() - began < 1, f"a full server is said to be so at once {told(dan)}")


def asks(proxy, P):
    """In World at War multiplayer, the game asks what is on before it joins, and takes the mod from that answer."""
    hub, modded = Fetcher(P + 10, 1, map="mp_castle"), Fetcher(P + 12, 2, map="mp_custom"); modded.mod = "mods/other"; proxy.network("mp", P + 3, {"hub": hub, "modded": modded}, game="t4mp", default="hub"); fay, gus = Player("Fay", 60, hub, P + 3), Player("Gus", 61, hub, P + 3); proxy.start(); time.sleep(3)
    def info(who): who.info = ""; who.sock.sendto(OOB + b"getinfo abc", who.to); until(lambda: who.info, 2); return who.info
    def send(who, *what): [(who.sock.sendto(OOB + w, who.to), time.sleep(.3)) for w in what]
    ident = re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d\b" % fay.sock.getsockname()[1], proxy.control("mp sessions"))[1]; proxy.control(f"mp switch {ident} modded"); until(lambda: fay.maps); fay.quiet = True; time.sleep(3)
    told = [info(fay)]; send(fay, b"moddl_list"); check(info(gus) == "mp_castle", "someone else is told of the usual server"); time.sleep(16); told.append(info(fay)); send(fay, b"moddl_list", b"getchallenge 1"); check(told == ["mp_custom"] * 2 and (hub.logins, modded.logins) == (0, 1), f"whoever has to join again is told of the server they are going to {told}, and joins there ({hub.logins}, {modded.logins})")


def stays(proxy, P):
    """Someone is moved to a mod that their game does not have, in those where it stays connected and downloads: up to Call of Duty 2."""
    for i, game in enumerate(("cod2", "coduo")):
        at = P + 10 + 10 * i; lobby, custom = Fetcher(at, 1, map="mp_carentan"), Fetcher(at + 2, 2, map="mp_custom"); custom.mod = "mods/custom"; proxy.network(game, P + 3 + i, {"lobby": lobby, "custom": custom}, game=game, default="lobby")
        ann, bob = Player("Ann", 60 + 2 * i, lobby, P + 3 + i), Player("Bob", 61 + 2 * i, lobby, P + 3 + i); setattr(proxy, game, (lobby, custom, ann, bob))
    proxy.start(); time.sleep(3)
    for game in ("cod2", "coduo"):
        lobby, custom, ann, bob = getattr(proxy, game)
        def move(who): ident = re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d\b" % who.sock.getsockname()[1], proxy.control(f"{game} sessions"))[1]; proxy.control(f"{game} switch {ident} custom")
        for who in (ann, bob): move(who)
        check(until(lambda: ann.maps and bob.maps), f"{game}: two are moved"); ann.quiet = bob.quiet = True
        # Once a second, as they do then. Longer than it takes until someone counts as gone.
        for _ in range(14): time.sleep(1); ann.sock.sendto(struct.pack("<IhBii", ann.sequence, ann.number, 7, 0, 0) + b"\1", ann.to); ann.sequence += 1; bob.sock.sendto(struct.pack("<IhBii", bob.sequence, bob.number, 7, 0, 0) + b"\1", bob.to); bob.sequence += 1
        ann.quiet = False; time.sleep(.5); check(ann.number in custom.players and ann.gone is None and len(ann.maps) == 1 and re.search(r":%d on custom" % ann.sock.getsockname()[1], proxy.control(f"{game} sessions")) and "Ann (1060) left" not in proxy.news and "Ann (1062) left" not in proxy.news, "whoever downloads for a while stays there, with one loading screen")
        custom.players.pop(bob.number); time.sleep(2); bob.sock.sendto(OOB + b"getchallenge 1", bob.to); time.sleep(.5); check((lobby.logins, custom.logins) == (1, 0), f"whoever gives up and joins again starts where everyone does ({lobby.logins}, {custom.logins})")


def leaves(proxy, P):
    """Someone in Call of Duty 4 is moved to another mod, which their game only takes on when it joins. Their own server has it leave and come back."""
    lobby, custom, twin = Fetcher(P + 10, 1, map="mp_crash"), Fetcher(P + 12, 2, slots=9, map="mp_custom"), Fetcher(P + 14, 3, map="mp_strike"); custom.mod = "mods/custom"; proxy.network("four", P + 3, {"lobby": lobby, "custom": custom, "twin": twin}, game="cod4x", default="lobby")
    a, b, c = Fetcher(P + 20, 1, map="mp_carentan"), Fetcher(P + 22, 2, map="mp_custom"), Fetcher(P + 24, 3, map="mp_carentan"); a.allowed, b.allowed, c.allowed, c.mod = "11", "22", "11", "mods/custom"; proxy.network("two", P + 4, {"a": a, "b": b, "c": c}, game="cod2", default="a")
    ann, bob, cat = Player("Ann", 70, lobby, P + 3), Player("Bob", 71, lobby, P + 3), Player("Cat", 72, lobby, P + 3); proxy.start(); time.sleep(3)
    where = lambda who: re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d on (\w+)" % who.sock.getsockname()[1], proxy.control("four sessions"))
    def move(who, server): return proxy.control(f"four switch {where(who)[1]} {server}")
    lobby.not_yet = 3; ann.maps.clear(); said = move(ann, "custom"); check("ok" in said and lobby.asked.count("rejoin") == 4 and "import" not in custom.asked, f"their server is asked until their game knows what to do, and they are not handed over ({said.strip()})"); check(until(lambda: ann.maps == ["mp_crash"]) and until(lambda: "announced" in lobby.asked), f"then they are told of the map they are on ({ann.maps})")
    check("ok" in move(ann, "custom") and lobby.asked.count("rejoin") == 4, "once is enough"); time.sleep(3); check(where(ann)[2] == "lobby" and ann.gone is None and "Ann (1070) left" not in proxy.news, "they are where they were until they leave")
    ann.quiet = True; ann.sock.sendto(OOB + b"getchallenge 1", ann.to); time.sleep(.5); check((lobby.logins, custom.logins) == (0, 0), "a login right after they played is not believed yet")
    time.sleep(1.5); ann.sock.sendto(OOB + b"getchallenge 1", ann.to); check(until(lambda: custom.logins == 1) and lobby.logins == 0, f"the next one goes to the server they were sent to ({lobby.logins}, {custom.logins})"); check(proxy.wait(r"#\d+ has gone"), "for plugins they have left")
    lobby.players.pop(70); ann.sock.sendto(OOB + b"connect x", ann.to); time.sleep(.3); custom.players[70] = {"id": "1070", "name": "Ann", "address": "127.0.0.1:%d" % ann.sock.getsockname()[1]}; ann.quiet = False; check(until(lambda: "Ann (1070) joined on custom" in proxy.news), "and joined")
    ann.quiet = True; custom.players.pop(70); time.sleep(2); ann.sock.sendto(OOB + b"getchallenge 1", ann.to); time.sleep(.5); check((lobby.logins, custom.logins) == (1, 1), f"whoever leaves later starts where everyone does ({lobby.logins}, {custom.logins})")
    check("ok" in move(bob, "twin") and "import" in twin.asked and lobby.asked.count("rejoin") == 4 and where(bob)[2] == "twin", "with the same mod they are handed over as ever")
    dan = Player("Dan", 73, lobby, P + 3); time.sleep(1.5); before = lobby.logins, custom.logins; check("ok" in move(dan, "custom"), "another is sent"); dan.quiet = True; lobby.players.pop(73); time.sleep(32)
    dan.sock.sendto(OOB + b"getchallenge 1", dan.to); time.sleep(.5); check((lobby.logins - before[0], custom.logins - before[1]) == (1, 0), "whoever quits instead, and joins later, starts where everyone does")
    lobby.not_yet = 999; said = move(cat, "custom"); check("not ready" in said and where(cat)[2] == "lobby", f"someone whose game does not answer stays ({said.strip()})")
    custom.asked.clear(); lobby.stop(); check(until(lambda: where(cat)[2] == "twin", 12) and "import" not in custom.asked, "when a server goes down, its players only go to one with the same mod")
    # Call of Duty 2 minds the mod only if sv_pure is on, but then any other file as well.
    eve, fay = Player("Eve", 80, a, P + 4), Player("Fay", 81, a, P + 4); check(until(lambda: len(re.findall(r" on a\b", proxy.control("two sessions"))) == 2, 15), "two play Call of Duty 2"); time.sleep(1)
    here = lambda who: re.search(r"#?(\d+)[^\n]*127\.0\.0\.1:%d on (\w+)" % who.sock.getsockname()[1], proxy.control("two sessions"))
    proxy.control(f"two switch {here(eve)[1]} b"); check(a.asked.count("rejoin") == 1 and "import" not in b.asked and here(eve)[2] == "a", "Call of Duty 2: to a server with other files they leave and join")
    proxy.control(f"two switch {here(fay)[1]} c"); check(a.asked.count("rejoin") == 1 and "import" in c.asked and here(fay)[2] == "c", "with the same ones they are handed over")
    # An agent from before says nothing of files, and may well have the same.
    c.allowed = ""; time.sleep(1.5); proxy.control(f"two switch {here(fay)[1]} b"); check(b.asked.count("import") == 1 and here(fay)[2] == "b", "nor do they leave if one of the two agents does not say, as before an update"); b.allowed = "any"; b.asked.clear(); time.sleep(5)
    proxy.control(f"two switch {here(fay)[1]} a"); check("rejoin" in b.asked and "import" not in a.asked, "but they do if one says that any will do, and the other does not")
    # Someone is told to leave and does not, as their game took no notice.
    b.asked.clear(); time.sleep(2); proxy.control(f"two switch {here(fay)[1]} a"); check("rejoin" not in b.asked, "just after, another move changes nothing"); time.sleep(6); proxy.control(f"two switch {here(fay)[1]} a"); check(b.asked.count("rejoin") == 1, f"if they still play later, they are told again ({b.asked.count('rejoin')})")
    # Their server changes maps just after their game was told what to do then, which it does before it can hear otherwise.
    gus, hal = Player("Gus", 82, a, P + 4), Player("Hal", 83, a, P + 4); check(until(lambda: here(gus) and here(hal), 8), "two more play"); time.sleep(1); a.changes_map = True
    a.not_yet = 2; said = proxy.control(f"two switch {here(gus)[1]} b"); gus.quiet = True; check("not ready" in said, f"their server changes maps in the middle of it ({said.strip()})"); time.sleep(3); gus.quiet = False; time.sleep(.2); gus.quiet = True; a.players.pop(82); time.sleep(1.5); before = a.logins, b.logins
    gus.sock.sendto(OOB + b"getchallenge 1", gus.to); time.sleep(.5); check((a.logins - before[0], b.logins - before[1]) == (0, 1), f"if they leave and join again all the same, it is where they wanted to go ({a.logins - before[0]}, {b.logins - before[1]})")
    a.not_yet = 2; proxy.control(f"two switch {here(hal)[1]} b"); a.changes_map = False; time.sleep(7); before = a.logins, b.logins, a.asked.count("rejoin"); hal.quiet = True; a.players.pop(83); time.sleep(1.5); hal.sock.sendto(OOB + b"getchallenge 1", hal.to); time.sleep(.5)
    check((a.logins - before[0], b.logins - before[1]) == (1, 0), f"but not if they have played on since ({a.logins - before[0]}, {b.logins - before[1]})")
    # The proxy starts over in between: they play on, and whoever leaves starts where everyone does.
    proxy.stop(); proxy.start(); check(until(lambda: here(fay) and here(fay)[2] == "b", 15), "after a restart of the proxy they are where they were"); fay.quiet = True; time.sleep(2); before = a.logins, b.logins; fay.sock.sendto(OOB + b"getchallenge 1", fay.to); time.sleep(1)
    check((a.logins - before[0], b.logins - before[1]) == (1, 0), f"and log in where everyone starts ({a.logins - before[0]}, {b.logins - before[1]})")


def told_to(proxy, net, who, server):
    at = (who.sock if hasattr(who, "sock") else who.s).getsockname(); found = re.search(r"#?(\d+)[^\n]*%s:%d on (\w+)" % (re.escape(at[0]), at[1]), proxy.control(net + " sessions"))
    return proxy.control(f"{net} switch {found[1]} {server}") if server else found and found[2]


def forged(proxy, P):
    """Packets that others send with the address of someone who was moved, and is loading. What the server says goes to that address, so they do not hear it."""
    plain, other = Fetcher(P + 10, 1, map="mp_castle"), Fetcher(P + 12, 2, map="mp_b"); proxy.network("waw", P + 3, {"plain": plain, "other": other}, game="t4mp", default="plain")
    lobby, custom = Host(P + 14, 1, "mp_stock1"), Host(P + 16, 2, "mp_stock2"); custom.challenge = 987654; proxy.network("mw", P + 4, {"lobby": lobby, "custom": custom}, game="iw4x", default="lobby")
    first, second = Fetcher(P + 18, 1, map="zm_zod"), Fetcher(P + 20, 2, map="zm_castle"); proxy.network("bo", P + 5, {"first": first, "second": second}, game="boiii", default="first")
    for s in (plain, other, lobby, custom, first, second): s.strict = True
    ann, cat, dan = Player("Ann", 50, plain, P + 3), Soldier(51, lobby, P + 4), Fan(52, first, P + 5); proxy.start(); time.sleep(3)
    told_to(proxy, "waw", ann, "other"); until(lambda: ann.maps); ann.quiet = True; time.sleep(2)
    for what in (b"getchallenge 1", b"connect 1", b"connectReq", b"getchallenge 1", b'connect "\\challenge\\2"', b"moddl_list"): ann.sock.sendto(OOB + what, ann.to); time.sleep(.5)
    ann.quiet = False; time.sleep(6); check(50 in other.players and "release" not in other.asked and ann.gone is None and told_to(proxy, "waw", ann, None) == "other", f"World at War: someone who loads stays, whatever comes from their address ({other.asked.count('release')}, {ann.gone})")
    cat.play(1.2); told_to(proxy, "mw", cat, "custom"); cat.play(3); time.sleep(2)
    for what in (b"getinfo x", b"getchallenge 1", b"getchallenge 1"): cat.s.sendto(OOB + what, cat.to); time.sleep(.5)
    cat.connect("1"); time.sleep(.3); cat.connect("98765"); cat.connect("9876543"); time.sleep(.7); check(51 in custom.players and "release" not in custom.asked, "Modern Warfare 2: also with a login that has another challenge"); cat.play(3); check(51 in custom.players and "release" not in custom.asked and told_to(proxy, "mw", cat, None) == "custom", "and when they play on")
    cat.connect("987654"); time.sleep(1); check("release" not in custom.asked, "and later, as they are who they were")
    dan.play(1.2); told_to(proxy, "bo", dan, "second"); dan.play(3); time.sleep(2)
    for what in (b"getinfo x", b"getchallenge 1", b"connect 1", b"connect 1"): dan.s.sendto(OOB + what, dan.to); time.sleep(.5)
    dan.play(4); check(52 in second.players and "release" not in second.asked and told_to(proxy, "bo", dan, None) == "second", "Black Ops III: the same")


def claims(proxy, P):
    """Play from the address of someone who is silent, as while they load a map, under another connection id."""
    a, b = Server(P + 10, 1, slots=8), Server(P + 12, 2, slots=8, map="mp_b"); proxy.write("plugins/Watch.cs", plugin("Watch", """context.Network.Subscribe<PlayerLeft>((e, s) => { context.Logger.LogInformation("saw {P} leave", e.Player.Name); return ValueTask.CompletedTask; });""")); proxy.write("shared/plugins/Watch.json", "{}")
    proxy.network("waw", P + 3, {"a": a, "b": b}, game="t4mp", default="a"); ann, bob, cat, dan = (Player(n, 50 + i, a, P + 3) for i, n in enumerate(("Ann", "Bob", "Cat", "Dan"))); proxy.start(); time.sleep(3)
    def play(who, number): who.sock.sendto(struct.pack("<IhBii", 9, number, 7, 0, 0) + b"\1", who.to)
    told_to(proxy, "waw", ann, "b"); until(lambda: ann.maps); ann.quiet = True; time.sleep(1.5); play(ann, 777); time.sleep(4); play(ann, 777); time.sleep(1)
    check(ann.gone is None and "saw Ann leave" not in proxy.news, f"two such packets do not make someone leave who is loading ({ann.gone}, {'saw Ann leave' in proxy.news})")
    ann.quiet = False; ann.heard = time.time(); time.sleep(1); check(time.time() - ann.heard < .3 and told_to(proxy, "waw", ann, None) == "b", "they play on where they were")
    bob.quiet = True; time.sleep(1.5); stop = time.time() + 6; bob.longest = 0; bob.heard = time.time(); play(bob, 778); bob.quiet = False
    while time.time() < stop: play(bob, 778); time.sleep(.2)
    check(bob.gone is None and bob.longest < .6, f"nor do many keep someone out who comes back from loading ({bob.gone}, {bob.longest:.1f} s)")
    # After a forged login their old session is gone, and there is nobody yet to be protected.
    cat.quiet = True; time.sleep(1.5); cat.sock.sendto(OOB + b"getchallenge 1", cat.to); time.sleep(.3); play(cat, 779); time.sleep(3.5); play(cat, 779); time.sleep(.5); check(cat.gone is None, "also after a forged login"); cat.longest = 0; cat.heard = time.time(); cat.quiet = False; stop = time.time() + 4
    while time.time() < stop: play(cat, 779); time.sleep(.2)
    check(cat.gone is None and cat.longest < .6 and told_to(proxy, "waw", cat, None) == "a", f"and they get back in ({cat.gone}, {cat.longest:.1f} s)")
    # What this is for: a router gives the port of someone who has left to someone else behind it, in the middle of the game.
    bob.quiet = dan.quiet = True; a.players.pop(51, None); time.sleep(2.5); bob.number, bob.sequence, bob.message = 53, dan.sequence, dan.message; bob.maps.clear(); bob.gone = None; bob.heard = time.time(); bob.quiet = False; time.sleep(1.5); check(time.time() - bob.heard < .3 and bob.gone is None and told_to(proxy, "waw", bob, None) == "a", "someone else at that address goes on playing there")


def beside(proxy, P):
    """A login from the address of someone who is loading a map may be forged, so it goes on beside their session. And whoever does log in again gets in."""
    a, b, c = Fetcher(P + 10, 1, slots=9), Fetcher(P + 12, 2, slots=9, map="mp_b"), Fetcher(P + 14, 3, slots=9, map="mp_custom"); c.mod = "mods/custom"
    proxy.write("plugins/Watch.cs", plugin("Watch", """context.Network.Subscribe<PlayerLeft>((e, s) => { context.Logger.LogInformation("saw {P} leave", e.Player.Name); return ValueTask.CompletedTask; });""")); proxy.write("shared/plugins/Watch.json", "{}")
    for s in (a, b, c): s.strict = True
    proxy.network("waw", P + 3, {"a": a, "b": b, "c": c}, game="t4mp", default="a"); ann, bob, cat, dan, eve = (Player(n, 50 + i, a, P + 3) for i, n in enumerate(("Ann", "Bob", "Cat", "Dan", "Eve"))); proxy.start(); time.sleep(3)
    say = lambda who, *what: [(who.sock.sendto(OOB + w, who.to), time.sleep(.3)) for w in what]; left = lambda name: f"saw {name} leave" in proxy.news
    # Forged, while she loads.
    told_to(proxy, "waw", ann, "b"); until(lambda: ann.maps); ann.quiet = True; time.sleep(1.5); a.questions.clear(); b.questions.clear(); say(ann, b"connectReq", b"moddl_list", b"getchallenge 1", b'connect "\\challenge\\2\\"', b"getinfo x"); time.sleep(.5)
    check(not left("Ann") and (a.questions, b.questions) == (["connectReq", "moddl_list"], []), f"a forged login while someone loads does not end their session ({a.questions}, {b.questions})"); ann.quiet = False; ann.heard = time.time(); time.sleep(1.5); check(not left("Ann") and time.time() - ann.heard < .3 and told_to(proxy, "waw", ann, None) == "b", "they play on")
    # Her own, as when the game has crashed while it loaded.
    told_to(proxy, "waw", bob, "b"); until(lambda: bob.maps); bob.quiet = True; time.sleep(1.5); logins = a.logins; say(bob, b"connectReq", b"moddl_list", b"getchallenge 1", b'connect "\\name\\Bob\\xuid\\41b\\challenge\\1\\qport\\51"'); check(a.logins == logins + 1, "someone who logs in again from there is let in"); b.players.pop(51, None)
    a.players[51] = {"id": "1051", "name": "Bob", "address": "127.0.0.1:%d" % bob.sock.getsockname()[1]}; bob.quiet = False; bob.heard = time.time(); check(until(lambda: left("Bob"), 3), "their old session ends then"); time.sleep(1.5); check(time.time() - bob.heard < .3 and bob.gone is None and told_to(proxy, "waw", bob, None) == "a", f"and they play where they logged in ({bob.gone})")
    # Back at once from being told to join again, before their last packet is a second old.
    told_to(proxy, "waw", cat, "c"); until(lambda: cat.maps); time.sleep(.5); cat.quiet = True; time.sleep(.2); say(cat, b"connectReq", b"getchallenge 1"); answered = c.logins
    if TICKETS and not answered: time.sleep(2); say(cat, b"getchallenge 1")  # it is only believed the second time, as a game asks for as long as nobody answers
    say(cat, b'connect "\\challenge\\1\\"'); c.players[52] = {"id": "1052", "name": "Cat", "address": "127.0.0.1:%d" % cat.sock.getsockname()[1]}
    c.first.pop(52, None); cat.maps.clear(); cat.quiet = False; time.sleep(3); check(52 in c.first and cat.maps == [], f"someone who joins again very fast is heard by their server, and not told once more ({52 in c.first}, {len(cat.maps)})")
    # Others ask in their name while they download. Then their own question, and login.
    told_to(proxy, "waw", dan, "c"); until(lambda: dan.maps); dan.quiet = True; time.sleep(2); say(dan, b"connectReq")
    for _ in range(4): time.sleep(15.3); say(dan, b"connectReq")
    time.sleep(16); before = a.logins, c.logins; c.questions.clear(); say(dan, b"connectReq", b"moddl_list", b"getchallenge 1"); check((a.logins - before[0], c.logins - before[1]) == (0, 1) and c.questions == ["connectReq", "moddl_list"], f"questions that others ask in someone's name do not cost them their destination ({a.logins - before[0]}, {c.logins - before[1]}, {c.questions})")
    # Someone who has had their tries, and needs a while for the mod of the server where everyone starts.
    a.mod = "mods/first"; fay = Player("Fay", 55, a, P + 3); time.sleep(4); told_to(proxy, "waw", fay, "c"); until(lambda: fay.maps); fay.quiet = True; time.sleep(2); say(fay, b"connectReq")
    for _ in range(3): time.sleep(15.3); say(fay, b"connectReq")
    a.players.pop(55, None); time.sleep(12); before = a.logins, c.logins; say(fay, b"getchallenge 1"); check((a.logins - before[0], c.logins - before[1]) == (1, 0), f"whoever has had their tries logs in where they were told, also after a while ({a.logins - before[0]}, {c.logins - before[1]})"); a.mod = ""; time.sleep(1.5)
    # The copy for a rescue is kept too.
    told_to(proxy, "waw", eve, "b"); until(lambda: eve.maps); eve.quiet = False; time.sleep(6); eve.quiet = True; time.sleep(1.5); say(eve, b"connectReq", b"getchallenge 1"); eve.quiet = False; eve.maps.clear(); time.sleep(.3); b.stop(); check(until(lambda: told_to(proxy, "waw", eve, None) in ("a", "c"), 12), "and they can still be rescued if their server dies just then")


def between(proxy, P):
    """Black Ops III and Modern Warfare 2: between the map they were told of and their first question. And two players behind one address who fetch from different servers."""
    a, b = Fetcher(P + 10, 1, slots=9, map="zm_zod"), Fetcher(P + 12, 2, slots=9, map="zm_custom"); proxy.network("bo", P + 3, {"a": a, "b": b}, game="boiii", default="a")
    lobby, yard, pool = Host(P + 14, 1, "mp_stock1"), Host(P + 16, 2, "mp_yard", 77, files={"mp_yard.ff": b"y" * 5000}), Host(P + 18, 3, "mp_pool", 88, files={"mp_pool.ff": b"p" * 5000}); proxy.network("mw", P + 4, {"lobby": lobby, "yard": yard, "pool": pool}, game="iw4x", default="lobby")
    ann, bob, cat, dan, eve = Fan(50, a, P + 3), Fan(51, a, P + 3), Soldier(52, lobby, P + 4), Soldier(53, lobby, P + 4), Soldier(54, lobby, P + 4); proxy.start(); time.sleep(2)
    for who, forged in ((ann, OOB + b"getchallenge 1"), (bob, struct.pack("<BBqq", 0, 0xE0, 0, 999) + b"\x80" + bytes(20))):
        who.play(1.3); told_to(proxy, "bo", who, "b"); who.play(3); b.players.pop(who.number, None); time.sleep(2.2); who.s.sendto(forged, who.to); time.sleep(1); before = a.logins, b.logins; told = who.map(); who.ask(b"getchallenge 1"); check((told, a.logins - before[0], b.logins - before[1]) == ("zm_custom", 0, 1), f"a forged packet before their first question does not cost them their destination ({told}, {a.logins - before[0]}, {b.logins - before[1]})"); time.sleep(1.2)
    for who, where in ((cat, "pool"), (dan, "yard")): who.play(1.2); told_to(proxy, "mw", who, where); who.play(3)
    time.sleep(3); cat.ask(b"getinfo x"); time.sleep(.2); dan.ask(b"getinfo x"); first = dan.fetch("/map"); time.sleep(3.3); cat.ask(b"getinfo x"); second = dan.fetch("/map"); check(first == second and b"mp_yard" in (first or b""), f"someone who downloads goes on with the same server, whatever others at their address ask ({first and first[:30]}, {second and second[:30]})")
    time.sleep(11); cat.ask(b"getinfo x"); check(b"mp_pool" in (cat.fetch("/map") or b""), "after that, it is the other one's turn")
    # Their tries are used up before they have begun to download.
    eve.play(1.2); told_to(proxy, "mw", eve, "yard"); eve.play(3); time.sleep(3); eve.ask(b"getinfo x")
    for _ in range(3): time.sleep(3.2); eve.ask(b"getinfo x")
    check(b"mp_yard" in (eve.fetch("/map") or b""), "nor does it keep someone from what they were told to fetch")


SESSION = b"SESSION8"
class Online(Fetcher):
    """A Black Ops server that is logged in to the online service, whose players greet it first."""
    def start(self): super().start(); self.others = soon(lambda: bound(self.agent)); threading.Thread(target=self.play, args=(self.others,), daemon=True).start()  # where its own players come in
    def answer(self, command, m): return ("", SESSION) if command == "session" else super().answer(command, m)
    def reply(self, game, p, sender):
        if p[0] in (1, 3, 13): return self.send(game, bytes([{1: 2, 3: 4, 13: 12}[p[0]], 2, 0, 16]) + b"hi", sender)
        super().reply(game, p, sender)


def wrapped(proxy, P):
    """Black Ops, whose players wrap what they send. A greeting with the address of someone who loads does not take that from them."""
    a, b = Online(P + 10, 1, slots=8, map="mp_nuked"), Fetcher(P + 12, 2, slots=8, map="mp_b"); proxy.network("bo", P + 3, {"a": a, "b": b}, game="t5mp", default="a")
    class One:
        def __init__(self, number, server): self.s = bound(0); self.s.settimeout(1); self.to, self.tag, self.n, self.number = ("127.0.0.1", P + 3), os.urandom(8), 0, number; server.players[number] = {"id": str(1000 + number), "name": f"One{number}", "address": "127.0.0.1:%d" % self.s.getsockname()[1]}
        def greet(self, *kinds): return [(self.s.sendto(bytes([k, 2, 0, 0]) + b"x" * 25 + (SESSION + b"k" * 40 if k == 3 else b""), self.to), self.s.recv(4096)[:1])[1] for k in kinds]
        def wrap(self, p): q = p + b"\1" * (-len(p) % 8); self.n += 1; self.s.sendto(struct.pack("<BBHH", 6, 2, 7, self.n) + self.tag + struct.pack("<H", len(p)) + bytes(c ^ SESSION[i % 8] for i, c in enumerate(q)), self.to)
        def play(self, seconds):
            end, heard = time.time() + seconds, 0
            while time.time() < end:
                self.wrap(struct.pack("<IhBii", 9, self.number, 7, 0, 0) + b"\1" * 5); time.sleep(.05); self.s.setblocking(False)
                try:
                    while True: heard += self.s.recv(4096)[0] == 6
                except OSError: pass
                self.s.settimeout(1)
            return heard
    ann, bob, cat = One(50, a), One(51, a), One(52, a); proxy.start(); time.sleep(4)
    for who in (ann, bob, cat): who.greet(13, 1, 3); heard = who.play(3); check(heard > 20, f"someone plays ({heard})")
    for who in (ann, bob, cat): told_to(proxy, "bo", who, "b"); who.play(.5)
    time.sleep(1.5); ann.greet(1); time.sleep(.5); check(ann.play(3) > 20 and told_to(proxy, "bo", ann, None) == "b", "after one forged greeting while they load, they play on")
    # And a game that starts over does get in.
    bob.tag, bob.n = os.urandom(8), 0; bob.greet(1, 3); bob.wrap(OOB + b'getchallenge 41b "good.1051.One51" 5417'); time.sleep(.3); bob.wrap(OOB + b'connect "\\name\\One51\\challenge\\1\\steamid\\0000041b01000000\\bdOnlineUserID\\10000000000041b"'); time.sleep(.5); b.players.pop(51, None); a.players[51] = {"id": "1051", "name": "One51", "address": "127.0.0.1:%d" % bob.s.getsockname()[1]}
    # Or logs in again without greeting anew, though somebody else has greeted in their name.
    cat.greet(1); cat.wrap(OOB + b'getchallenge 41c "good.1052.One52" 5417'); time.sleep(.3); cat.wrap(OOB + b'connect "\\name\\One52\\challenge\\1\\steamid\\0000041c01000000\\bdOnlineUserID\\10000000000041c"'); time.sleep(.5); b.players.pop(52, None); a.players[52] = {"id": "1052", "name": "One52", "address": "127.0.0.1:%d" % cat.s.getsockname()[1]}
    heard = cat.play(3); check(heard > 20 and told_to(proxy, "bo", cat, None) == "a", f"someone who only logs in again gets in too ({heard})")
    heard = bob.play(4); check(heard > 20 and told_to(proxy, "bo", bob, None) == "a", f"someone who greets and logs in again gets in ({heard})")


WATCH = """context.Network.Subscribe<PlayerJoined>((e, s) => { context.Logger.LogInformation("saw {P} join", e.Player.Name); return ValueTask.CompletedTask; });
context.Network.Subscribe<PlayerLeft>((e, s) => { context.Logger.LogInformation("saw {P} leave", e.Player.Name); return ValueTask.CompletedTask; });"""
def real_network(proxy, P, name, at, game, count, settings={}, **more):
    """Servers a, b, c, of which players join the first."""
    servers = [Real(P + at + 2 + 4 * i, i + 1, slots=16, map=f"mp_{c}", game=game, online=game == "t5mp" and i == 0, **more) for i, c in enumerate("abc"[:count])]
    proxy.write("plugins/Watch.cs", plugin("Watch", WATCH)); proxy.write("shared/plugins/Watch.json", "{}"); proxy.network(name, P + at, dict(zip("abc", servers)), game=game, default="a", **settings); return servers
def seen(proxy, who): return "".join("+" if w == "join" else "-" for w in re.findall(rf"saw {who.name} (join|leave)", proxy.said))
def all_on(*people): return until(lambda: all(p.joined for p in people), 15) and (time.sleep(2.5) or True)
def loading_on_b(proxy, net, who, wait=1): told_to(proxy, net, who, "b"); until(lambda: who.maps, 3); time.sleep(wait)


def comeback(proxy, P):
    """Someone crashes while they load, and logs in again. The server they do that at goes away before it has answered."""
    games = "t4mp", "boiii"; nets = {g: real_network(proxy, P, g, 4 + 20 * i, g, 3) for i, g in enumerate(games)}
    people = {g: [Person(f"{n}{i}", P + 4 + 20 * i, g, load=6) for n in ("Ann", "Bob", "Cat")] for i, g in enumerate(games)}; proxy.start(); time.sleep(4)
    for g in games: [p.join() for p in people[g]]
    check(all_on(*[p for g in games for p in people[g]]), "all log in and play")
    for g in games:
        (a, b, c), (ann, bob, cat) = nets[g], people[g]
        # Again within a second of the last packet, as after a crash in the middle of the game.
        cat.crash(); time.sleep(.2); cat.join(); check(until(lambda: cat.joined, 9) and (time.sleep(1.5) or cat.plays) and not cat.gone, f"{g}: someone who is back within a second gets in ({cat.joined and round(cat.joined, 1)} s, {cat.gone})")
        for who, what in ((ann, "is closed"), (bob, "dies")):
            loading_on_b(proxy, g, who); who.crash(); time.sleep(2); a.mute(b"getchallenge", b"connect "); who.join(); time.sleep(1)
            proxy.control(f"{g} drain a") if who is ann else a.stop(); took = until(lambda: who.joined, 14) and who.joined; time.sleep(1.5); check(took and who.plays, f"{g}: the server where someone logs in {what}, and they get in elsewhere ({took and round(took, 1)} s)")
            if who is ann: proxy.control(f"{g} resume a"); a.takes = lambda p: None; time.sleep(1)


def counted(proxy, P):
    """Nobody is on twice, however they come back."""
    games = "t4mp", "boiii"; nets = {g: real_network(proxy, P, g, 4 + 20 * i, g, 3) for i, g in enumerate(games)}
    people = {g: [Person(f"{n}{i}", P + 4 + 20 * i, g, load=6) for n in ("Ann", "Bob", "Cat", "Dan")] for i, g in enumerate(games)}; proxy.start(); time.sleep(4)
    for g in games: [p.join() for p in people[g]]
    check(all_on(*[p for g in games for p in people[g]]), "all log in and play")
    def on(g, who): return [s.map for s in nets[g] if s.up for p in s.players.values() if p["name"] == who.name]
    def listed(i, who): return sum(who.name in line for line in query(P + 4 + 20 * i)[1])
    for i, g in enumerate(games):
        (a, b, c), (ann, bob, cat, dan) = nets[g], people[g]
        # Two people with one account, if a game lets them: the one who loads for longer has not left.
        if g == "t4mp":
            eve, fay = Person("Eve", P + 4, g, load=2), Person("Fay", P + 4, g, load=9); fay.account = eve.account; eve.join(); time.sleep(1); fay.join(); all_on(eve, fay); a.change("mp_a2"); time.sleep(12)
            one_each = TICKETS and g[:2] == "t4"; check(eve.plays and fay.plays != one_each and len(on(g, eve)) == 1 and (seen(proxy, eve), seen(proxy, fay)) == ("+", "" if one_each else "+"), f"{g}: two with one account both stay, unless tickets are checked ({seen(proxy, eve)}, {seen(proxy, fay)})")
            gus = Person("Gus", P + 4, g); gus.account = eve.account; eve.load = 9; eve.maps.clear(); a.change("mp_a3"); until(lambda: eve.maps, 3); time.sleep(2.5); gus.join(); until(lambda: gus.joined, 9); time.sleep(10)
            check(eve.plays and gus.plays != one_each and not eve.gone and seen(proxy, eve) == "+", f"{g}: also if one joins while the other loads ({eve.gone}, {seen(proxy, eve)})")
        # A late second question, just after the server let them in and was full with that.
        for who in (bob,):
            loading_on_b(proxy, g, who); who.crash(); time.sleep(2); a.slots = len(a.players) + 1; time.sleep(1.2); who.join(); until(lambda: who.state == "on", 6); who.state = "off"; time.sleep(.3); who.send(OOB + b"getchallenge 1"); time.sleep(.3); who.state = "on"; time.sleep(3); a.slots = 16
            check(who.plays and len(on(g, who)) == 1, f"{g}: nor does a late question cost them their place ({on(g, who)})"); time.sleep(1.2)
        # Closed while their last server still has them: the others leave it, and they are not taken along.
        loading_on_b(proxy, g, dan, 7); dan.crash(); time.sleep(2); a.takes = lambda p: 1.5 if p.startswith(OOB + b"connect ") else None; dan.join(); time.sleep(1.2 if g == "t4mp" else .4); proxy.control(f"{g} drain b"); a.takes = lambda p: None
        until(lambda: dan.joined, 9); time.sleep(5); check(len(on(g, dan)) == 1 and dan.plays, f"{g}: someone who logs in again is not moved as well ({on(g, dan)}, {seen(proxy, dan)})"); proxy.control(f"{g} resume b"); time.sleep(1)
        # By now they have been on for longer than a first loading screen may take.
        if g == "t4mp":
            hal = Person("Hal", P + 4, g); hal.account = ann.account; ann.silent_until = time.time() + 5; time.sleep(1.5); hal.join(); time.sleep(6); check(ann.plays and (hal.plays or TICKETS and g[:2] == "t4") and seen(proxy, ann) == "+", f"{g}: nor does a bad line of 5 seconds cost someone their place ({ann.gone}, {seen(proxy, ann)})"); hal.crash(); time.sleep(1)
        for who, name, within in ((ann, "", 16), (bob, " while they load", 60)):
            if who is bob: loading_on_b(proxy, g, bob)
            before = seen(proxy, who); who.crash(port="another"); time.sleep(1.5); who.join(); check(until(lambda: who.joined, 9), f"{g}: back from another port{name}"); began = time.time()
            check(until(lambda: len(on(g, who)) == 1 and listed(i, who) <= 1 and len(seen(proxy, who)) == len(before) + 2, within) and who.plays, f"{g}: and there once, {time.time() - began:.0f} s later ({on(g, who)}, {seen(proxy, who)}, listed {listed(i, who)})")
        # Their last server dies while they log in.
        loading_on_b(proxy, g, cat, 7); cat.crash(); time.sleep(2); a.mute(b"connect "); cat.join(); time.sleep(1.2); b.stop(); time.sleep(4); a.takes = lambda p: None; until(lambda: cat.joined, 12); time.sleep(5)
        check(len(on(g, cat)) == 1 and listed(i, cat) <= 1 and cat.plays, f"{g}: nor rescued as well ({on(g, cat)}, {seen(proxy, cat)}, listed {listed(i, cat)})")


def rescued(proxy, P):
    """A server dies, and the next one takes its time to take somebody in."""
    games = "t4mp", "boiii"; nets = {g: real_network(proxy, P, g, 4 + 20 * i, g, 3) for i, g in enumerate(games)}; people = {g: [Person(f"{n}{i}", P + 4 + 20 * i, g) for n in ("Ann", "Bob")] for i, g in enumerate(games)}; proxy.start(); time.sleep(4)
    for g in games: [p.join() for p in people[g]]
    check(all_on(*[p for g in games for p in people[g]]), "all log in and play")
    def on(g, who): return [s.map for s in nets[g] if s.up for p in s.players.values() if p["name"] == who.name]
    for g in games:
        (a, b, c), (ann, bob) = nets[g], people[g]
        # Somebody sends play in their name, once a second, while they want to come back.
        packet = bob.packet(); bob.crash(); time.sleep(.5); over = []
        def forge():
            while not over: bob.raw(packet); time.sleep(.9)
        threading.Thread(target=forge, daemon=True).start(); time.sleep(1); bob.join(); check(until(lambda: bob.joined, 25), f"{g}: someone gets in although others play in their name ({bob.joined and round(bob.joined, 1)} s)"); over.append(1); time.sleep(1.5); check(bob.plays, f"{g}: and plays")
        # The first server asked answers too late, and has taken them in all the same.
        loading_on_b(proxy, g, ann, 7); a.asked.clear(); c.asked.clear(); a.slow = c.slow = 6; b.stop(); until(lambda: "import" in a.asked + c.asked, 9); late, other = (a, c) if "import" in a.asked else (c, a); other.slow = 0; time.sleep(12)
        check(len(on(g, ann)) == 1 and ann.plays, f"{g}: rescued, and on one server only ({on(g, ann)}, {late.map} was late)"); late.slow = 0
        if g == "t4mp": b.start()
    # A login is accepted while who they were is being moved: that move is not theirs any more.
    a, b, c = nets["t4mp"]; ann = people["t4mp"][0]; b.slow = c.slow = a.slow = 0; time.sleep(3); cat = Person("Cat", P + 4, "t4mp").join(); all_on(cat); a.mute(b"getchallenge"); told_to(proxy, "t4mp", cat, "b"); until(lambda: cat.maps, 3); time.sleep(7); cat.crash(); time.sleep(2); cat.join(); time.sleep(.5)
    c.asked.clear(); c.slow = .9; threading.Thread(target=told_to, args=(proxy, "t4mp", cat, "c")).start(); until(lambda: "import" in c.asked, 3); a.takes = lambda p: None; cat.next = 0; until(lambda: cat.joined, 15); time.sleep(5); check(cat.plays and cat.maps == [] and len(on("t4mp", cat)) == 1, f"someone who logs in during a move of who they were hears nothing of it ({cat.maps}, {on('t4mp', cat)})")


def crowded(proxy, P):
    """A server dies, and the only other one loads a map or stands still just then. It gets them all as soon as it can, and lets nobody go again."""
    games = "t4mp", "boiii"; nets = {g: real_network(proxy, P, g, 4 + 20 * i, g, 2) for i, g in enumerate(games)}; people = {g: [Person(f"P{n}x{i}", P + 4 + 20 * i, g, load=2) for n in range(14)] for i, g in enumerate(games)}
    for a, b in nets.values(): a.slots = b.slots = 32; a.takes_ms = b.takes_ms = 30
    proxy.start(); time.sleep(4)
    for g in games: [p.join() for p in people[g]]
    check(all_on(*[p for g in games for p in people[g]]), "28 log in and play")
    for g in games:
        (a, b), who = nets[g], people[g]
        for dying, other, what in ((a, b, "loads"), (b, a, "stands still")):
            if what == "loads": other.loads = True; dying.stop(); time.sleep(5); other.loads = False
            else: other.frozen = time.time() + 6; dying.stop(); time.sleep(6)
            until(lambda: all(p.id in other.players for p in who), 25); time.sleep(6)
            check(all(p.plays and not p.gone for p in who) and sum(p.id in other.players for p in who) == 14, f"{g}: the other {what}, and all 14 play on ({sum(p.plays for p in who)} play, {sum(p.gone > 0 for p in who)} thrown out)")
            dying.start(); time.sleep(4); [p.join() for p in who if not p.plays]; time.sleep(4)


def tickets(proxy, P):
    """Only who has a genuine ticket gets in, and only as who that says."""
    a, b = real_network(proxy, P, "waw", 4, "t4mp", 2, {"onlineMode": True}); alone = Real(P + 40, 1, slots=16, map="mp_x", game="t4mp"); proxy.network("lone", P + 5, {"it": alone}, onlineMode=True)
    for s in (a, b, alone): s.platform = "5417"
    b.checks = a.checks = True; at = P + 4; everyone = []
    def new(name, to=at, **more):
        p = Person(name, to, "t4mp", load=2); p.s.close(); p.s = bound(0, f"127.0.6.{len(everyone) + 1}"); everyone.append(p); [setattr(p, k, v) for k, v in more.items()]; return p
    def line(told): n = re.search(r"\(#(\d+)\)$", told or ""); return n and until(lambda: re.search(rf"#{n[1]} \S+ was not let in: (.*)", proxy.said), 2) and re.findall(rf"#{n[1]} \S+ was not let in: (.*)", proxy.said)[-1].strip()
    def refused(p, text, what, wait=4, has_line=True): p.join(); check(until(lambda: p.told, wait) and p.told.startswith(text) and (line(p.told) or not has_line) and re.search(r" \(#\d+\)$", p.told) and not p.joined and not [x for s in (a, b, alone) for x in s.players.values() if x["name"] == p.name], f"{what}: {p.told!r}"); p.state = "off"
    proxy.write("plugins/Door.cs", plugin("Door", """context.Network.Subscribe<LoggingIn>((e, s) => { context.Logger.LogInformation("at the door {I} {N} {C} {S}", e.Id, e.Name, e.IsConfirmed, e.Server.Name); if (e.Name == "Banned") e.RefusedBecause = "You are banned."; return ValueTask.CompletedTask; });
context.Network.Subscribe<PlayerJoined>((e, s) => { context.Logger.LogInformation("{N} is in, {C} {O}", e.Player.Name, e.Player.IsConfirmed, context.Network.IsOnlineMode); return ValueTask.CompletedTask; });""")); proxy.write("shared/plugins/Door.json", "{}")
    proxy.start(); time.sleep(4); ann = new("Ann").join(); check(all_on(ann), "someone with a genuine ticket gets in"); check(seen(proxy, ann) == "+", "and is known")
    refused(new("Lan", ticket="offline"), "You are in LAN mode", "LAN mode"); refused(new("None", ticket=""), "You are in LAN mode", "no ticket"); refused(new("Late", ticket="expired.7.Late"), "Your login has run out", "one that has run out")
    refused(new("Fake", ticket="deadbeef" * 40), "Your login could not be checked", "a made-up one"); refused(new("Long", ticket="ab" * 3000), "Your login could not be checked", "far too long a one"); refused(new("Old", revision=5400), "Your game is outdated", "an older game")
    newer = new("Newer", revision=5500).join(); check(all_on(newer), "a newer game gets in")
    thief = new("Thief", says_id="138a"); refused(thief, "Your login could not be checked", "someone else's id"); thief = new("Thief2"); thief.first_words = lambda: b'getchallenge %x "good.%d.Thief2" 5417' % (int(thief.account), int(thief.account)); thief.says_id = ann.account; refused(thief, "Your login could not be checked", "someone else's id only in the second step")
    refused(new("Liar", says_name="Ann"), "Your login could not be checked", "someone else's name")
    twin = new("Twin"); twin.s.close(); twin.s = bound(0, ann.s.getsockname()[0]); twin.account, twin.says_name, twin.ticket = ann.account, "Ann", f"good.{ann.account}.Ann"; refused(twin, "You are already on", "an account that is on", 14); check(ann.plays, "which plays on")
    check(proxy.said.count(f"at the door {ann.account} Ann True a") == 1 and "Ann is in, True True" in proxy.said and "at the door 5 " not in proxy.said and "Fake" not in proxy.said, "plugins hear who logs in, and that it is certain"); refused(new("Banned"), "You are banned", "who a plugin turns away")
    # What a player reads leads to the line in the log, also with others behind the same address, and when they try again at once.
    ways = {}
    for name, first in (("Lan2", 'getchallenge 1 "offline" 5417'), ("Old2", 'getchallenge 1 "x" 5400'), ("Fake2", 'getchallenge 1 "%s" 5417' % ("beef" * 9))): h = Hand(at, "127.0.0.7"); ways[name] = h, first, h.ask(first)
    lines = {n: line(w[2]) for n, w in ways.items()}; check(lines["Lan2"] == "LAN mode" and lines["Old2"] == "r5400" and lines["Fake2"] and len({w[2][-6:] for w in ways.values()}) == 3, f"three behind one address, refused for three reasons, each read the number of their own line ({lines}, {[w[2] for w in ways.values()]})")
    before = proxy.said.count("was not let in"); again = {n: w[0].ask(w[1]) for n, w in ways.items()}; time.sleep(.5); check(all(again[n] == w[2] for n, w in ways.items()) and proxy.said.count("was not let in") == before, f"whoever tries again reads the same number, and the log has no other line ({list(again.values())})")
    x = ways["Lan2"][0]; other = x.ask(ways["Old2"][1]); check(until(lambda: line(other) == "r5400", 2) and other != again["Lan2"], f"for another reason they get another line, as the first would mislead ({other!r})")
    h = Hand(at, "127.0.0.30"); [h.ask(ways[n][1]) for _ in range(20) for n in ("Lan2", "Old2")]; h2 = Hand(at, "127.0.0.31"); r = h2.ask(ways["Lan2"][1]); check(line(r) == "LAN mode" and proxy.said.count("127.0.0.30:") <= 10, f"someone with ever new reasons does not use up the lines of others ({r!r}, {proxy.said.count('127.0.0.30:')} lines)")
    # The same ticket from another address, and from the same one with another port, as after a new start of the game.
    other = new("Ann"); other.s.close(); other.s = bound(0, "127.0.0.2"); other.account, other.ticket = newer.account, f"good.{newer.account}.Newer"; other.name = "Newer"; other.join(); check(until(lambda: other.told, 4) and other.told.startswith("Your login could not"), f"a ticket that was used at another address: {other.told!r}"); other.state = "off"
    newer.crash(port="another"); time.sleep(6); newer.join(); check(until(lambda: newer.joined, 9), "whoever comes back after a crash, from another port and with the same ticket, gets in"); asked = len(a.tickets) + len(b.tickets)
    # The server they go to cannot say, then nobody can, then one can again.
    a.checks = False; time.sleep(3); bob = new("Bob").join(); check(all_on(bob) and b.tickets, "if that server's agent cannot tell, another is asked"); b.checks = False; time.sleep(3); refused(new("Cat"), "This network cannot check logins", "nobody can tell"); check("nobody new can join: no server's agent can ask" in proxy.said, "which is said"); check(ann.plays and bob.plays, "those who are on play on"); a.checks = b.checks = True
    alone.loads = True; keep = alone.answer; alone.answer = lambda c, m: (_ for _ in ()).throw(LookupError("loading a map")) if c == "login.check" else keep(c, m); dan = new("Dan", P + 5).join(); time.sleep(5); check(dan.told is None and not dan.joined, "while the only server loads a map, they wait"); alone.answer = keep; alone.loads = False; check(until(lambda: dan.joined, 6), "and get in after it")
    # Made-up tickets in great numbers.
    before = len(a.tickets) + len(b.tickets); gaps = []; end = time.time() + 4; many_ = [bound(0, f"127.0.1.{i}") for i in range(1, 121)]; sent = 0
    while time.time() < end:
        for x in many_: x.sendto(OOB + b'getchallenge 1 "%032x" 5417' % int.from_bytes(os.urandom(16)), ("127.0.0.1", at)); sent += 1
        gaps.append(time.time() - ann.heard); time.sleep(.01)
    asked = len(a.tickets) + len(b.tickets) - before; eve = new("Eve").join(); check(asked <= 6 * 55 and max(gaps) < 1 and ann.plays, f"{sent} made-up ones: the servers are asked about {asked}, and those who are on play on (longest gap {max(gaps):.2f} s)"); check(all_on(eve), "and people get in again")
    # Past the proxy, with everything right but what only the proxy can add.
    past = new("Past", a.port).join(); check(until(lambda: past.told, 4) and past.told.startswith("Join through the network's own address") and not past.joined, f"straight to a server: {past.told!r}"); past.state = "off"; past.s.sendto(OOB + b'getchallenge 1 "x" 5417', past.to); time.sleep(.3); sly = new("Sly", a.port); mark = next(iter(a.expected)); sly.says_name = "\\plulocity\\"[0:0] or "Sly\\plulocity\\" + mark; sly.join(); check(until(lambda: sly.told, 4) and not sly.joined, "also with the key of someone else"); sly.state = "off"
    own = new("Own", says_name="Own\\plulocity\\0123"); own.join(); check(until(lambda: own.joined, 6) and len(a.turned_away) + len(b.turned_away) == 2, "a key that a game sends by itself counts for nothing")
    a.announced = False; a.hang_up(); time.sleep(3); refused(new("Early"), "This network cannot check logins", "a server whose agent is from before all this", has_line=False); check("its agent is older than the check" in proxy.said, "which is said"); a.announced = True; a.hang_up(); time.sleep(3)
    check(not [t for s in (a, b, alone) for t in s.tickets if len(t) > 8 and t in proxy.said] and "good." not in proxy.said and "deadbeef" not in proxy.said, "no ticket is in the log")
    check(proxy.said.count("was not let in") < 70, f"which says why, but not without end ({proxy.said.count('was not let in')})"); proxy.stop(); proxy.start(); check(until(lambda: ann.plays, 5) and not ann.gone, "a restart of the proxy costs nobody their place"); [x.close() for x in many_]
    # From offline to online: nobody has checked those who are on.
    proxy.network("lone", P + 5, {"it": alone}, onlineMode=False); proxy.control("lone restart"); time.sleep(2); gus = new("Gus", P + 5, ticket="offline").join(); check(all_on(gus) and re.search(r"at the door \d+ Gus False it", proxy.said) and "Gus is in, False False" in proxy.said, "in offline mode anyone gets in, and plugins know that")
    past = new("Past2", alone.port); past.join(); check(until(lambda: past.told, 4) and not past.joined, "but not past the proxy"); past.state = "off"
    [p.__setitem__("confirmed", False) for p in alone.players.values()]; proxy.network("lone", P + 5, {"it": alone}, onlineMode=True); proxy.control("lone restart"); check(until(lambda: gus.gone and not [p for p in alone.players.values() if p["name"] == "Gus"], 8), "once it goes online, they have to join again"); threw = lambda: re.findall(r"#(\d+) \S+ has to join it again: nobody has checked", proxy.said); check(until(lambda: threw(), 3) and sorted(threw()) == sorted({re.search(r"\(#(\d+)\)$", k)[1] for k in alone.kicked}), f"and the number each reads is in the log once ({alone.kicked}, {threw()})")
    # Black Ops multiplayer: games in LAN mode greet nobody, and find the servers without.
    c, d = [Real(P + 44 + 4 * n, n + 1, slots=16, map="mp_nuked", game="t5sp") for n in (0, 1)]; d.online_too = True; proxy.network("ops", P + 60, {"c": c, "d": d}, game="t5mp", default="c", onlineMode=False); proxy.stop(); proxy.start(); time.sleep(4)
    hal = Person("Hal", P + 60, "t5sp", load=2); hal.ticket = "offline"; everyone.append(hal.join()); check(all_on(hal), "Black Ops multiplayer in offline mode takes a game in LAN mode"); check(told_to(proxy, "ops", hal, "d") and until(lambda: 1 in [len(d.players)], 6), "who can move there"); check("d runs without -lan" in proxy.said and "c runs without -lan" not in proxy.said, "a server that is online all the same is named")


class Hand:
    """A game whose every word is chosen by the test."""
    def __init__(self, to, ip="127.0.0.1", patience=1.5): self.patience = patience; self.s = soon(lambda: bound(0, ip)); self.to = ("127.0.0.1", to)
    def tell(self, text): self.s.sendto(OOB + text.encode("latin-1"), self.to)
    def ask(self, text):
        self.s.setblocking(False)
        try:
            while True: self.s.recv(9999)
        except OSError: self.s.settimeout(self.patience)
        self.tell(text)
        try: return self.s.recv(9999)[4:].decode("latin-1")
        except OSError: return None
    def challenge(self, account, name, kind="t4mp", upper=1 << 56):
        for _ in range(5):
            if (r := self.ask(Person.asks(kind, f"{account | (upper if kind == 'iw5mp' else 0):x}", f"good.{account}.{name}"))) and r.startswith("challengeResponse"): return r.split()[1]
        return r
    def play(self, number, seconds):
        for _ in range(int(seconds / .05)): self.s.sendto(struct.pack("<IhBii", 9, number, 7, 0, 0) + b"\1" * 6, self.to); time.sleep(.05)


def login(challenge, name, account, number, form='connect "%s"', xuid=None, before=None): return (f'connect {before} "%s"' if before else form) % rf"\challenge\{challenge}\qport\{number}\name\{name}\id\{account}\xuid\{xuid or f'{account:016x}'}"


def swaps(proxy, P):
    """One who logs in as somebody, and then as somebody else: what was found out or decided about the first says nothing about the second."""
    a, b = real_network(proxy, P, "waw", 4, "t4mp", 2, {"onlineMode": True}); c, = real_network(proxy, P, "mw", 24, "iw5mp", 1, {"onlineMode": True}); d, e = real_network(proxy, P, "bo2", 40, "t6mp", 2, {"onlineMode": True}); f, = real_network(proxy, P, "bo", 60, "t5sp", 1, {"onlineMode": True}); h, = real_network(proxy, P, "wawzm", 70, "t4sp", 1, {"onlineMode": True}); k, = real_network(proxy, P, "bo2zm", 80, "t6zm", 1, {"onlineMode": True}); o, = real_network(proxy, P, "bomp", 90, "t5mp", 1, {"onlineMode": True}); at = P + 4
    proxy.write("plugins/Door.cs", plugin("Door", """var later = 0; context.Network.Subscribe<LoggingIn>(async (e, s) => { context.Logger.LogInformation("ASKED {I} {N}", e.Id, e.Name); if (e.Name.StartsWith("Slow")) await Task.Delay(1500, s); if (e.Name == "Slowest") await Task.Delay(9000); if (e.Name == "Broken") throw new InvalidOperationException("no list of bans"); if (e.Name == "Later" && ++later > 1) e.RefusedBecause = "You are banned."; if (e.Name.EndsWith("Bad")) e.RefusedBecause = "You are banned."; });
context.Network.Subscribe<PlayerJoined>((e, s) => { context.Logger.LogInformation("JOINED {I} {N} {C}", e.Player.Id, e.Player.Name, e.Player.IsConfirmed); return ValueTask.CompletedTask; });""")); proxy.write("shared/plugins/Door.json", "{}")
    proxy.start(); time.sleep(4); on = lambda name: [s.number for s in (a, b, c, f) for p in s.players.values() if p["name"] == name]
    # With one account that may, and then from the same port with one that is banned.
    x = Hand(at); ch = x.challenge(7001, "Ok"); r = x.ask(login(ch, "Ok", 7001, 4001)); check(r == "connectResponse", f"someone who may gets in ({r!r})")
    ch = x.challenge(7002, "Bad"); r = x.ask(login(ch, "Bad", 7002, 4001)); check(r and "You are banned" in r and not on("Bad") and "ASKED 7002 Bad" in proxy.said, f"then plugins are asked about their other account too ({r!r})")
    ch = x.challenge(7001, "Ok"); r = x.ask(login(ch, "Ok", 7001, 4001)); check(r == "connectResponse", f"and the first one still gets in ({r!r})")
    # While a slow plugin thinks about the first.
    y = Hand(at); ch = y.challenge(7003, "SlowOk"); y.tell(login(ch, "SlowOk", 7003, 4002)); time.sleep(.3); y.tell('getchallenge 1 "offline" 5417'); time.sleep(.1); y.tell('getchallenge 1b5c "good.7004.Bad" 5417'); time.sleep(.2); y.tell(login(ch, "Bad", 7004, 4002)); time.sleep(2.5)
    told = [v[:2] for s in (a, b) for v in s.expected.values()]; check((7003, "SlowOk") in told and not [t for t in told if not t[0]] and not on("Bad"), f"another login meanwhile changes nothing of what the server is told ({told})"); check(on("SlowOk"), "and the first gets in")
    # A banned one who does not stop asking.
    z = Hand(at); ch = z.challenge(7005, "TooBad"); z.ask(login(ch, "TooBad", 7005, 4003)); end = time.time() + 4; n = 0
    while time.time() < end: z.tell(login(ch, "TooBad", 7005, 4003)); n += 1; time.sleep(.002)
    time.sleep(.5); check(proxy.said.count("ASKED 7005") == 1 and proxy.said.count("7005 away") <= 1, f"{n} logins of someone banned ask plugins once in 5 seconds, and are one line in the log ({proxy.said.count('ASKED 7005')}, {proxy.said.count('7005 away')})")
    time.sleep(3); z.ask(login(ch, "TooBad", 7005, 4003)); check(until(lambda: proxy.said.count("ASKED 7005") == 2, 3), "and later plugins are asked again, as they may think otherwise by then")
    # They log in anew, with another connection.
    q = Hand(at, "127.0.0.8"); r = []
    for number in (4010, 4011): ch = q.challenge(7010, "VeryBad"); r.append(q.ask(login(ch, "VeryBad", 7010, number)))
    found = re.findall(r"#(\d+) \S+ was not let in: a plugin turned 7010 away", proxy.said); check(len(found) == 1 and r[0] == r[1] == f"error\nYou are banned. (#{found[0]})", f"who a plugin turns away twice reads the number of the one line both times ({r}, {found})")
    # A plugin that cannot say, and one that says something else later.
    w = Hand(at, "127.0.0.8", patience=8); ch = w.challenge(7007, "Slowest"); r = w.ask(login(ch, "Slowest", 7007, 4007)); check(r and "Try again in a minute" in r and not on("Slowest") and until(lambda: "the plugin Door failed" in proxy.said, 3), f"if a plugin takes too long, nobody gets in ({r!r})")
    w = Hand(at); ch = w.challenge(7008, "Broken"); r = w.ask(login(ch, "Broken", 7008, 4008)); check(r and "Try again in a minute" in r and not on("Broken"), f"nor if it fails ({r!r})"); check(until(lambda: "no list of bans" in proxy.said, 4), "and the log has why")
    w = Hand(at); ch = w.challenge(7009, "Later"); r = w.ask(login(ch, "Later", 7009, 4009)); time.sleep(6); r2 = w.ask(login(ch, "Later", 7009, 4009)); check(r == "connectResponse" and r2 and "banned" in r2, f"whoever is banned between two tries is refused at the second ({r!r}, {r2!r})")
    # Back from another port of the same address, before the old one has been silent for long.
    ann = Person("Ann", at, load=1).join(); until(lambda: ann.joined, 9); time.sleep(2); ann.crash(port="another"); time.sleep(.5); ann.join(); check(until(lambda: ann.joined, 12) and ann.told is None, f"whoever comes back at once from another port gets in after a moment, without being told anything ({ann.told!r})")
    # Modern Warfare 3's servers know players by all of their id.
    m = Hand(P + 24, "127.0.0.9"); ch = m.challenge(7001, "Half", "iw5mp"); r = m.ask(login(ch, "Half", 7001, 4005, xuid="deadbeef00001b59", before="0100000000001b59")); check(r and "could not be checked" in r and not on("Half"), f"an id of which only the lower half is right ({r!r})"); check(until(lambda: "an id that begins with deadbeef" in proxy.said, 4), "and the log says which other half came"); m.play(4005, .5)
    ch = m.challenge(7001, "Half", "iw5mp"); r = m.ask(login(ch, "Half", 7001, 4005, xuid="0100000000001b59", before="0100000000001b59")); m.play(4005, 2); check(r == "connectResponse" and "JOINED 0100000000001b59 Half True" in proxy.said and "ASKED 0100000000001b59 Half" in proxy.said, f"the right one gets in, and plugins see the same id before and after ({r!r})")
    r = [Hand(P + 24, "127.0.0.10").challenge(7011, "Upper", "iw5mp", upper=0x11 << 56), Hand(P + 24, "127.0.0.10").ask(Person.asks("iw5mp", f"{1 << 56 | 7001:x}", "good.7012.Lower"))]
    check(all("could not be checked" in x for x in r) and until(lambda: "an id that begins with 11000000" in proxy.said and "a ticket of another account" in proxy.said, 3), f"nor may the first step name another id than the ticket's ({r})")
    m = Hand(P + 24, "127.0.0.11"); ch = m.challenge(7013, "Short", "iw5mp"); r = m.ask(login(ch, "Short", 7013, 4013, xuid=f"{1 << 56 | 7013:x}", before="0100000000001b65")); m.play(4013, 2)
    check(r == "connectResponse" and "ASKED 0100000000001b65 Short" in proxy.said and "JOINED 0100000000001b65 Short True" in proxy.said, f"an id without the zero at its front is the same one ({r!r})")
    # Servers take the id from before the text there, and what they are not sure to read as the proxy does is refused.
    r = []; odd = dict(before="0100000000001b5a"), dict(before="deadbeef00001b5f"), dict(before="0100000000001B5F"), dict(before="100000000001b5f"), dict(), dict(form='connect 0100000000001b5f %s'), dict(form='connect 0100000000001b5f x "%s"'), dict(form='connect "0100000000001b5f" "%s"'), dict(before="0100000000001b5f", xuid="0100000000001b5a")
    for n, how in enumerate(odd): m = Hand(P + 24, "127.0.0.40"); ch = m.challenge(7007, "Odd", "iw5mp"); r.append(m.ask(login(ch, "Odd", 7007, 4020 + n, **{"xuid": "0100000000001b5f", **how})))
    check(all(x and "could not be checked" in x for x in r) and not on("Odd") and "an id that begins with deadbeef" in proxy.said, f"Modern Warfare 3: another id before the text, or another form, is refused ({[x and x[-6:] for x in r]})")
    m = Hand(P + 24, "127.0.0.40"); ch = m.challenge(7007, "Odd", "iw5mp"); r = m.ask(login(ch, "Odd", 7007, 4040, xuid="0100000000001b5f", before="0100000000001b5f")); check(r == "connectResponse", f"with the right one they get in ({r!r})")
    # Black Ops: servers take the lower half of a decimal number, and the other id has that half first.
    steam = lambda first, whole, name="Steve": rf"\challenge\{ch}\qport\4050\name\{name}\steamid\{first}\bdOnlineUserID\{whole}"; right = "00001b60" + "01000000", (1 << 56) + 7008; r = []; m = Hand(P + 60, "127.0.0.41")
    for one in (steam("0100000000001b60", right[1]), steam(right[0], right[1] + 1), steam("00001b6101000000", right[1]), steam(right[0], f"{right[1]:x}"), steam("1b60", right[1]), rf"\challenge\{{ch}}\qport\4050\name\Steve\steamid\{right[0]}", steam(*right) + rf"\bdOnlineUserID\{right[1] + 1}", steam(*right, name="Stefan")):
        ch = m.challenge(7008, "Steve"); r.append(m.ask(f'connect "{re.sub(r"(challenge.)[^0-9]*[0-9]*", lambda x: x[1] + ch, one, count=1)}"'))
    check(all(x and "could not be checked" in x for x in r) and not on("Steve"), f"Black Ops: any id but the right one, or without one, is refused ({[x and x[-6:] for x in r]})")
    ch = m.challenge(7008, "Steve"); r = m.ask(f'connect "{steam(*right)}"'); check(r == "connectResponse", f"and the right one gets in ({r!r})")
    # World at War: the account alone, without zeros at the front.
    m = Hand(at, "127.0.0.42"); r = []
    for how in (dict(xuid="1b61"), dict(form="connect %s"), dict(form='connect 1b62 "%s"'), dict(form='connect "%s\\xuid\\1b61"'), dict(form='connect "%s\0"'), dict(form='connect "%s\\a\\\1"')): ch = m.challenge(7010, "Walt"); r.append(m.ask(login(ch, "Walt", 7010, 4060, **{"xuid": "1b62", **how})))
    check(all(x and "could not be checked" in x for x in r) and not on("Walt"), f"World at War: another id, or another form, is refused ({[x and x[-6:] for x in r]})"); ch = m.challenge(7010, "Walt"); r = m.ask(login(ch, "Walt", 7010, 4060, xuid="1b62")); check(r == "connectResponse", f"and the right one gets in ({r!r})")
    check(re.search(r"the form of that login, for a report: \d+ bytes, 2 quotes, challenge \d+ digits, qport 4 digits, name 4 letters, id 4 digits \(account: lower half of the decimal number, upper 00000000\), xuid 4 hex \(account: not in it\)", proxy.said) and not re.search(r"for a report.*(Walt|Steve|1b62|1b60)", proxy.said), "the log has the form of such a login, and nothing of what it says")
    # In the words of real games.
    tom, mia = Person("Tom", P + 40, "t6mp", load=1).join(), Person("Mia", P + 24, "iw5mp", load=1).join(); sam, ned = Person("Sam", P + 60, "t5sp", load=1).join(), Person("Ned", P + 70, "t4sp", load=1).join(); kim = Person("Kim", P + 80, "t6zm", load=1).join(); leo = Person("Leo", P + 90, "t5mp", load=1).join(); check(all_on(tom, mia, sam, ned, kim, leo) and all(any(p["name"] == w.name and p["confirmed"] for p in s.players.values()) and "" not in s.expected for w, s in ((tom, d), (mia, c), (sam, f), (ned, h), (kim, k), (leo, o))), f"World at War, Black Ops, its successor and Modern Warfare 3 let people in with the network's key in their login ({tom.told!r}, {mia.told!r})")
    told_to(proxy, "bo2", tom, "b"); check(until(lambda: tom.id in e.players, 6), "and move them")
    # A server without its agent compares nothing.
    a.slots = 1; b.stop(True); b.announced = False; b.up = True; check(proxy.wait("its agent does not answer", 40), "a server runs without its agent"); time.sleep(1); v = Hand(at); ch = v.challenge(7006, "Vic")
    r = [v.ask(login(ch, "Ann", int(ann.account), 4006)), v.ask(login(ch, "Ann", int(ann.account), 4006, "connect %s"))]; check(all(x and "could not be checked" in x for x in r) and 4006 not in b.players, f"there a login that cannot be read is refused as well ({r})")
    r = v.ask(login(ch, "Vic", 7006, 4006)); check(r == "connectResponse" and 4006 in b.players, f"and one that can gets in ({r!r})")


def flooded(proxy, P):
    """Made-up tickets from very many addresses that are not the sender's own, while people come and go."""
    a, b = real_network(proxy, P, "waw", 4, "t4mp", 2, {"onlineMode": True}); at = P + 4; proxy.start(); time.sleep(4)
    def people(name, first):
        some = [Person(f"{name}{i}", at, load=1) for i in range(6)]
        for i, p in enumerate(some): p.s.close(); p.s = bound(0, f"127.0.2.{first + i}")
        return some
    home = [Person(f"Home{i}", at, load=1) for i in range(10)]
    for p in home: p.s.close(); p.s = bound(0, "127.0.5.1")
    [p.join() for p in home]; until(lambda: all(p.joined for p in home), 25); slow = [p.joined and round(p.joined, 1) for p in home]; check(all(p.joined and p.joined < 7 for p in home), f"ten people behind one address who join at once get in ({slow} s)"); [p.crash() for p in home]
    olds = people("Old", 1); [p.join() for p in olds]; until(lambda: all(p.joined for p in olds), 9); time.sleep(1); [p.crash() for p in olds]; time.sleep(6)
    socks = [bound(0, f"127.0.{3 + i // 250}.{i % 250 + 1}") for i in range(1000)]; stop, sent = [], [0]
    def flood():
        while not stop:
            for _ in range(8): sent[0] += 1; socks[sent[0] % 1000].sendto(OOB + b'getchallenge 1 "' + os.urandom(16).hex().encode() + b'" 5417', ("127.0.0.1", at))
            time.sleep(.004)
    threading.Thread(target=flood, daemon=True).start(); time.sleep(6); before, asked, began = sent[0], len(a.tickets) + len(b.tickets), time.time(); news = people("New", 101)
    for p in olds: p.ticket = f"good.{p.account}.{p.name}.again"
    for p in olds + news: p.join(); time.sleep(.17)
    until(lambda: all(p.joined for p in olds + news), 40); took = lambda ps: [p.joined and round(p.joined, 1) for p in ps]; end = time.time() - began; rate = (len(a.tickets) + len(b.tickets) - asked) / end
    check(all(p.joined and p.joined < 10 for p in olds), f"with {(sent[0] - before) / end:.0f} made-up tickets a second, those who were here before get in ({took(olds)} s)"); check(all(p.joined and p.joined < 30 for p in news), f"and those who were not ({took(news)} s)"); check(rate < 110, f"the servers are asked {rate:.0f} times a second")
    # And from real addresses at the same time, which answer us and so are in the same share as newcomers who do.
    for count in (int(n) for n in os.environ.get("REAL", "20").split(",")):
        halt, bad = [], [Hand(at, f"127.0.4.{i + 1}") for i in range(count)]
        def answers(x):
            x.s.settimeout(.2)
            while not halt:
                x.tell('getchallenge 1 "%s" 5417' % os.urandom(16).hex())
                try:
                    if (r := x.s.recv(9999)[4:].decode("latin-1")).startswith("challengeResponse"): x.tell(r'connect "\\challenge\\%s\\name\\x"' % r.split()[1])
                except OSError: pass
                time.sleep(.05)
        ts = [threading.Thread(target=answers, args=(x,), daemon=True) for x in bad]; [t.start() for t in ts]; time.sleep(8); news = people("Late%d_" % count, 110 + 7 * (count % 17)); [p.join() for p in news]; until(lambda: all(p.joined for p in news), 25)
        check(all(p.joined and p.joined < 20 for p in news), f"with made-up tickets from {count} real addresses, newcomers get in ({took(news)} s)"); halt.append(1); [t.join() for t in ts]; [x.s.close() for x in bad]; [p.crash() for p in news]; time.sleep(2)
    stop.append(1); [s.close() for s in socks]


def borrowed(proxy, P):
    """Someone logs in as who they are, and then sends as somebody else, whose number is easily guessed or even public."""
    games = "t4mp", "t5sp", "t6mp", "iw5mp", "cod1", "coduo", "cod2", "cod4x", "iw4x", "boiii"; nets = {g: real_network(proxy, P, g, 4 + 9 * i, g, 2, {} if g[:3] in ("cod", "iw4", "boi") else {"onlineMode": True}) for i, g in enumerate(games)}; proxy.start(); time.sleep(4)
    for i, g in enumerate(games):
        a, b = nets[g]; at = P + 4 + 9 * i; vic, mal = (Person(n + g, at, g, load=1) for n in ("Vic", "Mal")); vic.join(); check(all_on(vic), f"{g}: someone plays"); told_to(proxy, g, vic, "b"); until(lambda: vic.id in b.players, 6); time.sleep(3)
        mal.s.close(); mal.s = bound(0, "127.0.0.2"); own = mal.id; mal.plays_as = vic.id; mal.join(); until(lambda: mal.joined, 5); time.sleep(3)
        said = [l for l in proxy.control(f"{g} sessions").splitlines() if "127.0.0.2:" in l]; check(not any("player" in l for l in said), f"{g}: whoever logs in as themselves and then sends as somebody else is not taken for a player ({said})")
        told_to(proxy, g, vic, "a"); back = until(lambda: vic.id in a.players, 6); time.sleep(3); check(back and vic.plays and not vic.gone, f"{g}: and the other can still go to that server, and plays on ({back}, {vic.plays}, {vic.gone})")
        check(proxy.said.count(f"saw Vic{g} join") == 1 and f"saw Vic{g} leave" not in proxy.said, f"{g}: nor is anyone taken for them ({seen(proxy, vic)}, {proxy.control(g + ' sessions')})"); mal.state = "off"
        eve = Person("Eve" + g, at, g, load=1).join(); check(all_on(eve) and eve.plays, f"{g}: others log in as ever ({eve.told!r})")
    check("cannot be read here" not in proxy.said, "the proxy can read all those logins")
    # A game whose server makes another number of what it says than the proxy does. It has to be believed, or its players could never join.
    a, b = nets["cod2"]; a.counts_otherwise = 1; odd = Person("Odd", P + 4 + 9 * games.index("cod2"), "cod2", load=1); own = odd.join().id; odd.plays_as = own ^ 1; check(until(lambda: odd.joined, 6) and own ^ 1 in a.players and until(lambda: seen(proxy, odd) == "+", 4), f"what the server says counts more than what was read ({odd.joined})"); a.counts_otherwise = 0; odd.state = "off"
    # Two who happen to have the same number, on two servers. One wants to go to the other's.
    ann, ben = Person("Same1", P + 4, "t4mp", load=1), Person("Same2", P + 4, "t4mp", load=1); ben.s.close(); ben.s = bound(0, "127.0.0.4"); ann.join(); all_on(ann); told_to(proxy, "t4mp", ann, "b"); until(lambda: ann.id in nets["t4mp"][1].players, 6); time.sleep(2); ben.join(); ben.id = ann.id; check(all_on(ben), f"a second player with the same number gets in on another server ({ben.told!r})")
    told_to(proxy, "t4mp", ben, "b"); time.sleep(4); check(ann.plays and ben.plays and not ann.gone and not ben.gone and ben.id in nets["t4mp"][0].players and (seen(proxy, ann), seen(proxy, ben)) == ("+", "+"), f"if one wants to go to the other's, they are refused there, and both play on ({ann.plays}, {ben.plays}, {seen(proxy, ann)}, {seen(proxy, ben)})"); print(proxy.said.splitlines()[-1][:200])
    # Logins made to have the proxy think of another number than the server does. Then they send as someone who is on the other server.
    def elsewhere(g): v = Person("Far" + g, P + 4 + 9 * games.index(g), g, load=1).join(); all_on(v); told_to(proxy, g, v, "b"); until(lambda: v.id in nets[g][1].players, 6); return v
    def tried(g, what, send, own):
        h = Hand(P + 4 + 9 * games.index(g), "127.0.0.3"); send(h, h.ask("getchallenge 0").split()[1]); port = h.s.getsockname()[1]; v = vics[g].id
        for _ in range(40): h.s.sendto(struct.pack("<BBqq", 0, 0xE0, 0, v) + b"\x80" + bytes(20) if g == "boiii" else struct.pack("<IhBii", 9, v, 7, 0, 0) + b"\1" * 6, h.to); time.sleep(.05)
        in_ = own in nets[g][0].players; check(in_ and not re.search(rf"127\.0\.0\.3:{port} is playing", proxy.said), f"{g}, {what}: the server let them in, but they are not taken for the other ({in_})"); nets[g][0].players.pop(own, None); h.s.close(); time.sleep(1.2)  # the next has the same number
    vics = {g: elsewhere(g) for g in ("cod2", "boiii")}; far = vics["cod2"].id
    def texts(*logins): return lambda h, ch: [(h.tell(f'connect "\\challenge\\{ch}\\name\\Mal\\id\\7{l}'), time.sleep(.3)) for l in logins]
    tried("cod2", "their own number first, then the other", texts(r'\qport\6001"', rf'\qport\{far}"'), 6001)
    tried("cod2", "one as the value of another key", texts(rf'\a\qport\{far}\b\qport\6002"'), 6002)
    tried("cod2", "two numbers in one text", texts(rf'\QPORT\{far}\qport\6003"'), 6003); tried("cod2", "one that is out of range", texts(rf'\qport\{far + 65536}"'), far + 65536)
    def pieces(*order):
        def send(h, ch):
            text = lambda q: f'connect "\\challenge\\{ch}\\name\\Mal\\id\\7\\xuid\\{q:x}"'.encode() + b"\0"; whole = signed(text(6001)); parts = {"all": whole, "start": whole[:900], "own": whole[900:], "other": signed(text(vics["boiii"].id))[900:], "allother": signed(text(vics["boiii"].id)), "profile": signed(text(6001).replace(b"connect", b"Connect"), profile=text(vics["boiii"].id)), "key": signed(text(6001), key=text(vics["boiii"].id))}
            for which, count, i, part in order: h.s.sendto(OOB + b"connect " + struct.pack("<QII", which, count, i) + parts[part], h.to); time.sleep(.2)
        return send
    tried("boiii", "in pieces", pieces((1, 2, 0, "start"), (1, 2, 1, "own")), 6001); tried("boiii", "the other's after that", pieces((1, 1, 0, "all"), (2, 1, 0, "allother")), 6001); tried("boiii", "the last piece again, with the other", pieces((1, 2, 0, "start"), (1, 2, 1, "own"), (1, 2, 1, "other")), 6001)
    tried("boiii", "with the other's text as a profile", pieces((1, 1, 0, "profile")), 6001); tried("boiii", "with the other's text as a key", pieces((1, 1, 0, "key")), 6001)
    for x in nets["iw4x"][0], nets["cod2"][0]: x.sees_proxy_at = "127.0.0.1"
    check(until(lambda: "nobody can join on a: the proxy reaches it at 127.0.0.1" in proxy.said, 5) and proxy.said.count("nobody can join on a: the proxy") == 1, "iw4x: the log says if a server is set up so that it takes nobody, and only for that game")
    vics["iw4x"] = elsewhere("iw4x"); part = lambda n, b: bytes([n << 3 | 2, len(b) & 127 | 128, len(b) >> 7]) + b
    def fields(*order):
        def send(h, ch): text = lambda q: f'connect 0000000000000007 "\\challenge\\{ch}\\name\\Mal\\id\\7\\qport\\{q}"'.encode(); h.s.sendto(OOB + b"connect " + b"".join(part(n, text(6001 if o else vics["iw4x"].id)) for n, o in order), h.to); time.sleep(.3)
        return send
    tried("iw4x", "with the other's text as a signature", fields((1, 0), (2, 1), (3, 1), (4, 1)), 6001); tried("iw4x", "with the other's text as a signature, and an own one that is written otherwise", lambda h, ch: (h.s.sendto(OOB + b"connect " + part(1, f'connect 7 "\\qport\\{vics["iw4x"].id}"'.encode()) + part(4, f'Connect 0000000000000007 "\\challenge\\{ch}\\name\\Mal\\id\\7\\qport\\6001"'.encode()), h.to), time.sleep(.3)), 6001); tried("iw4x", "with two texts", fields((1, 1), (4, 0), (4, 1)), 6001)
    # The server's answer to a login gets lost on its way. Someone has waited for that, who has logged in and left the game.
    a, b = nets["boiii"]; lurks, late = Person("Lurk", P + 4 + 9 * games.index("boiii"), "boiii", load=1), Person("Late", P + 4 + 9 * games.index("boiii"), "boiii", load=1); lurks.s.close(); lurks.s = bound(0, "127.0.0.5"); lurks.plays_as = late.id; lurks.join(); time.sleep(1.5); a.players.pop(lurks.id, None); time.sleep(1.2); send, lost = a.send, []
    def lose(sock, data, to): return lost.append(1) if b"connectResponse" in data and not lost else send(sock, data, to)
    a.send = lose; late.join(); check(until(lambda: late.joined, 9) and lost, f"boiii: someone gets in whose first answer was lost ({late.joined})"); time.sleep(2); a.send = send
    said = [l for l in proxy.control("boiii sessions").splitlines() if "127.0.0.5:" in l]; check(late.plays and not any("player" in l for l in said) and until(lambda: seen(proxy, late) == "+", 3), f"boiii: and nobody else was taken for them meanwhile ({said}, {seen(proxy, late)})"); lurks.state = "off"
    # Someone logs in with the number of a player who is on the same server, which would take them for that player.
    for g in "cod2", "t4mp": here, twin = Person("Here" + g, P + 4 + 9 * games.index(g), g, load=1).join(), Person("Twin" + g, P + 4 + 9 * games.index(g), g, load=1); all_on(here); twin.s.close(); twin.s = bound(0, "127.0.0.6"); twin.join(); twin.id = here.id; time.sleep(5); check(here.plays and not here.gone and nets[g][0].players[here.id]["name"] == here.name, f"{g}: nobody can push a player out by logging in with their number ({here.plays}, {here.gone}, {nets[g][0].players.get(here.id)})"); twin.state = here.state = "off"
    late = Person("Notyet", P + 4 + 9 * games.index("cod2"), "cod2", load=1); late.silent_until = time.time() + 4; late.join(); until(lambda: late.state == "on", 9); twin = Person("Twinlate", P + 4 + 9 * games.index("cod2"), "cod2", load=1); twin.s.close(); twin.s = bound(0, "127.0.0.6"); twin.join(); twin.id = late.id; time.sleep(1); there = nets["cod2"][0].players[late.id]["name"]; check(there == late.name and until(lambda: late.joined, 9), f"cod2: nor someone who has been let in and has yet to play ({there}, {late.joined})"); twin.state = late.state = "off"
    # Black Ops III's number stays the same. After a crash, somebody goes on sending with it, from the same address and port as it seems to the proxy.
    ivy = Person("Ivy", P + 4 + 9 * games.index("boiii"), "boiii", load=1).join(); all_on(ivy); time.sleep(2); ivy.crash(); faked = threading.Event(); threading.Thread(target=lambda: [ivy.raw(ivy.packet()) for _ in iter(lambda: faked.wait(1), True)], daemon=True).start(); time.sleep(2); ivy.join(); check(until(lambda: ivy.state == "on" and ivy.joined, 12), f"boiii: nobody can keep a player out by sending in their name after a crash ({ivy.joined})"); faked.set(); ivy.state = "off"
    # A game that ends before it has played, and has another number when it is back.
    ann = Person("Anew", P + 4, "t4mp", load=1); ann.silent_until = 1e12; ann.join(); until(lambda: ann.state == "on", 9); ann.crash(); time.sleep(4); ann.silent_until = 0; ann.join(); check(until(lambda: ann.joined, 9), f"someone whose game ended before it played gets in again soon ({ann.joined})")
    told_to(proxy, "t4mp", ann, "b"); ann.load = 30; until(lambda: ann.maps, 4); time.sleep(1); ann.crash(); time.sleep(2); a = nets["t4mp"][0]; a.mute(b"connect "); ann.silent_until = 0; ann.join(); time.sleep(2.5); ann.crash(); time.sleep(4); a.takes = lambda p: None; ann.join(); check(until(lambda: ann.joined, 9), f"also if that was beside a session that still loads ({ann.joined})")
    # Packets that take long to unpack, from a few addresses.
    old, new = Person("Old", P + 4 + 9 * games.index("cod1"), "cod1", load=1).join(), Person("New", P + 4 + 9 * games.index("cod1"), "cod1", load=1); all_on(old); worst = OOB + b"connect " + packing.pack(bytes(i % 256 for i in range(2048))); socks = [bound(0, f"127.0.7.{i}") for i in range(1, 5)]; [s.sendto(OOB + b"getchallenge 0", old.to) for s in socks]; new.join(); began, gap = time.time(), 0
    for x in nets["cod1"]: x.takes = lambda p: 999 if len(p) > 700 else None
    while time.time() - began < 8: [s.sendto(worst, old.to) for s in socks for _ in range(5)]; gap = max(gap, time.time() - old.heard); time.sleep(.0025)
    check(new.joined and gap < .7, f"packets made to take long to read keep nobody out, and nobody waits ({new.joined}, {gap:.2f} s)")


def certain(proxy, P):
    """Whose ids can be relied on, by the game and what its server says. Plugins and tools are told, and rights by id only count then."""
    kinds = ("cod4x", True, True), ("cod4x", False, False), ("cod2", True, True), ("cod1", True, True), ("cod2x", True, False), ("iw4x", True, True), ("boiii", True, False), ("t4mp", True, False)  # in offline mode, the last
    proxy.write("plugins/Certain.cs", plugin("Certain", """context.Network.Subscribe<PlayerJoined>((e, s) => { context.Logger.LogInformation("certain {Name}: {Is}, may {May}", e.Player.Name, e.Player.IsConfirmed, e.Player.HasPermission("door.open")); return ValueTask.CompletedTask; });"""))
    proxy.write("shared/plugins/Certain.json", "{}"); people, nets = [], []
    for i, (g, says, sure) in enumerate(kinds):
        at = P + 4 + 11 * i; nets.append(real_network(proxy, P, f"n{i}", 4 + 11 * i, g, 1, {"tools": f"127.0.0.1:{at + 1}", **({"onlineMode": False} if g == "t4mp" else {})})[0]); nets[-1].confirms = says; people.append(Person(f"Sam{i}", at, g, load=1))
        proxy.write(f"networks/n{i}/plugins/Permissions.json", json.dumps({"groups": {"everyone": [], "keeper": ["door.*"]}, "players": {p: ["keeper"] for p in (people[-1].account,)}, **({"alsoUnconfirmed": True} if g == "boiii" else {})}))
    proxy.start(); time.sleep(4); [p.join() for p in people]; all_on(*people)
    for i, (g, says, sure) in enumerate(kinds):
        may = sure or g == "boiii"; line = re.findall(rf"certain Sam{i}: (\w+), may (\w+)", proxy.said); check(line == [(str(sure), str(may))], f"{g}, whose server says {says}: certain {sure}, rights {may} ({line})")
        see = Tool(("127.0.0.1", P + 5 + 11 * i), f"n{i}", key=proxy.key); see.wait(lambda: see.states.get("a", {}).get("players")); told = [p["confirmed"] for p in see.states.get("a", {}).get("players", [])]; check(told == [int(sure)], f"{g}: tools are told the same ({told}, {see.problem!r})"); see.leave()
        check((f"Sam{i} has the id" in proxy.said) == (not may), f"{g}: the log says it to whoever has given them rights, if they have none")


def rights(proxy, P):
    """Somebody with rights by their id goes to another server and back, and the proxy restarts. With TICKETS=1 also where the proxy checks who they are."""
    games = ["iw4x", "cod4x", "cod2", "cod1", *(["t4mp"] if TICKETS else [])]; proxy.write("plugins/Tell.cs", plugin("Tell", """context.Network.AddCommand("tellme", "x", (call, ct) => { context.Logger.LogInformation("rights of {Name}: {Is} {Has}", call.Player.Name, call.Player.IsConfirmed, call.Player.HasPermission("door.open")); return ValueTask.CompletedTask; });"""))
    nets = {g: real_network(proxy, P, g, 4 + 12 * i, g, 2, {"onlineMode": True} if g == "t4mp" else {}) for i, g in enumerate(games)}; sams = {g: Person(f"Sam{i}", P + 4 + 12 * i, g, load=1) for i, g in enumerate(games)}
    for g, sam in sams.items(): proxy.write(f"networks/{g}/plugins/Tell.json", "{}"); proxy.write(f"networks/{g}/plugins/Permissions.json", {"groups": {"everyone": [], "keeper": ["door.*"]}, "players": {sam.account: ["keeper"]}})
    def has(g):
        """Where they are, whether their id is certain and whether they have their rights."""
        sam = sams[g]; proxy.listen(); at = next((i for i, s in enumerate(nets[g]) if any(p.get("name") == sam.name for p in s.players.values())), None)
        if at is None or sam.gone: return "not on"
        n = next(n for n, p in nets[g][at].players.items() if p.get("name") == sam.name); nets[g][at].typed.append(f"{n} tellme"); proxy.wait(f"rights of {sam.name}", 3); return "ab"[at], *re.findall(rf"rights of {sam.name}: (\w+) (\w+)", proxy.news)[-1:]
    def check_all(where, what):
        for g in games: check((r := has(g)) == (where, ("True", "True")), f"{g}: {what} ({r})")
    def restart(): time.sleep(2); proxy.stop(); proxy.start(); time.sleep(5)
    proxy.start(); time.sleep(4); [p.join() for p in sams.values()]; all_on(*sams.values()); check_all("a", "they have their rights"); restart(); check_all("a", "also after the proxy has restarted")
    [told_to(proxy, g, sams[g], "b") for g in games]; time.sleep(3); check_all("b", "they go along to another server"); restart(); check_all("b", "and stay when the proxy restarts then")
    [told_to(proxy, g, sams[g], "a") for g in games]; time.sleep(3); check_all("a", "and are the same back on the first")


def many(proxy, P):
    """More servers than an id of a map could tell apart, all of them on the same one."""
    servers = [Server(P + 10 + 2 * i, 0, slots=2, map=f"mp_{i}") for i in range(24)]; proxy.network("big", P + 3, {f"s{i}": s for i, s in enumerate(servers)}, default="s0", name="Big")
    proxy.network("ports", P + 4, {"a": Server(P + 60, 0)}, game="t5mp"); proxy.network("port", 0, {"a": Server(P + 62, 0)}, game="t5mp", listen=f"127.0.0.2:{P + 62}")
    people = [Player(f"P{i}", 50 + i, servers[0], P + 3) for i in range(2)]; proxy.start(); time.sleep(3)
    check(until(lambda: query(P + 3)[0]["sv_maxclients"] == "48", 8), "24 servers with two slots each, and all of them count")
    went = []
    for to in (17, 23, 5, 21): told_to(proxy, "big", people[0], f"s{to}"); went.append(until(lambda: people[0].number in servers[to].players and people[0].maps[-1:] == [f"mp_{to}"], 5)); time.sleep(1)
    check(all(went), f"someone moves between any of them {went}"); servers[0].stop(); check(until(lambda: all(p.number in {n for s in servers[1:] for n in s.players} for p in people[1:]), 12), "and they are rescued to them")
    check("takes no players" not in proxy.said and len(re.findall(r'nobody can join, because "listen" has port', proxy.said)) == 1 and f"ports " in next(l for l in proxy.said.splitlines() if "nobody can join, because" in l), "Black Ops with two different port numbers is warned of, and only that")


def greeted(proxy, P):
    """Black Ops: greetings by others in someone's name, and by the same person again."""
    a, b, c = real_network(proxy, P, "bo", 4, "t5mp", 3); ann, bob, cat = (Person(n, P + 4, "t5mp", load=6) for n in ("Ann", "Bob", "Cat")); proxy.start(); time.sleep(4)
    ann.join(); check(until(lambda: ann.state == "on", 9), "someone joins"); time.sleep(.6); ann.silent_until = time.time() + 6; time.sleep(2.5); ann.raw(b"\1\2\0\0" + b"x" * 25); time.sleep(7); check(ann.plays and not ann.gone, "a forged greeting while they load for the first time does not cut them off")
    bob.join(); all_on(bob); loading_on_b(proxy, "bo", bob); bob.crash(); time.sleep(2); bob.join(); until(lambda: bob.state == "on", 6); bob.crash(); time.sleep(.3); bob.join(); check(until(lambda: bob.joined, 9), f"someone who crashes just after they were let in gets in again ({bob.joined and round(bob.joined, 1)} s)")
    cat.join(); all_on(cat); cat.load = 15; loading_on_b(proxy, "bo", cat, 1.5); greeting = b"\1\2\0\0" + b"x" * 25; end, sent = time.time() + 3, 0
    while time.time() < end: cat.raw(greeting); sent += 1; time.sleep(.002)
    opened = max(int(n) for n in re.findall(r"#(\d+) ", proxy.control("bo sessions"))); extra = Person("Dan", P + 4, "t5mp"); extra.join(); until(lambda: extra.joined, 9); newest = max(int(n) for n in re.findall(r"#(\d+) ", proxy.control("bo sessions"))); check(newest - opened < 25, f"many greetings do not open a connection each ({sent} sent, {newest - opened} opened)")
    check(until(lambda: cat.plays, 14) and not cat.gone, f"and they play on ({cat.gone})")


def again(proxy, P):
    """Someone who has to join again: their game does not hear of it, what plugins see, and what happens if the proxy starts over."""
    lobby, custom, scripts = Fetcher(P + 10, 1, slots=8, map="mp_castle"), Fetcher(P + 12, 2, slots=8, map="mp_custom"), Fetcher(P + 14, 3, slots=8, map="mp_dome"); custom.mod = "mods/custom"; scripts.mod = "mods/iw4madmin"
    proxy.write("plugins/Watch.cs", plugin("Watch", """context.Network.Subscribe<PlayerMoved>((e, s) => { context.Logger.LogInformation("saw {P} moved to {T}", e.Player.Name, e.To.Name); return ValueTask.CompletedTask; });""")); proxy.write("shared/plugins/Watch.json", "{}")
    proxy.network("waw", P + 3, {"lobby": lobby, "custom": custom, "scripts": scripts}, game="t4mp", default="lobby")
    ann, bob, cat = (Player(n, 50 + i, lobby, P + 3) for i, n in enumerate(("Ann", "Bob", "Cat"))); proxy.start(); time.sleep(3)
    told_to(proxy, "waw", ann, "custom"); time.sleep(4.5); check(3 <= len(ann.maps) <= 6 and set(ann.maps) == {"plulocity_other_mod"}, f"told again while they play on, as the first may be lost ({len(ann.maps)})")
    ann.quiet = True; time.sleep(2); count = len(ann.maps); ann.sock.sendto(OOB + b"connectReq", ann.to); time.sleep(.5); ann.sock.sendto(OOB + b"getchallenge 1", ann.to); time.sleep(2); check(len(ann.maps) == count and (lobby.logins, custom.logins) == (0, 1), f"and not once they have left, after which they log in there ({lobby.logins}, {custom.logins})")
    check("saw Ann moved" not in proxy.news, "for plugins they are not moved, but leave and join")
    told_to(proxy, "waw", bob, "scripts"); check(until(lambda: bob.maps == ["mp_dome"]) and "import" in scripts.asked and proxy.wait("saw Bob moved to scripts"), f"to a mod that only has scripts for the server, they are handed over ({bob.maps})")
    # The proxy starts over just after someone was told to join again. It knows nothing of that, and they start where everyone does.
    told_to(proxy, "waw", cat, "custom"); until(lambda: cat.maps); cat.quiet = True; proxy.stop(); proxy.start(); time.sleep(3); before = lobby.logins; [(cat.sock.sendto(OOB + w, cat.to), time.sleep(.5)) for w in (b"connectReq", b"moddl_list", b"getchallenge 1")]
    check(lobby.logins == before + 1 and lobby.questions[-2:] == ["connectReq", "moddl_list"], f"after a restart of the proxy, they start where everyone does, and that server says which mod it has ({lobby.logins - before}, {lobby.questions})")


def returns(proxy, P):
    """Black Ops III asks what map is on whenever it is told of one, and logs in without asking who that was for."""
    lobby, custom = Fetcher(P + 10, 1, slots=8, map="zm_zod"), Fetcher(P + 12, 2, slots=8, map="zm_custom"); proxy.network("bo", P + 3, {"lobby": lobby, "custom": custom}, game="boiii", default="lobby")
    ann, bob = Fan(50, lobby, P + 3), Fan(51, lobby, P + 3); proxy.start(); time.sleep(1); ann.play(1.5); bob.play(1.2)
    told_to(proxy, "bo", ann, "custom"); ann.play(3); custom.players.pop(50, None); time.sleep(2.5); tries = []
    for _ in range(4): before = lobby.logins, custom.logins; told = ann.map(); ann.ask(b"getchallenge 1"); tries.append((told, lobby.logins - before[0], custom.logins - before[1])); time.sleep(3.3)
    check(tries == [("zm_custom", 0, 1)] * 3 + [("zm_zod", 1, 0)], f"they log in on the server whose map they were told, also after their last try {tries}")
    told_to(proxy, "bo", bob, "custom"); bob.play(3); check(bob.map() == "zm_custom", "someone who has the map asks as well"); bob.play(7); custom.players.pop(51, None); time.sleep(2); before = lobby.logins, custom.logins; told = bob.map(); bob.ask(b"getchallenge 1")
    check((told, lobby.logins - before[0], custom.logins - before[1]) == ("zm_zod", 1, 0), f"having played there, they start where everyone does when they come back ({told}, {lobby.logins - before[0]}, {custom.logins - before[1]})")


def emptied(proxy, P):
    """A server is emptied while someone loads its map. That is asked for again and again, and must not cost them a piece of it, or they never have it all."""
    class Loading(Server):
        loads, to = True, None
        def reply(self, game, p, sender):
            if p[:4] != OOB: self.to = game, sender
            super().reply(game, p, sender)
        def answer(self, command, m):
            if command == "copy" and self.loads: self.asked.append("copy"); raise LookupError("client is still loading")
            return super().answer(command, m)
    class Ears:
        def __init__(self, sock): self.sock, self.pieces = sock, []
        def __getattr__(self, name): return getattr(self.sock, name)
        def recv(self, size):
            data = self.sock.recv(size)
            if data[4:9] == b"piece": self.pieces.append(int(data[9:]))
            return data
    a, b = Loading(P + 10, 1), Server(P + 12, 2); proxy.network("main", P + 3, {"a": a, "b": b}, default="a"); ann = Player("Ann", 5, a, P + 3); ears = ann.sock = Ears(ann.sock); proxy.write("shared/plugins/ServerCommand.json", "{}")
    proxy.start(); check(until(lambda: "1 players" in proxy.control("networks") and a.to), "someone is on"); a.asked.clear(); said = []
    for n in range(100):  # they ask for it themselves
        if n in (20, 50): a.typed.append("5 server b")
        a.send(a.to[0], struct.pack("<I", 7) + b"piece%d" % n, a.to[1]); time.sleep(.01)
    time.sleep(.3); missing = sorted(set(range(100)) - set(ears.pieces)); told = [t for who, t in a.told if who == 5]; ears.pieces.clear(); check(not missing and any("still loading" in t for t in told) and 5 in a.players, f"somebody who asks to be moved while they load is told to try again, and loses nothing ({len(missing)} missing, {told})"); a.asked.clear()
    draining = threading.Thread(target=lambda: said.append(proxy.control("main drain a"))); draining.start(); end, sent = time.time() + 5, 0
    while time.time() < end: a.send(a.to[0], struct.pack("<I", 7) + b"piece%d" % sent, a.to[1]); sent += 1; time.sleep(.01)
    time.sleep(.3); missing = sorted(set(range(sent)) - set(ears.pieces)); check(a.asked.count("copy") >= 3 and not missing and not said, f"while they load, everything reaches them ({len(missing)} of {sent} missing, asked {a.asked.count('copy')} times)")
    a.loads = False; draining.join(10); check(said and "ok" in said[0] and 5 in b.players and 5 not in a.players, f"once they have loaded, they are moved: {said}")


def pauses(proxy, P):
    """A server that stands still for a while as a whole, and one whose game does while its agent goes on."""
    a, b, c, d = (Server(P + 10 + 2 * i, i + 1, 8) for i in range(4)); proxy.network("p", P + 3, {"a": a, "b": b, "c": c, "d": d}, default="a", game="t4mp"); proxy.write("shared/plugins/ServerCommand.json", "{}")
    stay, flee, ask = Player("Stay", 60, b, P + 3), Player("Flee", 61, c, P + 3), Player("Ask", 62, a, P + 3); proxy.start(); check(until(lambda: "3 players" in proxy.control("networks")), "everyone is on"); time.sleep(4.5)
    began = time.time(); b.paused = began + 9; c.frozen = began + 14; ask.longest = 0
    check(until(lambda: 61 not in c.players or flee.maps, 12) and 8 < time.time() - began < 11, f"a game that hangs while its agent talks loses its players after a while ({time.time() - began:.1f} s)")
    time.sleep(max(0, began + 12 - time.time())); check(60 in b.players and not stay.maps and stay.gone is None, "one that paused for 9 seconds and is back keeps them"); check("b is down" not in proxy.news, "and never counted as down")
    d.paused = time.time() + 6; a.typed.append("62 server d"); back = d.paused; check(until(lambda: 62 in d.players and ask.maps, 12) and time.time() - back < 1.5, f"whoever waits for a server goes as soon as it is back (after {time.time() - back:.1f} s)"); check(ask.longest < .6, f"and played on until then ({ask.longest:.2f} s)")


def believed(proxy, P):
    """A server that is wrong about who somebody is, as one in other hands could be. With TICKETS=1 the proxy knows it from the login."""
    a, b = real_network(proxy, P, "waw", 4, "t4mp", 2); ann, bob = (Person(n, P + 4, "t4mp") for n in ("Ann", "Bob")); was = Player("Was", 50, a, P + 4); proxy.start(); time.sleep(4)
    ann.join(); all_on(ann); me = str(ann.account); told_to(proxy, "waw", ann, "b"); until(lambda: b.imported); check(b.imported == [(me, int(TICKETS))] and until(lambda: ann.maps), f"the next server is told who comes, and whether that is certain {b.imported}")
    time.sleep(1); n = next(iter(b.players)); b.players[n]["id"] = "9999"; check(proxy.wait(r"b says that #\d+ \S+ is 9999, but they came as " + me), "a server that then says otherwise is named in the log"); time.sleep(2.5); check(proxy.said.count("is 9999, but") == 1 and seen(proxy, ann) == "+", "once, and they are who they were")
    ann.maps.clear(); before = len(a.imported); told_to(proxy, "waw", ann, "a"); until(lambda: len(a.imported) > before); time.sleep(.5); check(a.imported[-1][0] == me and n not in a.players and n in b.players and ann.plays and not ann.maps, "its copy of them as somebody else is refused, and they play on where they are")
    told_to(proxy, "waw", was, "b"); until(lambda: 50 in b.players); check(b.imported[-1] == ("1050", 1), f"those who were on before are who their server said {b.imported[-1:]}")
    if TICKETS:
        a.calls = "7777"; bob.join(); time.sleep(4); check(proxy.wait(r"a says that #\d+ \S+ is 7777, but they came as " + str(bob.account)) and not seen(proxy, bob), "someone new whom their server calls another gets no rights at all"); a.calls = None
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); sock.bind(("127.0.0.1", 0)); a.players[60] = {"id": "1060", "name": "Made", "address": "127.0.0.1:%d" % sock.getsockname()[1]}
        for _ in range(60): sock.sendto(struct.pack("<IhBii", 9, 60, 7, 0, 0) + b"\1", ("127.0.0.1", P + 4)); time.sleep(.1)
        check("saw Made join" not in proxy.said and any("Join again" in k for k in a.kicked), "nor does someone it says it had let in, who never logged in here")


def mute(proxy, P):
    """A server that runs, but whose answers get nowhere, as Plutonium's now and then are from their start on."""
    class Mute(Server):
        silent = True
        def send(self, game, data, to): self.silent or super().send(game, data, to)
    class Shy(Server):
        """Answers no queries, but whoever plays there hears from it."""
        def reply(self, game, p, sender): p.startswith(OOB + b"get") or super().reply(game, p, sender)
    a, b, c = Mute(P + 10, 1), Server(P + 12, 2), Shy(P + 14, 3); proxy.network("main", P + 3, {"a": a, "b": b, "c": c}, default="b"); Player("Cat", 7, c, P + 3); line = "nothing that it sends"
    proxy.start(); began = time.time(); until(lambda: "3 of 3" in proxy.control("networks")); time.sleep(20); check(line not in proxy.said, "a server that has not answered for 20 seconds may be busy")
    check(proxy.wait("a runs, but " + line, 25), f"after a while the log says so ({time.time() - began:.0f} s)"); time.sleep(12)
    check(proxy.said.count(line) == 1, "once, and not of one that answers, or that players hear from"); check("3 of 3" in proxy.control("networks"), "and it is left alone")
    a.stop(); a.silent = False; a.start(); time.sleep(36); check(proxy.said.count(line) == 1, "after a restart it answers, and nothing is said")
    a.stop(); a.silent = True; a.start(); check(until(lambda: proxy.said.count(line) == 2, 45), "if it does it again at a later start, that is said too")


def quits(proxy, P):
    """Servers that are told to quit. Their agents keep them from saying so to the players, and hang up."""
    class Quits(Server):
        """Its program hangs then, as Black Ops' does now and then."""
        quit = False; at = {}
        def reply(self, game, p, sender):
            if self.quit: return
            if p[:4] != OOB: self.at = {**self.at, struct.unpack_from("<h", p, 4)[0]: sender}
            super().reply(game, p, sender)
        def ran(self, command):
            def hangs_up(): time.sleep(.2); self.stop()
            if command == b"quit": self.quit = True; threading.Thread(target=hangs_up, daemon=True).start()
            return b""
        def start(self): self.quit = False; super().start()
    a, b, lone = Quits(P + 10, 1), Server(P + 12, 2), Quits(P + 14, 3); proxy.network("main", P + 3, {"a": a, "b": b}, default="a", tools=f"127.0.0.1:{P + 5}"); proxy.network("lone", P + 4, {"a": lone}, default="a", tools=f"127.0.0.1:{P + 6}")
    ann, bob, cat, dan = Player("Ann", 5, a, P + 3), Player("Bob", 6, a, P + 3), Player("Cat", 7, a, P + 3), Player("Dan", 8, lone, P + 4); proxy.start(); check(until(lambda: "3 players" in proxy.control("networks") and "1 players" in proxy.control("networks")), "everyone is on"); time.sleep(4)
    see, other = (Tool(("127.0.0.1", P + 5 + i), n, key=proxy.key) for i, n in enumerate(("main", "lone"))); see.wait(lambda: len(see.states) == 2); other.wait(lambda: other.states)
    a.send(a.game, OOB + b"disconnect", a.at[7]); check(until(lambda: cat.gone), "what a server that runs says to somebody reaches them"); cat.leave(); a.players.pop(7); time.sleep(6)
    see.events.clear(); began = time.time(); see.command("a", "exec", pack((1, "quit"))); check(until(lambda: ann.maps and bob.maps, 10) and time.time() - began < 3, f"a server is told to quit, and its players are on the next after {time.time() - began:.1f} s")
    check({5, 6} <= b.players.keys() and ann.gone is None and bob.gone is None, "both of them, and nobody was told to leave"); see.wait(lambda: len(see.of("player.joined", "b")) == 2)
    check(len(see.of("server.down")) == 1 and not see.of("player.left") and [one(m.fields, 6) for m in see.of("player.joined", "b")] == [1, 1], f"tools hear of it as of a crash {[(m.server, m.type) for m in see.events]}")
    a.start(); check(until(lambda: see.of("server.up")), "it is back"); time.sleep(2); check({5, 6} <= b.players.keys() and not a.players and len(ann.maps) == 1, "and they stay where they are")
    other.command("a", "exec", pack((1, "quit"))); check(proxy.wait("lone .* a is down"), "a server that is alone quits"); time.sleep(4); check(not dan.maps and dan.gone is None, "its player waits"); lone.start(); check(until(lambda: dan.maps and 8 in lone.players) and dan.gone is None, "and is taken back in")
    for p in (ann, bob, dan): p.leave()


for name in PARTS:
    if PART not in (None, name): continue
    print("==", name, flush=True); base = port(name); proxy = Proxy(SOURCE, base + 2)
    try: globals()[name](proxy, base)
    except Exception: print(proxy.said[-4000:]); raise
    finally: os.environ.get("SHOW") and print(proxy.said); proxy.close()
finish()
