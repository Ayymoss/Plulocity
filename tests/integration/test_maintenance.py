"""The bundled plugin Maintenance, with simulated servers and players: test_maintenance.py [FOLDER_OF_THE_PROXY [drains|stuck|restarts|fails|everything|last|daily|resumes]]

Each part can run at the same time as the others.
"""
import json, os, re, sys, threading, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *
import link

PARTS = ["drains", "stuck", "restarts", "fails", "everything", "last", "daily", "resumes"]; PART = sys.argv[2] if len(sys.argv) > 2 else None
if PART not in (None, *PARTS): sys.exit(f"there is no part {PART}")
SOURCE = sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"
PLUGIN = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "plugins", "Maintenance", "MaintenancePlugin.cs"), encoding="utf-8").read()
def port(part): return 26240 + 12 * PARTS.index(part)


class Game(Server):
    """One whose matches end, and that something starts again once it has quit."""
    over = False
    obeys = True  # whether it quits when it is told to
    away = 3  # how long it is gone then, which the proxy takes a moment to notice. None for good
    def __init__(self, *what, **more): self.quits = []; super().__init__(*what, **more)
    def state(self): return super().state() + link.pack((7, self.over))
    def ran(self, command):
        if command != b"quit": return super().ran(command)
        self.quits.append((time.time(), list(self.players)))
        if self.obeys: threading.Timer(.05, self.again).start()
        return b""
    def again(self):
        self.stop()
        if self.away is not None: time.sleep(self.away); self.start()


# Says which servers take people, whenever that changes, closes some, and stands in for Scaler.
STAND = plugin("Stand", """var config = context.LoadConfig(new Config([], [])); var net = context.Network;
        foreach (var name in config.Closes) net.FindServer(name)!.IsOpen = false;
        net.AddFunction("scaler.list", (_, _) => ValueTask.FromResult(JsonSerializer.SerializeToUtf8Bytes(config.Scaled.Select(s => new { name = s, template = "x", isPrivate = true, isTaken = false }))));
        _ = Task.Run(async () => { for (var last = ""; !stopping.IsCancellationRequested; await Task.Delay(50)) { var now = string.Join(' ', net.Servers.Where(s => s is { IsOnline: true, IsOpen: true }).Select(s => s.Name)); if (now != last) context.Logger.LogInformation("open: [{S}]", last = now); } });""",
    more="public sealed record Config(List<string> Scaled, List<string> Closes);", head="using System.Text.Json;\n")


