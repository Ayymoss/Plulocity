"""Several networks in one proxy, with simulated servers and players: test_networks.py [FOLDER_OF_THE_PROXY [files|isolation|listing|rescue|alone|permanent|plain|logs|agents]]

Each part can run at the same time as the others.
"""
import base64, json, os, re, shutil, socket, sys, threading, time, urllib.error, urllib.parse, urllib.request
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from pushed_log import PushedLog
from simulation import *

PARTS = ["files", "isolation", "listing", "rescue", "alone", "permanent", "plain", "logs", "agents"]; PART = sys.argv[2] if len(sys.argv) > 2 else None
if PART not in (None, *PARTS): sys.exit(f"there is no part {PART}")
SOURCE = sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"
# Below 32768, from where on Linux gives ports to connections, which may then have the one a server wants.
def port(part): return 27100 + 100 * PARTS.index(part)


def files(proxy, P):
    """Mistakes are named, and only cost the network they are in."""
    s = [Server(P + 10 + 2 * i, i % 16) for i in range(8)]; good = {"a": s[0], "b": s[1]}
    proxy.network("good", P + 3, good, default="a")
    def bad(folder, expected, servers=None, /, **settings):
        proxy.network(folder, settings.pop("port", P + 4), servers or {"a": s[2]}, **settings); wrong[folder] = expected
    wrong = {}
    bad("nodefault", "'default' has to say", {"a": s[2], "b": s[3]}); bad("typo", "there is no setting 'defualt'", defualt="a"); bad("nogame", "there is no game 't9'", game="t9"); bad("elsewhere", "default server 'x' is not", default="x")
    bad("rescuer", "rescue server 'x' is not", rescue=["x"]); bad("noserver", "it has no servers", {}); bad("Upper", "small letters"); bad("twice", "two of its servers", {"a": s[2], "b": s[2]}, default="a")
    bad("older", "there is no setting 'listedServer'", listedServer=s[3].config); bad("bo", "by the default server, which has the key", game="t5mp", announce=True); bad("longname", "'name' is 1 to 64", name="x" * 65); bad("quoted", "'description' is 1 to 128", description='a "b"')
    wrong["noserver"] = "it has no servers"; proxy.write("networks/half/network.json", {"game": "t4mp", "listen": f"127.0.0.1:{P + 4}"}); wrong["half"] = "it has to have 'servers'"; proxy.write("networks/noserver/network.json", {"game": "t4mp", "listen": f"127.0.0.1:{P + 4}", "servers": {}}); os.makedirs(proxy.path("networks/empty")); wrong["empty"] = "there is no network.json"
    bad("twin1", "twin2 also has port", {"a": s[4]}, port=P + 5); bad("twin2", "twin1 also has port", {"a": s[5]}, port=P + 5); bad("same1", "same2 also has the server at", {"a": s[6]}, port=P + 6); bad("same2", "same1 also has the server at", {"a": s[6]}, port=P + 7)
    proxy.start(); time.sleep(.5)
    for name, expected in wrong.items(): line = next((l for l in proxy.news.split("\n") if f"network {name} does not run" in l), "nothing"); check(expected in line, f"{name}: {line[-160:]}")
    check("good on" not in proxy.news and "networks" and re.search(r"good t4mp on .*, 2 of 2 servers up, 0 players", proxy.control("networks")), "the good one runs"); check("typo is not running" in proxy.control("typo sessions"), "the control port says who does not")
    proxy.network("typo", P + 4, {"a": s[2]}); check(proxy.control("typo restart") == "ok" and query(P + 4)[0]["sv_maxclients"] == "4", "a corrected one starts without a restart of the proxy")
    proxy.network("typo", P + 3, {"a": s[2]}); check("good also has port" in proxy.control("typo restart") and query(P + 4)[0] is not None, "not if that takes what another has; it goes on as it was")
    proxy.write("networks/typo/network.json", "{ nonsense"); check("network.json" in proxy.control("typo restart") and query(P + 4)[0] is not None, "nor with a broken file")
    check("commands" in proxy.control("nobody sessions") and "commands" in proxy.control("good nonsense"), "the control port explains itself")


