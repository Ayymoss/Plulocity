"""One IW4MAdmin with proxies in several regions, and servers of their own far from those: test_regions.py CASE ...

For what tests/integration/regions/setup made: Europe and America have World at War, Asia CoD4x. Everyone is emulated, and
every delay is there and back, on both hops at once: from the servers to their proxy, and from the proxy to IW4MAdmin.
  play RTT[~JITTER] ...   joins, chat, moves, kick, map change and rescue at that delay
  breaks                  connections lost for some seconds, on either hop, and a region cut off
  restarts                of IW4MAdmin and of a proxy
  bans                    in one region hold in the other
  address                 two regions with a server at the same address
  asia                    the region with another game
  bytes                   what each hop needs
"""
import contextlib, http.cookiejar, json, os, random, re, subprocess, sys, threading, time, urllib.error, urllib.request
here = os.path.dirname(os.path.abspath(__file__)); sys.path[:0] = [here + "/../support"]; HOME = os.path.expanduser("~/call-of-duty/plulocity/stacks")
import link
from bot_player import Bot, Crowd, ask, blob

WEB, failures, results = "http://127.0.0.1:1651", [], []
def check(ok, what): print(time.strftime("%T"), "PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what); return ok
def sh(*a, **k): return subprocess.run(a, capture_output=True, text=True, **k)
def net(*a): r = sh(f"{here}/net", *map(str, a)); assert not r.returncode, r.stderr


class Region:
    def __init__(self, name, folder, prefix, offset, subnet):
        self.name, self.folder, self.prefix, self.offset, self.subnet = name, f"{HOME}/{folder}", prefix, offset, subnet; self.public = ("127.0.0.1", 28950 + offset); self.agent = {"alpha": 28971 + offset, "bravo": 28972 + offset, "charlie": 28975 + offset}
        with self.keys(): self.key = link.Key()
        self.tool = link.Tool((f"{subnet}.1", 28952 + offset), "main", key=self.key, comes_back=True)
    @contextlib.contextmanager
    def keys(self): os.environ["PLULOCITY_KEYS"] = self.folder + "/keys"; yield
    def ask(self, server, *a, **k):
        with self.keys(): return ask(self.agent[server], *a, **k)
    def join(self, name, server="alpha", number=None):
        """Comes from an address of their own, as people do."""
        source = f"127.0.{random.randrange(1, 250)}.{random.randrange(2, 250)}"; q = number or random.randrange(1000, 30000); ok, said, _ = self.ask(server, "import", payload=blob(q, 7, f"{self.subnet}.1", name=name)); assert ok, said
        b = Bot(name, q, self.public, server_id=7, source=source); b.region, b.source = self, source; crowd.add(b); return b
    def docker(self, command, what, *more): return sh("docker", command, *more, f"{self.prefix}-{what}")
    def distance(self, rtt, jitter=0, admin=True):
        for s in ("alpha", "bravo", "charlie"): net(f"{self.prefix}-{s}", "eth0", *(("delay", rtt, jitter) if rtt else ("clear",)))
        if admin: self.to_admin(*(("delay", rtt, jitter) if rtt else ("clear",)))
    def to_admin(self, *what): net("plureg-iw4m", self.subnet, *what)
    def log(self, since, pattern): r = self.docker("logs", "proxy", "--since", since); return re.findall(pattern, r.stdout + r.stderr)


eu, us = Region("Europe", "test1", "plutest1", 100, "172.16.241"), Region("America", "test2", "plutest2", 200, "172.16.242"); crowd = Crowd()
def stamp(): return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())

# ---- IW4MAdmin ----