class Network:
    def __init__(self, proxy, P, limits=(120, 600), settings=None, stand=None, **servers):
        """Each server by its name: how many slots, and which mode. Ann is admin, with the number 5."""
        self.proxy, self.port, self.servers = proxy, P + 1, {n: Game(P + 2 + 2 * i, i + 1, slots, mode=mode) for i, (n, (slots, mode)) in enumerate(servers.items())}
        proxy.network("main", P + 1, self.servers, default=next(iter(servers)))
        # Nobody has to wait for minutes here.
        self.source = PLUGIN.replace("DownLimit = TimeSpan.FromMinutes(2), BackLimit = TimeSpan.FromMinutes(10)", "DownLimit = TimeSpan.FromSeconds({}), BackLimit = TimeSpan.FromSeconds({})".format(*limits)); assert limits == (120, 600) or self.source != PLUGIN
        proxy.write("shared/plugins/Permissions.json", {"groups": {"everyone": [], "admin": ["maintenance.use"]}, "players": {"1005": ["admin"]}, "alsoUnconfirmed": True}); proxy.write("shared/plugins/ServerCommand.json", "{}")
        proxy.write("plugins/Maintenance/MaintenancePlugin.cs", self.source); proxy.write("shared/plugins/Maintenance.json", settings or {}); proxy.write("plugins/Stand.cs", STAND); proxy.write("shared/plugins/Stand.json", stand or {})
    def __getitem__(self, name): return self.servers[name]
    def start(self, **people):
        """Who is on which server at first."""
        self.people = {name: Player(name, 5 + i, self[on], self.port) for i, (name, on) in enumerate(people.items())}; self.proxy.start(); self.ready()
    def ready(self):
        ready = until(lambda: f"{len(self.servers)} of {len(self.servers)} servers up, {len(self.people)} players" in self.proxy.control("networks"), 15); assert ready, self.proxy.control("networks")
    def restart(self): self.proxy.stop(); self.proxy.start()
    def reload(self): self.source += "\n// changed"; self.proxy.listen(); self.proxy.write("plugins/Maintenance/MaintenancePlugin.cs", self.source); assert self.proxy.wait("reloaded plugin Maintenance", 15)
    def on(self, name): return sorted(p.name for p in self.people.values() if p.number in self[name].players)
    def told(self, who="Ann"): return [text for s in self.servers.values() for n, text in list(s.told) if n == self.people[who].number]
    def hears(self, text, who="Ann", seconds=10): return until(lambda: any(re.search(text, t) for t in self.told(who)), seconds)
    def types(self, line, answer, who="Ann"):
        """Whether someone who types a command is answered so."""
        [s.told.clear() for s in self.servers.values()]; number = self.people[who].number
        next(s for s in self.servers.values() if number in s.players).typed.append(f"{number} {line}")
        ok = bool(self.hears(answer, who)); return ok or print("    was told", self.told(who)) or False
    def open(self): return (re.findall(r"open: \[(.*?)\]", self.proxy.said) or [""])[-1].split()
    def opens(self, *names, seconds=10): return bool(until(lambda: self.open() == list(names), seconds)) or print("    open are", self.open()) or False
    def nobody_lost(self): return all(p.gone is None for p in self.people.values())


def drains(proxy, P):
    """One server is closed, and people leave it once their match is over."""
    net = Network(proxy, P, a=(8, "dm"), b=(4, "dm"), c=(8, "dm"), d=(8, "war")); a, b, c, d = net.servers.values(); net.start(Ann="d", Bob="a", Cat="a", Dan="a")
    b.players[40] = {"id": "1", "name": "Al", "address": "-"}; time.sleep(1)
    check(net.types("drain a", "permission|may not|not allowed|no such", "Bob") and net.opens("a", "b", "c", "d"), "not everyone may"); check(net.types("drain", "use /drain") and net.types("drain x", "no server called x") and net.types("open", "use /open") and net.types("restart", "use /restart"), "how to use it")
    check(net.types("drain a", "a is closed, and empty once its match is over") and net.opens("b", "c", "d"), "it is closed at once"); check(net.hears("about to close", "Bob") and not net.hears("about to close", "Ann", .1), "whoever is on is warned, and nobody else")
    check(net.types("server a", "not taking players"), "nobody new gets there"); time.sleep(2); check(net.on("a") == ["Bob", "Cat", "Dan"], "they play on")
    a.over = True; check(net.hears("a is closed and empty"), "until the match is over"); a.over = False; check(net.on("c") == ["Bob", "Cat", "Dan"] and not a.quits, f"then they go to where there is most room in the same mode, together ({net.on('b')} {net.on('c')} {net.on('d')})"); check(net.opens("b", "c", "d"), "it stays closed")
    check(net.types("open a", "a is open again") and net.opens("a", "b", "c", "d"), "until it is opened"); check(net.types("open a", "a is open$"), "once is enough")
    check(net.types("drain c now", "c is closed, and empty once everyone has been moved") and net.hears("c is closed and empty") and net.on("a") == ["Bob", "Cat", "Dan"], "with now, at once"); net.types("open c", "c is open again")
    began = time.time(); check(net.types("drain b", "b is closed") and until(lambda: net.open() == ["a", "c", "d"]), "another one"); b.players.pop(40); check(net.hears("b is closed and empty", seconds=5), f"as soon as the last one has left ({time.time() - began:.1f} s)")
    check(net.types("drain c", "in a moment") and net.hears("c is closed and empty", seconds=3), "one that nobody is on is done at once")
    check(net.types("drain a", "once its match is over") and net.types("open a", "a is open again"), "a drain can be called off"); a.over = True; time.sleep(2); a.over = False; check(net.on("a") == ["Bob", "Cat", "Dan"] and net.opens("a", "d"), "and then nobody goes at the end of the match")
    proxy.control("main resume b"); check(net.opens("a", "b", "d"), "somebody else opens one"); time.sleep(1); net.restart(); net.ready(); check(net.opens("a", "b", "d"), "which counts, also for the next proxy"); check(net.nobody_lost(), "nobody was lost")