def isolation(proxy, P):
    """Each has its own players, plugins, state and view, and what happens to one does not matter to the other."""
    red, blue = [Server(P + 10, 1), Server(P + 12, 2)], [Server(P + 14, 1), Server(P + 16, 2)]
    proxy.environment = {"PLULOCITY_ADMIN_PASSWORD_BLUE_1": "secret"}
    proxy.network("red", P + 3, {"one": red[0], "two": red[1]}, default="one", adminView=f"127.0.0.1:{P + 5}"); proxy.network("blue-1", P + 4, {"one": blue[0], "two": blue[1]}, default="one", adminView=f"127.0.0.1:{P + 6}", name="Blue")
    probe = plugin("Probe", '''context.Network.RegisterCommand("who", "test", async (call, ct) => await call.ReplyAsync($"{context.Network.Name} {context.Network.Game} {++_count} {context.Network.Players.Count} {_text}", ct));
        _text = context.LoadConfig(new Config("default")).Text; context.Network.RegisterCommand("crash", "test", async (call, ct) => { await Task.Yield(); context.SaveState(new Config(context.Network.Name)); });''', more='public sealed record Config(string Text);', members="private static int _count; private string _text = \"\";")
    proxy.write("plugins/Probe.cs", probe); proxy.write("shared/plugins/Probe.json", '{ "text": "shared" }'); proxy.write("networks/blue-1/plugins/Probe.json", '{ "text": "own" }'); proxy.write("shared/plugins/ServerCommand.json", "{}")
    proxy.write("plugins/Zombies.cs", plugin("Zombies", say('"zombies"'), members='public override IReadOnlyCollection<string> Games => ["t4sp"];')); proxy.write("shared/plugins/Zombies.json", "{}"); proxy.write("networks/red/plugins/Zombies.json", "{}")
    a, b = Player("Ann", 5, red[0], P + 3), Player("Bob", 5, blue[0], P + 4); proxy.start(); check(until(lambda: "red t4mp on" in proxy.control("networks") and proxy.control("networks").count(" 1 players") == 2), "a player in each, with the same id: " + proxy.control("networks").replace("\n", " | "))
    def types(server, what): server.told.clear(); server.typed.append(f"5 {what}"); until(lambda: server.told, 3); return server.told[-1][1] if server.told else None
    until(lambda: types(red[0], "who"), 4); first = types(red[0], "who"); types(red[0], "who"); second = types(blue[0], "who"); check(first.startswith("red t4mp") and first.endswith("1 shared") and second and second.startswith("Blue t4mp 1 1 own"), f"each has its own copy of a plugin, with its own settings and nothing shared, not even static fields: {first} / {second}")
    check("Zombies is for t4sp, and not for t4mp" in proxy.said and proxy.said.count("is for t4sp") == 1 and "zombies" not in proxy.said, "a plugin for another game is left out, which is only a mistake in a network's own folder")
    types(red[0], "crash"); check(until(lambda: os.path.exists(proxy.path("networks/red/state/plugins/Probe.json"))) and not os.path.exists(proxy.path("networks/blue-1/state/plugins/Probe.json")), "state is kept for each")
    check("two" in (types(red[0], "server list") or "") and red[0].typed == [], "the bundled plugins are there"); red[0].typed.append("5 server two"); check(until(lambda: 5 in red[1].players) and until(lambda: a.maps) and not b.maps, "a move in one"); check(5 in blue[0].players and 5 not in blue[1].players, "the other's player with the same id stays")
    check("there is no admin view, because PLULOCITY_ADMIN_PASSWORD_RED is not set" in proxy.said, "a view without a password is not opened, and that is said")
    def rcon(password):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s: s.settimeout(1.5); s.sendto(OOB + f"rcon {password} status".encode(), ("127.0.0.1", P + 6)); return s.recv(65535).decode("latin-1")
    def view(command):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s: s.settimeout(3); s.sendto(OOB + f"rcon secret {command}\0".encode(), ("127.0.0.1", P + 6)); return [json.loads(l) for l in s.recv(65535)[4:].decode("ascii").split("\n")[1:] if l]
    check(rcon("secret").rstrip().endswith("\nplulocity: 1"), "a view says that it is one"); told = view("plulocity"); check(told[0] == {"plulocity": 1, "name": "Blue", "game": "t4mp", "address": "127.0.0.1", "port": P + 4, "servers": 2, "can": ["move", "say", "id", "where", "follow"]} and told[1] == {"server": "one", "map": "mp_castle", "mode": "dm", "slots": 4, "online": True, "open": True, "default": True, "game": f"127.0.0.1:{P + 14}", "players": [0], "ids": ["1005"]} and told[2]["players"] == [], f"and what is behind it: {told}")
    blue[0].told.clear(); check(view("plulocity say one hello  you all") == [{"ok": True}] and blue[0].told == [(5, "hello  you all")], f"a message to one server {blue[0].told}"); check(view("plulocity move 0 two") == [{"ok": True}] and 5 in blue[1].players and view("plulocity")[2]["players"] == [0], "a move, in which they keep their slot")
    told = view("plulocity"); check(told[-1]["moves"][0]["from"] == "one" and told[-1]["moves"][0]["to"] == "two" and told[-1]["moves"][0]["id"] == "1005" and not told[-1]["moves"][0]["rescued"] and told[2]["ids"] == ["1005"], f"which it tells of {told[-1]}")
    where = view("plulocity where 1005")[0]; check(where["server"] == "two" and where["from"] == "one" and where["rescued"] is False and where["seconds"] < 5 and not view("plulocity where 1006")[0]["ok"], f"or when asked about one {where}"); check(view("plulocity move id:1005 one") == [{"ok": True}] and until(lambda: 5 in blue[0].players) and view("plulocity where 1005")[0]["from"] == "two" and view("plulocity move id:1005 two") == [{"ok": True}], "moves go by id too")
    check(not view("plulocity move 0 two")[0]["ok"] and "nobody" in view("plulocity move 7 one")[0]["reason"] and "nobody" in view("plulocity move id:77 one")[0]["reason"] and "no server" in view("plulocity move 0 x")[0]["reason"] and "can do" in view("plulocity dance")[0]["reason"], "and why not"); view("plulocity move 0 one"); until(lambda: 5 in blue[0].players)
    check("Bob" in rcon("secret") and "Ann" not in rcon("secret"), "the other's shows its own players"); log = PushedLog(("127.0.0.1", P + 6), key="0", password="secret"); check(until(lambda: "Bob" in log.text) and "Ann" not in log.text, "and so does its log"); log.leave()
    view("plulocity move 0 two"); check(until(lambda: view("plulocity where 1005")[0].get("from") == "one"), "someone was moved"); b.leave(); blue[1].players.pop(5); until(lambda: not view("plulocity where 1005")[0]["ok"], 15); b = Player("Bob", 5, blue[1], P + 4)
    check(until(lambda: (w := view("plulocity where 1005")[0])["ok"] and "from" not in w, 10), f"but not once they have left and are back by themselves {view('plulocity where 1005')}")

    library = os.path.join(proxy.folder, "plugins", "ServerCommand", "ServerCommand.dll"); data = open(library, "rb").read()
    with open(library, "wb") as f: f.write(data)  # not possible, or fatal, if it were in use
    b.longest = 0; red[1].slots = 5; check(proxy.control("red restart") == "ok", "one restarts"); check(until(lambda: "1 players" in proxy.control("networks").split("\n")[1]) and a.gone is None and len(a.maps) == 1 and 5 in red[1].players, "its player stays on"); check(b.longest < .5, f"the other's notices nothing: {b.longest:.2f} s")
    # What it listens on taken away, it cannot start.
    b.longest = 0; proxy.listen(); taken = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); taken.bind(("127.0.0.1", P + 7)); proxy.network("red", P + 7, {"one": red[0], "two": red[1]}, default="one"); said = proxy.control("red restart"); check("ok" not in said and len(said) > 10, f"one that cannot start says why: {said}")
    check(proxy.wait(r"red has stopped. Starting it again in 1 s", 6) and proxy.wait(r"red has stopped. Starting it again in 2 s", 8), "and is tried again, less and less often"); check(b.longest < .5 and "red is not running" in proxy.control("networks"), f"which the other does not notice: {b.longest:.2f} s"); taken.close(); check(until(lambda: "red t4mp on" in proxy.control("networks"), 12), "until it works")
    a.to = ("127.0.0.1", P + 7); check(until(lambda: "red t4mp on" in proxy.control("networks") and proxy.control("networks").count(" 1 players") == 2, 10) and a.gone is None, "and its player is back")
    a.leave(); b.leave()