browser = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar())); PASSWORD = f"Test-{random.randrange(10**8)}"
def api(path, body=None):
    request = urllib.request.Request(WEB + path, data=None if body is None else json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    try:
        with browser.open(request, timeout=20) as r: d = r.read(); return json.loads(d) if d[:1] in b"[{" and d else d.decode("utf-8", "replace")
    except urllib.error.HTTPError as e: return f"HTTP {e.code} {e.read()[:120]}"
def servers(): return {s["id"]: s for s in api("/api/server")}
def ident(region, server): return region.tool.states[server]["address"]
def on(region): s = servers(); return [sorted(p["name"] for p in s[ident(region, n)]["players"]) if ident(region, n) in s else None for n in ("alpha", "bravo", "charlie")]
def console(command, region, server="alpha"): began = time.time(); r = api("/api/console/execute", {"serverId": ident(region, server), "command": command}); return json.dumps(r), time.time() - began
def until(seconds, what):
    """Everyone plays on meanwhile. Returns how long it took, or None."""
    began = time.time(); box = [None]; stop = threading.Event()
    def look():
        while not stop.is_set():
            try:
                if what(): box[0] = time.time() - began; return
            except (OSError, KeyError, TypeError, ValueError, StopIteration, IndexError): pass
            time.sleep(.05)
    t = threading.Thread(target=look); t.start(); crowd.run(seconds, lambda: box[0] is not None); stop.set(); t.join(); return box[0]
def heard(b, mark, text): return any(text in c for n, c in list(b.commands.items()) if n > mark)
def admin_log(): return sh("docker", "exec", "plureg-iw4m", "sh", "-c", "cat Log/*").stdout.split("\n")
def ok(took, limit): return took is not None and took < limit
def s(took): return "never" if took is None else f"{took:.2f} s"


def owner():
    """Someone who may do everything, on the web page too."""
    a = eu.join("Owner", number=777);  # always the same, as only the first one can become it
    check(until(12, lambda: a.feed is not None and "Owner" in on(eu)[0]), "the first player is there"); crowd.run(2)
    for text in ("!owner", f"!setpassword {PASSWORD}"): a.say_command(f"say {text}"); crowd.run(3)
    number = next(p["clientId"] for p in servers()[ident(eu, "alpha")]["players"] if p["name"] == "Owner"); api(f"/api/client/{number}/login", {"password": PASSWORD}); r, _ = console("!list", eu); check("Owner" in r, f"logged in {r[:100]}") or sys.exit("nothing else can work without that"); return a


def everyone_out():
    for b in list(crowd.bots):
        for server in b.region.agent:
            try: b.region.ask(server, "release", str(b.qport))
            except OSError: pass
        crowd.selector.unregister(b.sock); crowd.bots.remove(b); b.sock.close()
    until(15, lambda: on(eu) == [[], [], []] and on(us) == [[], [], []])


def play(*distances):
    for text in distances:
        rtt, jitter = (int(x) for x in (text + "~0").split("~")[:2]); print(f"---- {rtt} ms there and back, give or take {jitter}, on both hops", flush=True); row = [text]
        for r in (eu, us): r.distance(rtt, jitter)
        crowd.run(8) if crowd.bots else time.sleep(8); slow = rtt / 1000
        people = {r: [r.join(f"{r.name[:2]}{i}") for i in range(2)] for r in (eu, us)}; everyone = sum(people.values(), []); names = lambda r: sorted(b.name for b in people[r])
        took = until(20, lambda: all(on(r)[0] == names(r) for r in people)); check(ok(took, 6 + 8 * slow), f"{text}: joins on both networks are known after {s(took)}"); check(until(15, lambda: all(b.feed is not None for b in everyone)) is not None, f"{text}: all four play"); crowd.run(3)
        answers = []
        for b in everyone: mark = b.reliable; b.say_command("say !whoami"); answers.append(until(10, lambda: heard(b, mark, b.name.encode() + b""))); crowd.run(1)
        check(all(ok(t, 1.5 + 5 * slow) for t in answers), f"{text}: chat commands are answered after {', '.join(map(s, answers))}"); row.append(max((t or 99) for t in answers))
        for r in people: said, took = console("!rcon status", r); check(names(r)[0] in said and took < 2 + 6 * slow, f"{text}: a console command on {r.name}: {took:.2f} s"); row.append(took)
        began = stamp(); time.sleep(1)
        for b in everyone: b.say_command("server bravo")
        took = until(25, lambda: all(on(r) == [[], names(r), []] for r in people) and all(b.map and b.feed is not None for b in everyone)); held = [int(x) for r in people for x in r.log(began, r"switched alpha -> bravo, held for (\d+) ms")]
        check(took is not None and len(held) == 4, f"{text}: all moved, which IW4MAdmin sees after {s(took)}; the client stood still for {held} ms"); row.append(max(held, default=None))
        said, took = console(f"!moveplayer {names(us)[0]} alpha", us, "bravo"); seen = until(20, lambda: on(us) == [[names(us)[0]], [names(us)[1]], []]); check(seen is not None, f"{text}: IW4MAdmin moves someone: {took:.2f} s, seen after {s(seen)} {said[:90]}")
        said, took = console(f"!kick {names(eu)[1]} being a test", eu, "bravo"); gone = people[eu][1]; seen = until(10, lambda: on(eu)[1] == names(eu)[:1] and gone.dead); check(seen is not None, f"{text}: a kick: {took:.2f} s, gone after {s(seen)}"); crowd.selector.unregister(gone.sock); crowd.bots.remove(gone); people[eu].remove(gone)
        stays = people[eu][0]; before = stays.maps; was = servers()[ident(eu, "bravo")]["map"]; console("!rcon map mp_dome", eu, "bravo"); seen = until(40, lambda: servers()[ident(eu, "bravo")]["map"] != was and stays.maps > before and on(eu)[1] == names(eu)); check(seen is not None and not stays.dead, f"{text}: a map change with someone on it: seen after {s(seen)}, still there: {on(eu)} {stays.dead}"); console("!rcon map mp_airfield", eu, "bravo"); until(40, lambda: "irfield" in servers()[ident(eu, "bravo")]["map"]); crowd.run(6)
        victim, there = people[us][1], [b.name for b in people[us]]; crowd.run(4); before = victim.maps; us.docker("kill", "bravo"); told = until(25, lambda: victim.maps > before and victim.feed is not None); seen = until(20, lambda: (x := on(us))[1] == [] and sorted(x[0] + x[2]) == sorted(there)); check(told is not None and seen is not None, f"{text}: a server dies: playing on another after {s(told)}, seen after {s(None if seen is None or told is None else told + seen)} {on(us)}"); row.append(told)
        check(on(eu)[1] == names(eu) and not stays.dead, f"{text}: the other region does not notice"); t = threading.Thread(target=lambda: sh("./start-server", "bravo", cwd=us.folder, stdin=subprocess.DEVNULL)); t.start(); check(until(90, lambda: us.tool.states["bravo"]["online"]) is not None, f"{text}: it comes back"); t.join(); everyone_out(); results.append(row)


def breaks():
    for r in (eu, us): r.distance(100)
    crowd.run(5); a, b = eu.join("Anna"), us.join("Uma"); check(until(20, lambda: on(eu)[0] == ["Anna"] and on(us)[0] == ["Uma"] and a.feed is not None and b.feed is not None) is not None, "one in each region, at 100 ms"); crowd.run(6)
    def cut(seconds, region, admin):
        """Someone talks all along, in both regions. Returns what arrived where, and who seemed to move or leave."""
        since = len(eu.tool.events), len(us.tool.events); maps = a.maps, b.maps; words = []; gaps = {}
        (region.to_admin("cut") if admin else [net(f"{region.prefix}-{x}", "eth0", "cut") for x in region.agent]); end = time.time() + seconds; n = 0; b.longest_gap = 0
        while time.time() < end: crowd.run(1); n += 1; words.append(f"w{random.randrange(10**9)}"); [x.say_command(f"say {words[-1]}") for x in (a, b)]
        region.distance(100); crowd.run(12 + min(seconds, 20)); lines = [m[1] for l in admin_log() for m in [re.search(r"(w\d{5,9})", l)] if m]
        with_ = database("select a.Name, m.Message from EFClientMessages m join EFClients c on c.ClientId = m.ClientId join EFAlias a on a.AliasId = c.CurrentAliasId"); got = {who: [w for w in words if (who, w) in with_ and sum(x == (who, w) for x in with_) == 1] for who in ("Anna", "Uma")}
        game = sh("sudo", "sh", "-c", f"cat {eu.folder}/alpha/runtime/plutonium/storage/t4/main/games_mp.log").stdout; words_a = [w for w in words if w in game]  # the game leaves out who chats too fast
        return a.maps - maps[0], b.maps - maps[1], len(words), {"Anna": len(got["Anna"]) + len(words) - len(words_a), "Uma": len(got["Uma"])}, b.longest_gap
    for seconds in (3, 6):
        moved, other, said, got, gap = cut(seconds, eu, False); check(moved == 0 and other == 0 and on(eu)[0] == ["Anna"] and eu.tool.states["alpha"]["online"], f"{seconds} s without the servers in Europe: nobody is moved ({moved}, {other}), {on(eu)}"); check(got["Uma"] == said and got["Anna"] == said, f"and all {said} lines of both arrive once {got}"); check(gap < 1, f"America notices nothing: {gap:.2f} s")
    for seconds in (3, 25):
        since = len(admin_log()); moved, other, said, got, gap = cut(seconds, eu, True); new = [l for l in admin_log()[since:] if "Anna" in l and re.search("joining the game|leaving the game", l)]
        check(got["Uma"] == said and got["Anna"] == said, f"{seconds} s between Europe's proxy and IW4MAdmin: all {said} lines of both arrive once {got}"); check(not new and moved == 0, f"and nobody seems to come or go {new[:2]}")
    # One server alone, for longer than the proxy waits.
    maps = a.maps; net(f"{eu.prefix}-alpha", "eth0", "cut"); took = until(25, lambda: a.maps > maps and a.feed is not None and on(eu)[0] != ["Anna"] and "Anna" in sum(on(eu), [])); check(took is not None and took > 10, f"a server that stays away: its player is on another after {s(took)} {on(eu)}")
    net(f"{eu.prefix}-alpha", "eth0", "delay", 100); back = until(20, lambda: eu.tool.states["alpha"]["online"] and not eu.tool.states["alpha"]["players"]); crowd.run(4); check(back is not None and sum(on(eu), []) == ["Anna"], f"and when it is back after {s(back)}, they are on one server only {on(eu)}")
    a.say_command("server alpha"); check(until(20, lambda: on(eu)[0] == ["Anna"] and a.feed is not None) is not None, "to which they can go back"); crowd.run(4)
    # The whole region.
    net("plureg-iw4m", eu.subnet, "cut"); began = time.time(); crowd.run(16); mark = b.reliable; b.say_command("say !whoami"); took = until(10, lambda: heard(b, mark, b"Uma")); check(ok(took, 3), f"with Europe cut off, America's chat commands are answered after {s(took)}")
    said, took = console("!rcon status", us); check("Uma" in said and took < 3, f"and the console works there: {took:.2f} s"); said, took = console("!rcon status", eu); check("Anna" not in said and took < 45, f"Europe's says that it is not reachable: {took:.1f} s {said[:160]}")
    eu.distance(100); back = until(30, lambda: "Anna" in console("!rcon status", eu)[0]); check(back is not None, f"Europe is back {s(back)} after the connection is, having been away {time.time() - began:.0f} s"); mark = a.reliable; a.say_command("say !whoami"); check(ok(until(10, lambda: heard(a, mark, b"Anna")), 4), "with its chat commands")
    everyone_out()


def database(query):
    import sqlite3
    sh("docker", "exec", "plureg-iw4m", "sh", "-c", "rm -rf /tmp/copy; mkdir /tmp/copy; cp Database/Database.db* /tmp/copy/"); sh("rm", "-rf", "/tmp/plureg-db"); sh("docker", "cp", "-q", "plureg-iw4m:/tmp/copy", "/tmp/plureg-db")
    with sqlite3.connect("/tmp/plureg-db/Database.db") as c: return c.execute(query).fetchall()


def restarts():
    for r in (eu, us): r.distance(100)
    crowd.run(5); a, b = eu.join("Anna"), us.join("Uma"); check(until(20, lambda: on(eu)[0] == ["Anna"] and on(us)[0] == ["Uma"]) is not None, "one in each region, at 100 ms"); crowd.run(6)
    for r, x, y, other in ((eu, a, b, us), (us, b, a, eu)):
        maps = x.maps; away = threading.Thread(target=r.docker, args=("restart", "proxy", "-t", "5")); away.start(); mark = y.reliable; crowd.run(1); y.say_command("say !whoami"); took = until(10, lambda: heard(y, mark, y.name.encode())); check(ok(took, 3), f"{r.name}'s proxy restarts: {other.name} answers after {s(took)}"); away.join()
        back = until(30, lambda: x.name in console("!rcon status", r)[0]); crowd.run(2); mark = x.reliable; x.say_command("say !whoami"); check(back is not None and ok(until(10, lambda: heard(x, mark, x.name.encode())), 4) and x.maps == maps, f"and it is back after {s(back)}, with its player still in the game")
    seen = len(admin_log()); t = threading.Thread(target=lambda: (sh("docker", "stop", "-t", "15", "plureg-iw4m"), time.sleep(5), sh("docker", "start", "plureg-iw4m"))); t.start(); words = []
    while t.is_alive(): crowd.run(1); words.append(f"w{random.randrange(10**9)}"); [x.say_command(f"say {words[-1]}") for x in (a, b)]
    for r in (eu, us): r.to_admin("delay", 100)
    back = until(90, lambda: on(eu)[0] == ["Anna"] and on(us)[0] == ["Uma"]); check(back is not None, f"IW4MAdmin restarts: both regions are back after {s(back)}"); crowd.run(12); all_ = database("select m.Message from EFClientMessages m"); n = [sum(x == (w,) for x in all_) for w in words]; check(n == [2] * len(words), f"nothing said meanwhile is lost, or there twice: {n}")
    api(f"/api/client/{OWNER}/login", {"password": PASSWORD}); check("Anna" in console("!list", eu)[0], "and it can be used again"); everyone_out()


def bans():
    for r in (eu, us): r.distance(100)
    crowd.run(5); dan = eu.join("Dan"); check(until(20, lambda: on(eu)[0] == ["Dan"]) is not None and until(15, lambda: dan.feed is not None) is not None, "someone in Europe"); crowd.run(4)
    said, took = console("!ban Dan being a test", eu); check(until(10, lambda: dan.dead) is not None, f"is banned there: {took:.2f} s {said[:120]}"); crowd.selector.unregister(dan.sock); crowd.bots.remove(dan); crowd.run(4)
    again = us.join("Dan", number=dan.qport); has = lambda b: re.search(rf" {b.qport} .*{b.name}", us.ask("alpha", "roster")[2].decode()); came = until(5, lambda: has(again)); took = until(25, lambda: not has(again)); crowd.run(8); check(took is not None and not has(again), f"and cannot play in America either: the server has sent them away after {s(took)}, the client says: {again.dead}, {again.maps} maps"); crowd.selector.unregister(again.sock); crowd.bots.remove(again)
    other = us.join("Eve"); check(until(20, lambda: on(us)[0] == ["Eve"]) is not None, "others can"); crowd.run(6); check(not other.dead, f"and stay {other.dead}"); r, _ = console(f"!unban @{database('select ClientId from EFClients where NetworkId = %d' % (10_000_000 + dan.qport))[0][0]} enough", us); crowd.run(3); third = us.join("Dan", number=dan.qport); crowd.run(10); check(not third.dead and "Dan" in on(us)[0], f"an unban in America holds as well {r[:100]} {third.dead}"); everyone_out()


def address():
    path = f"{us.folder}/config/networks/main/network.json"; original = sh("sudo", "cat", path).stdout; config = json.loads(original); own = config["servers"]["alpha"]; stolen = json.loads(sh("sudo", "cat", f"{eu.folder}/config/networks/main/network.json").stdout)["servers"]["alpha"]["game"]
    def write(value): config["servers"]["alpha"] = value; sh("sudo", "tee", path, input=json.dumps(config, indent=2)); us.docker("restart", "proxy", "-t", "3")
    def restart(): sh("docker", "restart", "-t", "15", "plureg-iw4m"); [r.to_admin("delay", 100) for r in (eu, us)]
    write({"game": stolen, "agent": own["agent"]}); restart(); took = until(90, lambda: len(servers()) == 5 + 2); log = [l for l in admin_log() if "is not monitored" in l]; crowd.run(3); listed = sorted(servers()); check(took is not None and listed.count(stolen) == 1, f"two servers at {stolen}: one is left out {listed}"); check(any("alpha" in l and "America" in l and "outside" in l for l in log), f"and it says so {log[-1:]}")
    a = eu.join("Anna"); check(until(20, lambda: "Anna" in [p["name"] for p in servers()[stolen]["players"]]) is not None, "that is Europe's, which is first in the settings"); write(own); check(until(60, lambda: own["game"] in servers()) is not None, "with another address in America's network.json it is there, without a restart of IW4MAdmin"); sh("sudo", "tee", path, input=original); everyone_out()


def asia():
    """Another game beside the others, at 100 ms."""
    folder = f"{HOME}/cod4"; os.environ["PLULOCITY_KEYS"] = folder + "/keys"; sys.path.insert(0, here + "/../cod4x"); import player as t
    for x in ("alpha", "bravo"): net(f"plucod4-{x}", "eth0", "delay", 100)
    net("plureg-iw4m", "172.16.253", "delay", 100); eu.distance(100); anna = eu.join("Anna"); os.environ["PLULOCITY_KEYS"] = folder + "/keys"; q = random.choice(t.HIGH); print("  ", t.ask(30271, "import", payload=t.blob(q, 7, "Asha"))[:2]); p = t.Player(q, 30250, 7); end = [False]
    def live():
        while not end[0]: p.tick(); p.read(); time.sleep(.02)
    def load(server):
        """What a client does once it has the map."""
        crowd.run(12, lambda: p.states > p.seen); p.seen = p.states; p.server_id = t.ident(server); p.synchronise(t.me(server, q)); crowd.run(1)
        for _ in range(2): p.server_id ^= 8; crowd.run(.6)
        crowd.run(2); return t.me(server, q)["state"] == "5"
    p.seen = 0; threading.Thread(target=live, daemon=True).start(); there = lambda n: [x["name"] for x in servers()[f"172.16.253.1{n}:28960"]["players"]]; run = lambda command: json.dumps(api("/api/console/execute", {"serverId": "172.16.253.11:28960", "command": command}))
    check(until(20, lambda: there(1) == ["Asha"] and on(eu)[0] == ["Anna"]) is not None, f"a player in each game, each on their own network {there(1)} {on(eu)}"); check(load(t.ALPHA), "it plays"); check("Asha" in run("!rcon status") and "Anna" not in run("!list"), "the console works for it"); a = run("!moveplayer Asha bravo"); check(until(20, lambda: there(2) == ["Asha"]) is not None and load(t.BRAVO), f"so does a move {a[:90]}")
    b = json.dumps(api("/api/console/execute", {"serverId": "172.16.253.12:28960", "command": "!ban Asha test"})); check(until(10, lambda: there(2) == []) is not None, f"and a ban {b[:90]}"); same = eu.join("Asha", number=777 if q == 777 else random.randrange(1000, 30000)); check(until(20, lambda: "Asha" in on(eu)[0]) is not None and not same.dead, "which is only for that game"); end[0] = True
    for x in ("alpha", "bravo"): net(f"plucod4-{x}", "eth0", "clear")
    net("plureg-iw4m", "172.16.253", "clear"); everyone_out()


def bytes_():
    for r in (eu, us): r.distance(0)
    people = [eu.join(f"P{i}", "charlie") for i in range(eu.tool.states["charlie"]["free"] if "free" in eu.tool.states["charlie"] else 18)]; until(30, lambda: all(p.feed is not None for p in people)); crowd.run(20)
    def seen(container, port):
        """What went over the connections with that port, both ways: (sent, received) by this container."""
        pid = sh("docker", "inspect", "-f", "{{.State.Pid}}", container).stdout.strip(); r = sh("sudo", "nsenter", "-t", pid, "-n", "ss", "-tinH", f"( sport = :{port} or dport = :{port} )").stdout; return [sum(map(int, re.findall(what + r":(\d+)", r))) for what in ("bytes_sent", "bytes_received")]
    def game(): pid = sh("docker", "inspect", "-f", "{{.State.Pid}}", f"{eu.prefix}-charlie").stdout.strip(); rows = sh("sudo", "cat", f"/proc/{pid}/net/dev").stdout.split("\n"); v = next(l for l in rows if "eth0" in l).split(); return int(v[9]), int(v[1])
    spots = {"server to proxy": lambda: seen(f"{eu.prefix}-charlie", eu.agent["charlie"]), "IW4MAdmin": lambda: seen("plureg-iw4m", 28952 + eu.offset), "all of the server": game}; before = {k: f() for k, f in spots.items()}; began = time.time(); talk = 0
    while time.time() < began + 60: crowd.run(3); random.choice(people).say_command("say hello there"); talk += 1
    took = time.time() - began; print(f"{len(people)} players, {talk} lines of chat, {took:.0f} s")
    for k, f in spots.items(): now = f(); print(f"   {k}: {(now[0] - before[k][0]) / took / 1024:.1f} KB/s out of it, {(now[1] - before[k][1]) / took / 1024:.1f} KB/s into it")
    everyone_out()


if __name__ == "__main__":
    cases = {"play": play, "breaks": breaks, "restarts": restarts, "bans": bans, "address": address, "asia": asia, "bytes": bytes_}; which, args = sys.argv[1], sys.argv[2:]
    until(20, lambda: len(eu.tool.states) == 3 and len(us.tool.states) == 3); [r.distance(0) for r in (eu, us)]; everyone_out()
    for r in (eu, us): [r.tool.exec(x, "scr_dm_timelimit 0") for x in r.agent]  # no map changes in between
    if which == "address": address()
    else:
        first = owner(); OWNER = next(p["clientId"] for p in servers()[ident(eu, "alpha")]["players"] if p["name"] == "Owner"); everyone_out(); cases[which](*args)
    for r in (eu, us): r.distance(0)
    for row in results: print("  ", *[f"{x:.2f}" if isinstance(x, float) else x for x in row], sep="\t")
    print("PASS" if not failures else f"FAIL {len(failures)}")