def stuck(proxy, P):
    """A match that does not end, and no room for its people."""
    net = Network(proxy, P, settings={"longestWaitMinutes": .08, "warnText": ""}, a=(8, "zom"), b=(1, "zom"), c=(1, "zom")); a, b, c = net.servers.values()
    c.players[40] = {"id": "1", "name": "Al", "address": "-"}; net.start(Ann="b", Bob="a", Cat="a", Dan="a"); time.sleep(1)
    net.types("restart a", "a restarts once its match is over"); began = time.time(); check(net.hears("3 on a could not be moved: the other servers have no room"), "the admin is told that there is no room"); took = time.time() - began; check(4 < took < 8, f"a match that does not end is only waited for as long as is set ({took:.1f} s)")
    check(not net.hears("about to close", "Bob", .1), "without a text, nobody is warned"); time.sleep(6); check(net.on("a") == ["Bob", "Cat", "Dan"] and not a.quits and net.nobody_lost(), "they stay, and it does not quit"); check(len([t for t in net.told() if "could not be moved" in t]) == 1, "the admin is told once")
    c.players.pop(40); check(until(lambda: len(net.on("c")) == 1, 10), "once there is room for one, one goes"); time.sleep(1); check(not a.quits, "the others still have to"); b.slots = 8; check(until(lambda: a.quits, 10) and a.quits[0][1] == [], "and once there is for all, it quits without anyone on it")
    check(net.hears("a is back and open") and len(net.on("b")) == 3 and net.nobody_lost(), "and comes back")


def restarts(proxy, P):
    """The game quits once it is empty, and the server is opened once it is back."""
    net = Network(proxy, P, a=(8, "dm"), b=(8, "dm"), c=(8, "dm")); a, b, c = net.servers.values(); net.start(Ann="b", Bob="a", Cat="a")
    check(net.types("restart a", "a restarts once its match is over"), "it waits for the match"); time.sleep(1.5); check(not a.quits, "and does not quit before"); check(net.types("drain a", "a is closed, and empty once") and net.types("restart a", "a restarts once"), "a drain can become a restart, and the other way around")
    a.away = 3; a.over = True; check(until(lambda: a.quits) and a.quits[0][1] == [], "it quits once nobody is on it"); a.over = False; check(net.on("c") == ["Bob", "Cat"], "as they have gone elsewhere together"); check(net.types("restart a", "a is restarting already") and net.types("open a", "opens by itself"), "nobody can interfere then")
    check("a" not in net.open() and not a.up, "it is gone"); check(net.hears("a is back and open") and a.up and net.opens("a", "b", "c") and len(a.quits) == 1, "and open once it is back"); a.away = 1.5
    check(net.types("restart c now", "c restarts once everyone has been moved") and net.hears("c is back and open") and c.quits[0][1] == [], "with now, at once"); check(net.nobody_lost() and len(net.on("a") + net.on("b")) == 3, "nobody was lost")
    # What somebody else has closed is theirs to open.
    net.types("drain c", "c is closed"); net.hears("c is closed and empty"); net.types("restart c", "c restarts in a moment"); check(net.hears("c is back and open"), "one that was drained is opened after a restart")
    proxy.listen(); proxy.write("shared/plugins/Stand.json", {"closes": ["c"]}); proxy.wait("reloaded plugin Stand"); net.opens("a", "b"); check(net.types("open c", "was not closed by /drain") and net.types("drain c", "closed already"), "what somebody else has closed")
    net.types("restart c", "c restarts"); check(net.hears("c is back, and closed as before") and len(c.quits) == 3, "can be restarted"); check(net.opens("a", "b"), "but is not opened"); proxy.listen(); c.stop(); proxy.wait("c is down"); check(net.types("restart c", "c is offline"), "one that is down cannot be told to quit")