def logs(proxy, P):
    """Every server's log is pushed to those who follow it, whatever happens in between."""
    s = [Server(P + 10, 1), Server(P + 12, 2)]; s[1].follows = False; proxy.environment = {"PLULOCITY_ADMIN_PASSWORD_LOGS": "secret"}
    proxy.network("logs", P + 3, {"new": s[0], "old": s[1]}, default="new", adminView=f"127.0.0.1:{P + 5}"); proxy.start(); until(lambda: "2 of 2" in proxy.control("networks") or "logs t4mp on" in proxy.control("networks"))
    def Follow(name, key="next", password="secret"): return PushedLog(("127.0.0.1", P + 5), name, key, password)
    a, b, old = Follow("new"), Follow("new"), Follow("old"); check("200 OK" in a.head and "application/x-ndjson" in a.head and until(lambda: "next" not in (a.key, b.key)), f"it begins by saying where the log is now {a.key} {old.key}")
    took = []
    for i in range(20): began = time.time(); s[0].log += f"  0:01 say;1;0;Ann;{i} caf".encode() + b"\xe9\n"; until(lambda: len(a.lines) > i, 2); took.append(a.times[i] - began)
    check(a.lines[0] == "  0:01 say;1;0;Ann;0 caf\u00e9" and len(a.lines) == 20 and max(took) < .15, f"a line is there {1000 * sorted(took)[10]:.0f} ms after the game wrote it, {1000 * max(took):.0f} at most"); check(until(lambda: b.text == a.text), "for everyone who follows")
    check(proxy.wait("old does not send its log, as its agent is too old", 5) and old.text == "", "an agent that is too old is named")
    # Those who come back.
    key = b.key; b.leave(); s[0].log += b"while away\n"; b = Follow("new", key); check(until(lambda: b.text == "while away\n") and b.missed == 0, "who was away gets what they missed")
    s[0].cuts += 1; s[0].log += b"cut off\n"; check(until(lambda: a.text.endswith("while away\ncut off\n")) and a.text.count("cut off") == 1, "a cut between the proxy and the server loses and repeats nothing")
    key = b.key; b.leave(); s[0].log += b"too old\n"; until(lambda: "too old" in a.text); s[0].kept = len(s[0].log); s[0].log += b"young\n"; b = Follow("new", key); check(until(lambda: b.text == "young\n") and b.missed > 0, f"and what is too old is said to be missing {b.missed}")
    s[0].kept = 0; s[0].stop(); time.sleep(1.5); s[0].log = b"  0:00 InitGame\n"; s[0].start(); check(until(lambda: a.text.endswith("young\n  0:00 InitGame\n"), 6) and a.missed == 0, f"after a restart of the server it goes on by itself, from its first line {a.text[-60:]!r} {a.missed}")
    check("401" in Follow("new", password="Secret").head, "not without the password"); c = Follow("later"); check("200 OK" in c.head, "one that is not in the network yet can be waited for")
    check(until(lambda: a.quiet > 0 and c.quiet > 0, 7), f"and there is a sign of life when nothing happens {a.quiet} {c.quiet}")
    # The network as one server.
    n = Follow(""); s[0].log += b"  0:09 say;1;0;Ann;to nobody\n"; ann = Player("Ann", 5, s[0], P + 3); check(until(lambda: any(" J;" in l and l.endswith(";0;Ann") for l in n.lines)), f"the network's own log says who joins {n.lines}")
    talking = True
    def talk():
        i = 0
        while talking: s[0].log += f"  0:10 say;1005;0;Ann;word {i}\n".encode(); i += 1; time.sleep(.02)
        talk.said = i
    t = threading.Thread(target=talk); t.start(); time.sleep(.5); proxy.control("logs restart"); time.sleep(3); talking = False; t.join(); words = lambda: [int(l.rsplit("word ", 1)[1]) for l in n.lines if "word " in l]
    check(until(lambda: len(words()) >= talk.said) and words() == list(range(talk.said)), f"a restart of the network loses and repeats nothing of {talk.said} lines, {len(words())} came"); check(sum(" J;" in l or " Q;" in l for l in n.lines) == 1, "and nobody seems to leave")
    key = n.key; n.leave(); ann.leave(); s[0].players.clear(); time.sleep(1); n = Follow("", key); check(until(lambda: any(" Q;" in l for l in n.lines), 40) and not any(" J;" in l for l in n.lines) and n.missed == 0, f"and goes on where it was {n.lines}"); n.leave()
    for x in (a, b, c, old): x.leave()