def fails(proxy, P):
    """Servers that do not quit, or do not come back."""
    net = Network(proxy, P, limits=(4, 9), a=(8, "dm"), b=(8, "dm"), c=(8, "dm"), d=(8, "dm")); a, b, c, d = net.servers.values(); net.start(Ann="d")
    a.obeys = False; net.types("restart a", "a restarts"); check(net.hears("a did not quit, so it goes on as it was", seconds=25) and net.opens("a", "b", "c", "d"), "one that does not quit is opened again")
    b.away = None; net.types("restart b", "b restarts"); check(net.hears("b has not come back yet, and opens once it does", seconds=25), "one that does not come back is named"); check(net.opens("a", "c", "d"), "the others go on"); b.away = 3; b.start(); check(net.hears("b is back and open") and net.opens("a", "b", "c", "d"), "and it is opened whenever it does")
    c.away = None; net.types("restart all", "restarting one after the other: a, b, c, d"); check(net.hears("a did not quit", seconds=30) and net.hears("b is back and open", seconds=30), f"of all, one that does not quit does not hold up the others: {net.told()}")
    check(net.hears("c has not come back yet.*Not restarted because of that: d", seconds=30), "after one that does not come back, the others are left alone"); time.sleep(2); check(not d.quits and net.opens("a", "b", "d"), "and stay open"); a.obeys = d.over = True
    net.types("restart all", "restarting one after the other: a, b, d"); check(net.hears("d is back and open. That was the last one", seconds=30) and d.quits[0][1] == [], "the next time, it is no longer waited for"); check(net.nobody_lost(), "nobody was lost"); c.start(); check(net.opens("a", "b", "c", "d"), "until it is back")


def everything(proxy, P):
    """All of them, one after the other."""
    net = Network(proxy, P, stand={"scaled": ["e"]}, a=(8, "dm"), b=(8, "dm"), c=(8, "dm"), e=(8, "dm")); a, b, c, e = net.servers.values(); net.start(Ann="a", Bob="b", Cat="b"); began = time.time()
    check(net.types("restart e", "Scaler") and net.types("drain e", "Scaler"), "a server of Scaler is left to that"); check(net.types("restart all", "restarting one after the other: a, b, c$"), "as with all"); check(net.types("restart all", "already") or c.quits, "only once at a time")
    check(net.hears("c is back and open"), "the empty one first"); check(not a.quits and not b.quits, "and only that"); check(net.opens("b", "c", "e"), "then the first of the others"); time.sleep(1.5); check(not a.quits and net.on("a") == ["Ann"], "once its match is over")
    a.over = True; check(net.hears("a is back and open"), "a is done"); a.over = False; check(net.on("e") == [], "nobody is sent to a private one"); check(net.opens("a", "c", "e"), "then the last"); b.over = True; check(net.hears("b is back and open. That was the last one"), "and it says so"); b.over = False
    check(c.quits[0][0] < a.quits[0][0] < b.quits[0][0] and [len(s.quits) for s in (a, b, c, e)] == [1, 1, 1, 0] and all(s.quits[0][1] == [] for s in (a, b, c)), "each has quit once, in that order, and empty"); lists = re.findall(r"open: \[(.*?)\]", proxy.said); check(min(len(set(x.split()) - {"e"}) for x in lists[1:]) == 2, f"never more than one was closed ({lists})")
    check(net.nobody_lost() and len(net.on("a") + net.on("b") + net.on("c")) == 3, "nobody was lost")
    # Called off while it waits for a match.
    busy = next(n for n in "abc" if net.on(n)); before = sum(len(s.quits) for s in net.servers.values()); [s.players.update({60 + i: {"id": str(60 + i), "name": f"P{i}", "address": "-"}}) for i, s in enumerate((a, b, c)) if not s.players]; time.sleep(1)
    net.types("restart all", "one after the other: a, b, c"); check(net.opens("b", "c", "e") and net.types("open a", "a is open again, and the other servers are not restarted"), "opening one calls it off"); time.sleep(2.5); check(net.opens("a", "b", "c", "e") and sum(len(s.quits) for s in net.servers.values()) == before, "also for the others")