def listing(proxy, P):
    """What browsers and lists are told."""
    s = [Server(P + 10, 1, 40), Server(P + 12, 2, 40, map="mp_makin", mode="war")]; lone = Server(P + 16, 1, 30); same = [Server(P + 20 + 2 * i, n) for i, n in enumerate((3, 3, 4))]
    proxy.network("big", P + 3, {"one": s[0], "two": s[1]}, default="two", name="The Big One"); proxy.network("lone", P + 4, {"it": lone}); proxy.network("same", P + 5, dict(zip("abc", same)), default="a"); proxy.start(); time.sleep(1.5)
    info, who = query(P + 3); check(info["sv_hostname"] == "The Big One" and info["sv_maxclients"] == "64" and not who and info["mapname"] == "mp_makin", f"name, slots up to the most, and the default server's map: {info}")
    info, _ = query(P + 4); check(info["sv_hostname"] == "Server 1" and info["sv_maxclients"] == "30" and info["mapname"] == "mp_castle", "a server on its own speaks for itself")
    s[0].bots = 9; few = [Player(f"R{i}", 90 + i, s[i % 2], P + 3) for i in range(3)]
    check(until(lambda: sorted(re.findall('"(.*?)"', "".join(query(P + 3)[1]))) == ["R0", "R1", "R2"], 6) and query(P + 3, "getinfo")[0]["clients"] == "3", f"three people and nine bots: only the people are told of {query(P + 3)[1]}")
    for p in few: p.leave(); [x.players.pop(p.number, None) for x in s]
    s[0].bots = 0
    everyone = [Player(f"P{i}", 100 + i, s[i % 2], P + 3) for i in range(72)]
    check(until(lambda: len(query(P + 3)[1]) == 63, 6), f"72 on 80 slots: {len(query(P + 3)[1])} shown, so that people can still join")
    everyone += [Player(f"P{i}", 100 + i, s[i % 2], P + 3) for i in range(72, 80)]; check(until(lambda: len(query(P + 3)[1]) == 64, 6), "80 on: full")
    check(until(lambda: re.search(r"same .* b takes no players, because it has the same PLULOCITY_SERVER_NUMBER as a, 3", proxy.said), 5) and query(P + 5)[0]["sv_maxclients"] == "8", "two servers with the same number: the second is left out, and that is said")
    for p in everyone: p.leave()