def last(proxy, P):
    """The network is not left without an open server."""
    net = Network(proxy, P, settings={"longestWaitMinutes": .1}, a=(8, "dm"), b=(3, "dm")); a, b = net.servers.values(); net.start(Ann="a", Bob="a", Cat="a", Dan="a")
    net.types("restart all", "restarting one after the other: a, b"); check(net.hears("b is back and open", seconds=12) and not a.quits, "the one that is empty"); check(net.hears("not restarted, as the other servers have no room for their people: a", seconds=12), "one whose people have no room elsewhere is left out, which is said"); check(net.opens("a", "b") and net.on("a") == ["Ann", "Bob", "Cat", "Dan"], "and not closed for it")
    net.types("drain b", "b is closed"); net.hears("b is closed and empty"); check(net.types("drain a", "a is the last open server") and net.types("restart a", "a is the last open server") and net.opens("a"), "the last one stays open")
    check(net.types("restart all", "restarting one after the other: a$") and net.hears("not restarted, .*: a", seconds=12) and not a.quits and net.open() == ["a"], "also when all are restarted")
    # The other one dies while this one waits for its match, and the network would be without one.
    net.types("open b", "b is open again"); b.slots = 8; time.sleep(1); net.types("restart all", "one after the other: a, b"); check(net.hears("b is back and open") and net.opens("b"), "the last but one is closed"); b.stop(); check(net.opens("a"), "it is opened if the other dies"); time.sleep(1); check(not a.quits, "and does not quit"); b.start(); check(net.opens("b"), "and goes on once that is back")
    a.over = True; check(net.hears("a is back and open. That was the last one"), "to the end"); a.over = False
    net.types("drain a", "a is closed"); net.hears("a is closed and empty"); check(net.types("drain b now", "b is closed, and empty once") and net.opens(), "with now, the admin has their way"); check(net.hears("4 on b could not be moved") and len(net.on("b")) == 4, "though people have nowhere to go")
    net.types("open a", "a is open again"); check(net.hears("b is closed and empty") and len(net.on("a")) == 4 and net.nobody_lost(), "until there is somewhere")


def daily(proxy, P):
    """Every day at a time, which is in a minute here."""
    net = Network(proxy, P, a=(8, "dm"), b=(8, "dm")); a, b = net.servers.values(); now = time.time(); at = time.strftime("%H:%M", time.localtime(now + 60 if now % 60 < 45 else now + 120))
    proxy.write("shared/plugins/Maintenance.json", {"restartAt": at}); net.start(Ann="a"); time.sleep(2); check(not a.quits and not b.quits, "not before"); check(net.hears("restarting one after the other: a, b", seconds=130), "at that time"); check(time.strftime("%H:%M") == at, f"which is {at}")
    net.reload(); check(net.hears("b is back and open", seconds=15), "it goes on, also with a new version of the plugin"); a.over = True; check(net.hears("a is back and open. That was the last one", seconds=15), "to the last one"); a.over = False; net.reload(); time.sleep(3); check(len(a.quits) == len(b.quits) == 1 and net.opens("a", "b"), "once a day")
    state = json.load(open(proxy.path("networks/main/state/plugins/Maintenance.json"))); check(state["next"][:10] == time.strftime("%Y-%m-%d", time.localtime(time.time() + 86400)), f"and then the next day ({state['next']})")
    # The proxy was being updated just then.
    proxy.stop(); state["next"] = time.strftime("%Y-%m-%dT", time.localtime()) + at + ":00"; proxy.write("networks/main/state/plugins/Maintenance.json", state); proxy.start(); net.ready(); check(until(lambda: len(a.quits) + len(b.quits) > 2, 10), "one that was missed by a few minutes is made up for")
    proxy.listen(); proxy.write("shared/plugins/Maintenance.json", {"restartAt": "5 am"}); check(proxy.wait("has to be a time such as 05:00", 10), "what is not a time is named")