def rescue(proxy, P):
    """Where players go when their server dies."""
    modes = {"hub": "lobby", "sd1": "sd", "sd2": "sd", "sd3": "sd", "gun": "gun"}; s = {n: Server(P + 10 + 2 * i, i, 8, mode=m) for i, (n, m) in enumerate(modes.items())}; t = {n: Server(P + 30 + 2 * i, i, 8, mode=m) for i, (n, m) in enumerate(modes.items())}
    proxy.network("modes", P + 3, s, default="hub"); proxy.network("order", P + 4, t, default="hub", rescue=["gun", "sd2"])
    for i in range(3): s["sd3"].players[900 + i] = {"id": str(900 + i), "name": f"Sitting{i}", "address": "-"}
    players = [Player(f"M{i}", 10 + i, s["sd1"], P + 3) for i in range(6)]; ordered = [Player(f"O{i}", 10 + i, t["sd1"], P + 4) for i in range(2)]
    proxy.start(); check(until(lambda: "6 players" in proxy.control("networks") and "2 players" in proxy.control("networks")), "everyone is on"); time.sleep(4.5)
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
    proxy.write("plugins/Hands.cs", plugin("Hands", """context.Network.RegisterCommand("add", "test", async (call, ct) => await Try(call, async () => (await context.Network.AddServerAsync(call.Arguments[0], System.Net.IPEndPoint.Parse(call.Arguments[1]), System.Net.IPEndPoint.Parse(call.Arguments[2]), call.Arguments[3] == "good", ct)).Name, ct));
        context.Network.RegisterCommand("take", "test", async (call, ct) => await Try(call, async () => (await context.Network.RemoveServerAsync(_gone[call.Arguments[0]] = context.Network.FindServer(call.Arguments[0]) ?? _gone.GetValueOrDefault(call.Arguments[0]) ?? throw new ArgumentException("no such server"), call.Arguments[1] == "good", ct)).ToString(), ct));""",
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
                sock.sendto(OOB + b"connect x" if b"connectResponse" not in got else struct.pack("<IhBii", sequence, number, 7, 0, 0) + b"\1", ("127.0.0.1", P + 3)); sequence += 1
                try: got += sock.recv(65535)
                except OSError: pass
        return [x.number for x in s if number in x.first]
    s[0].stop(agent_only=True); check(until(lambda: "1 of 2" in proxy.control("networks"), 5) and joins(5) == [1], "one without its agent is not used while another has it")
    s[1].stop(agent_only=True); check(until(lambda: "0 of 2" in proxy.control("networks"), 5) and "without" not in proxy.control("main servers"), "one that only just lost it may be starting")
    check(proxy.wait("one runs, but its agent does not answer", 25) and until(lambda: proxy.control("main servers").count("runs without its agent") == 2, 5), "after a while it counts as running without")
    check(joins(6) == [0], "people can join it then"); s[0].stop()
    s[0].start(); check(until(lambda: "1 of 2" in proxy.control("networks"), 5) and joins(8) == [0], "until an agent is back"); time.sleep(1.5); said = proxy.news.count("but its agent does not answer"); check(said == 2, f"it is said once for each {said}")


def agents(proxy, P):
    """Servers that wait for their agent get it, and those with another are named."""
    a, b, c = Server(P + 10, 1), Server(P + 12, 2), Server(P + 14, 3); folder = os.path.join(proxy.folder, "agents"); shutil.rmtree(folder, ignore_errors=True); code = os.urandom(700_000)
    for name, content in {"VERSION": b"v2\n", "BUILDS": b"need t4mp x\n", "t4mp/agent.dll": code, "t6mp/agent.dll": b"other"}.items():
        path = os.path.join(folder, name); os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f: f.write(content)
    a.version, b.version = "v2", "v1"; c.stop(); proxy.network("main", P + 3, {"a": a, "b": b, "c": c}, default="a"); proxy.start()
    def waiting(game, asked, seconds=8):
        """What Plutainer has at the agent's port before the game starts."""
        files = {}; door = soon(lambda: socket.create_server(("127.0.0.1", c.agent))); door.settimeout(1); end = time.time() + seconds
        while time.time() < end:
            try: s, _ = door.accept()
            except OSError: continue
            with s:
                s.settimeout(3); data = b""; command = None
                try:
                    while b"\n" not in data: data += more(s)
                    head, _, body = data.partition(b"\n"); _, command, arg, size = head.decode().split(" ")
                    while len(body) < int(size): body += more(s)
                    asked.append(command)
                    if command == "file": files[arg] = body
                    if command in ("agent", "file", "done"): s.sendall(b"ok 0 " + game.encode() * (command == "agent") + b"\n")
                except OSError: continue
            if command == "done": door.close(); return files, arg
        door.close(); return files, None
    check(proxy.wait(r"b has another agent \(v1\) than this proxy \(v2\)") and "a has another" not in proxy.news, "a server with another agent is named, and only that")
    asked = []; files, version = waiting("t4mp", asked); check(files == {"agent.dll": code, "BUILDS": b"need t4mp x\n"} and version == "v2", f"one that waits gets its agent, and what builds it works with ({sorted(files)}, {version})")
    check("2 of 3 servers up" in proxy.control("networks"), "it does not count as up meanwhile"); check(proxy.wait("gave c its agent, version v2"), "which is said")
    c.version = "v2"; c.start(); check(until(lambda: "3 of 3 servers up" in proxy.control("networks")), "then it comes up"); c.stop(); proxy.listen()
    asked = []; files, version = waiting("t6mp", asked); check(not files and asked.count("agent") > 1 and proxy.news.count("it is a server for t6mp, and this network is for t4mp") == 1, f"not one for another game, which is said once ({sorted(files)})")
    shutil.rmtree(folder); proxy.listen(); files, version = waiting("t4mp", [], 5); check(not files and proxy.wait("came without agents"), "a proxy without agents says so")


for part in (files, isolation, logs, listing, rescue, alone, permanent, plain, agents):
    if PART not in (None, part.__name__): continue
    print("==", part.__name__); base = port(part.__name__); proxy = Proxy(SOURCE, base + 2)
    try: part(proxy, base)
    except Exception: print(proxy.said[-4000:]); raise
    finally: proxy.close()
finish()