def resumes(proxy, P):
    """The proxy restarts, or the plugin is replaced, whatever it is doing."""
    net = Network(proxy, P, a=(8, "dm"), b=(8, "dm"), c=(8, "dm")); a, b, c = net.servers.values(); net.start(Ann="b", Bob="a", Cat="a")
    for what, again in (("the proxy", lambda: (net.restart(), net.ready())), ("the plugin", net.reload)):
        for s in net.servers.values(): s.quits.clear(); s.away = 3; s.obeys = True
        at = "a" if net.on("a") else "c"; s, other = net[at], "c" if at == "a" else "a"; rest = sorted({"b", other}); here = net.on(at)
        net.types(f"restart {at}", f"{at} restarts once"); net.opens(*rest); again(); check(net.opens(*rest) and not s.quits and net.on(at) == here, f"{what} while it waits for the match: it is still closed"); time.sleep(1); s.over = True; check(until(lambda: s.quits, 10) and s.quits[0][1] == [], "and goes on when that is over"); s.over = False
        check(net.hears(f"{at} is back and open") and net.opens("a", "b", "c"), "to the end"); s.quits.clear()
        s.obeys = False; net.types(f"restart {at}", f"{at} restarts"); until(lambda: s.quits); s.obeys = True; again(); check(net.opens(*rest), f"{what} while it quits: it is still closed"); check(net.hears(f"{at} is back and open", seconds=15) and s.quits[-1][1] == [], "and it is told again")
        s.quits.clear(); s.away = None; proxy.listen(); net.types(f"restart {at}", f"{at} restarts"); until(lambda: s.quits); proxy.wait(f"{at} is down"); time.sleep(.7)
        if what == "the proxy": net.restart(); proxy.wait("Ann was already|Ann.* on b", 10)
        else: again()
        time.sleep(1); check(at not in net.open(), f"{what} while it is gone: it is still closed"); s.start(); check(net.hears(f"{at} is back and open", seconds=15) and len(s.quits) == 1, "and opened once it is back")
        net.types(f"drain {at}", f"{at} is closed"); net.hears(f"{at} is closed and empty"); again(); time.sleep(1.5); check(net.opens(*rest), f"{what} while it is drained: it is still closed"); check(net.types(f"open {at}", f"{at} is open again") and net.opens("a", "b", "c"), "until it is opened")
    for s in net.servers.values(): s.quits.clear(); s.away = 3
    net.types("restart all", "one after the other"); check(until(lambda: len(net.open()) == 2), "all are restarted"); net.restart(); end = time.time() + 40
    while not re.search("That was the last one", proxy.said) and time.time() < end:
        for s in net.servers.values(): s.over = True
        time.sleep(.3)
    check("That was the last one" in proxy.said and net.opens("a", "b", "c") and net.nobody_lost(), "and the proxy restarting does not end that"); check(all(s.quits and all(q[1] == [] for q in s.quits) for s in net.servers.values()), "nor did any quit with somebody on it")


for part in PARTS:
    if PART not in (None, part): continue
    print("==", part, flush=True); proxy = Proxy(SOURCE, port(part))
    try: globals()[part](proxy, port(part))
    except Exception: print(proxy.said[-3000:]); raise
    finally: os.environ.get("SHOW") and print(proxy.said); proxy.close()
finish()
