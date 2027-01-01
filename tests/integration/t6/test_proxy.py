"""Black Ops II through the proxy, multiplayer or with ZOMBIES=1 zombies, or Modern Warfare 3 by iw5/run.py: joining, /server, impostors, restarts, a server dying, scripts, chat and admin tools.

Emulated players. Run in the stack's folder with its .env loaded and tests/integration/support on PYTHONPATH. Needs
ApiProbe in the proxy and api_probe.gsc in the scripts of both servers. Also checks IW4MAdmin if it runs, which it must
have done for a few minutes: it shows nobody just after it starts.
"""
import json, os, random, re, socket, struct, subprocess, time, urllib.request
import player as t
from player import ask
from link import Tool, one, pack, unpack, text as link_text

ALPHA, BRAVO, PROXY, VIEW, PASSWORD = t.ALPHA, t.BRAVO, ("127.0.0.1", t.O + 29850), (t.GATEWAY, t.O + 29852), os.environ["RCON_PASSWORD"]
MAPS, STACK = t.MAPS, t.STACK; OOB = b"\xff" * 4; failures = []
began = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what)
def docker(*command): return subprocess.run(["docker", *command], capture_output=True)


def events(kind):
    r = docker("logs", "--since", began, f"{STACK}-proxy"); return re.findall(rf"EVENT {kind} (.*)", (r.stdout + r.stderr).decode("utf-8", "replace"))


def query(data, address=PROXY, wait=1.0):
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.settimeout(wait); s.sendto(OOB + data, address); out = b""
        try:
            while True: out += s.recv(8192)
        except TimeoutError: return out


def rcon(address, command, password=PASSWORD): return query(f"rcon {password} {command}".encode(), address).replace(OOB + b"print\n", b"").decode("latin-1")


def up(server):
    try: return ask(server[1], "status")[0]
    except (OSError, ValueError): return False


def wait_for_servers():
    """The last test may have restarted one. In zombies, a server that people left starts its next game some 22 seconds later, and answers nobody while it loads."""
    if getattr(t, "ZOMBIES", False): time.sleep(30)
    end = time.time() + 60
    while time.time() < end and not (up(ALPHA) and up(BRAVO)): time.sleep(1)


class Crowd(list):
    def run(self, seconds, until=lambda: False):
        end = time.time() + seconds
        while time.time() < end and not until():
            for p in self: p.tick(); p.read()
            time.sleep(.02)

    def join(self, name, server=ALPHA, emulated=True):
        # Half of all real players have a number that only fits as a negative one, or in CoD4x a large one.
        q = random.choice(range(1000, 30000) if len(self) % 2 else getattr(t, "HIGH", range(-30000, -1000))); ok, text, _ = ask(server[1], "import", payload=t.blob(q, 7, name, emulated=emulated))
        p = t.Player(q, PROXY[1], 7); p.seen, p.name = 0, name; self.append(p); return p

    def freeze(self, seconds):
        """A real client stops dead once told to load a map: not a packet until it has."""
        end = time.time() + 5
        while time.time() < end and not all(any(b"loadingnewmap" in l for l in p.log) for p in self):
            for p in self:
                p.read()
                if not any(b"loadingnewmap" in l for l in p.log): p.tick()
            time.sleep(.005)
        time.sleep(seconds)

    def playing(self, server): return all((m := t.me(server, p.qport)) and m["state"] == "5" for p in self)

    def settle(self, server, who=None):
        """Loads the map as a client does, again if it restarts meanwhile, as in zombies once a server is empty. True if all are playing there."""
        for attempt in range(5):
            if self.load(server, who or list(self)): return True
            if not any(t.me(server, p.qport) for p in who or self):
                self.run(3)  # a server that is loading its next game does not say who is on
                if not any(t.me(server, p.qport) for p in who or self): return False  # moved elsewhere meanwhile
            print("   not yet, try", attempt + 1, [(t.me(server, p.qport), p.states, p.log[-1:]) for p in who or self])
        return False

    def load(self, server, who):
        self.run(15, lambda: all(p.states > p.seen for p in who)); loaded = all(p.states > p.seen for p in who)
        # Black Ops II's messages cannot be read here, and a large one is not always the map. In state 3 the
        # server has yet to send it, which it does to whoever names another.
        without = [p for p in who if (engine := t.me(server, p.qport)) and engine["state"] == "3"]
        for p in without: p.seen = p.states; p.server_id = t.ident(server) ^ 0x10
        if without: self.run(2); return False
        try: ident = t.ident(server)
        except TypeError: self.run(3); return False  # loading its next game
        for p in who: p.seen = p.states; p.server_id = ident; p.synchronise(t.me(server, p.qport))
        self.run(1)
        for _ in range(2):
            for p in who: p.server_id ^= 8
            self.run(.6)
        self.run(1.5); return loaded and all((m := t.me(server, p.qport)) and m["state"] == "5" for p in who)

    def type(self, p, text, times=5):
        p.type(text, times)
        if times > 1: self.run(.6)

    def told(self, map_name, who=None): return lambda: all(any(b"loadingnewmap\n" + map_name.encode() == x for x in p.log) for p in who or self)


def last_words(server):
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s: s.sendto(OOB + f"rcon {PASSWORD} say famous last words".encode(), t.game_address(server))


def old_copy(crowd):
    """A rescue from a copy that is older than the last thing the server said, and with nobody else on. Messages are scrambled
    with the last text both sides have, so the next server has to come up with a new one, or it can never read what they send."""
    p = crowd.join("Lone"); there = crowd.settle(ALPHA, [p]); crowd.run(4); ok, _, copy = ask(ALPHA[1], "export", str(p.qport))
    last_words(ALPHA); crowd.run(1); heard = any(b"famous last words" in c for c in p.commands.values()); p.seen = p.states
    taken, _, _ = ask(BRAVO[1], "import", t.progress(p), copy); p.sock.close(); p.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); p.sock.connect(t.game_address(BRAVO)); p.sock.setblocking(False)
    crowd.run(15, lambda: p.states > p.seen); p.server_id = t.ident(BRAVO); crowd.run(1); p.type("say can you read this", 1); crowd.run(8, lambda: p.server_ack == max(p.sent))
    check(there and ok and heard and taken and p.server_ack == max(p.sent), f"rescued from an old copy: the next server can read them ({there}, {ok}, {heard}, {taken}, {p.server_ack} of {max(p.sent)})")
    # The proxy knows nothing of someone who is on a server directly.
    p.seen = 0; crowd.load(BRAVO, [p]); p.type("server alpha", 1); crowd.run(3, lambda: any(b"does not know who you are" in c for c in p.commands.values()))
    check(any(b"does not know who you are" in c for c in p.commands.values()), "someone the proxy does not know is told so, rather than ignored"); crowd.remove(p)
    for server in (ALPHA, BRAVO): ask(server[1], "release", str(p.qport))


def first_mention(tool, server, name):
    """Where in what the tool heard the log first speaks of someone."""
    return next((i for i, e in enumerate(tool.events) if e.type == "log" and e.server == server and name.encode() in one(e.fields, 1, b"")), 1 << 30)


def check_commands(crowd, tool, a, b, port):
    """What an admin tool can do with a server, without RCON."""
    crowd.run(1); joined = [i for i, e in enumerate(tool.events) if e.type == "player.joined"]; check(len(joined) == 2 and joined[0] < first_mention(tool, "alpha", "Tool0"), "joins come at once, and before the log speaks of them")
    check(tool.wait(lambda: tool.who("Tool1") and tool.who("Tool1")[1]["address"] == f"127.0.0.1:{port}"), f"with their real address {tool.who('Tool1')}")
    line = next((l for l in tool.lines("alpha") if re.search(rf"{getattr(t, 'CHAT_LINE', 'say')};.*;Tool1;.?hello everyone", l)), ""); check(line and line == line.rstrip("\r\n"), f"chat comes as the game logs it {line!r}")
    said = tool.exec("alpha", "status"); check(said[0] == 0 and b"Tool0" in said[2] and f"127.0.0.1:{port}".encode() in said[2], f"a console command answers what it prints {said[0]} {said[1]} {len(said[2])}")
    own = rcon(t.game_address(ALPHA), "status"); words = lambda text: [l.split()[:1] + l.split()[4:5] for l in text.splitlines() if "Tool" in l]; check(words(own) == words(said[2].decode("latin-1")), f"the same as over RCON {words(own)}"); time.sleep(.6)
    check(tool.command("alpha", "dvar.set", pack((1, "plulocity_test"), (2, "two words")))[0] == 0 and tool.command("alpha", "dvar.get", pack((1, "plulocity_test")))[2] == b"two words", "a variable can be set and read")
    check(tool.command("alpha", "dvar.set", pack((1, "x"), (2, 'a"; quit; "')))[0] == 1, "but not to something that ends the quotes")
    said = [tool.command("alpha", "dvar.set", pack((1, "plulocity_test"), (2, v)))[0] for v in ('a\\"; quit; \\"', "a\nquit", "a\\", "one;two \x1dthree\x1efour\x1f")]; crowd.run(.5); got = tool.command("alpha", "dvar.get", pack((1, "plulocity_test")))[2]
    check(said == [1, 1, 1, 0] and got == b"one;two \x1dthree\x1efour\x1f", f"nor in other ways, but separators and semicolons can be in it {said} {got}")
    many = [tool.exec("alpha", f"set plulocity_{i} {i}") for i in range(20)]; check(all(m[0] == 0 for m in many), "many in a row")
    p = tool.who("Tool0")[1]["connection"]; told = lambda: [int(t.me(ALPHA, player.qport)["rel"]) for player in (a, b)]; before = told()
    said = [tool.command("alpha", "tell", pack((1, p), (2, f"a word in private {i}")))[:2] for i in range(20)]; check(all(r[0] == 0 for r in said), f"someone can be told something {[r for r in said if r[0]][:2]}"); crowd.run(1); now = told(); check(now[0] - before[0] >= now[1] - before[1] + 15 and now[1] - before[1] < 10, f"and only they hear it {before} {now}")
    said = tool.command("alpha", "player.settings", pack((1, p))); got = unpack(said[2]); own = {link_text(unpack(x), 1): link_text(unpack(x), 2) for x in got.get(2, [])}
    check(said[0] == 0 and got[1] == [p] and (own.get("snaps") == "20" and int(own["rate"]) > 0 if getattr(t, "TELLS_SETTINGS", True) else not own), f"how their game is set up {said[:2]} {own}"); check(not {"name", "qport", "xuid", "challenge", "ip", "xnaddr", "password"} & {k.lower() for k in own}, "without who they are, where, or anything secret")
    check(tool.command("alpha", "player.settings", pack((1, p + 12345)))[0] == 1, "nor of someone who is not there")
    check(tool.command("alpha", "say", pack((1, "a word to all")))[0] == 0, "or everyone"); crowd.run(1); check(told()[1] > now[1], "who hear it")
    check(tool.command("alpha", "tell", pack((1, p + 12345), (2, "nobody")))[0] == 1 and tool.command("charlie", "say", pack((1, "x")))[0] == 1 and tool.command("alpha", "agent.copy", pack((1, str(a.qport))))[0] == 1, "nothing is done to people or servers that are not there, or with what is the proxy's")
    watcher = Tool(VIEW, "main", role="read"); check(watcher.wait(lambda: watcher.states) and watcher.command("alpha", "exec", pack((1, "quit")))[0] == 1, "one that may only watch cannot do anything"); watcher.leave()
    try: Tool(VIEW, "main", secret="x" * 32); check(False, "nobody gets in with another secret")
    except (OSError, IndexError): check(True, "nobody gets in with another secret")


def main():
    wait_for_servers(); crowd = Crowd(); info = query(b"getinfo x"); check(b"infoResponse" in info and b"\0" not in info.rstrip(b"\0"), "server browsers get an answer they can read to the end"); check(not query(b"rcon x status"), "remote control is closed to the public")
    if getattr(t, "COUNTS", True): check(all(b"\\sv_maxclients\\" in query(b"getstatus\n", t.game_address(s)) for s in (ALPHA, BRAVO)), "the servers tell the proxy how many are on")
    if hasattr(t, "progress"): old_copy(crowd)
    tool = Tool(VIEW, "main", comes_back=True); check(tool.wait(lambda: {"alpha", "bravo"} <= set(tool.states)), "an admin tool gets the state of every server")
    at = tool.states["alpha"]; check(at["online"] and at["map"] == MAPS["alpha"].split("\n")[0] and at["slots"] and at["hostname"] and at["address"].endswith(str(t.game_address(ALPHA)[1])), f"with what it needs to know {dict(at, players=0, dvars=len(at['dvars']))}")
    a, b = crowd.join("Tool0"), crowd.join("Tool1"); check(crowd.settle(ALPHA), "both in the game on alpha"); crowd.run(2)
    if steam := getattr(a, "steam", None): check(steam[0] == b"reset", f"told to get a new Steam ticket first {steam[:3]}")
    roster = ask(ALPHA[1], "roster")[2]; check(roster.count(b"\n") == 2, "the roster has people only")

    a.sock.send(a.header(50)); crowd.run(1); check(t.me(ALPHA, a.qport) is not None, "a packet that could crash the server is refused")
    before = t.me(ALPHA, a.qport); thief = t.Player(a.qport, PROXY[1], a.server_id); thief.sequence = a.sequence + 1000
    for _ in range(20): thief.tick(); crowd.run(.05)
    thief.read(); check(thief.packets == 0 and t.me(ALPHA, a.qport)["state"] == "5", "a stranger with someone's number gets nothing")
    stats = OOB + b"stats\0" + struct.pack("<H", getattr(a, "login_number", a.qport) & 0xFFFF); near = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); near.settimeout(1)
    near.sendto(stats + b"\0" * 40, PROXY)
    try: got = near.recv(500)
    except TimeoutError: got = b""
    check(not got, "nor can a stranger send their statistics")

    heard = events("ScriptMessage"); check(all(f"alpha Tool{i} hello Tool{i}" in heard for i in range(2)), f"scripts can speak to plugins {heard[:3]}")
    crowd.type(a, "probe burst"); crowd.run(4); got = [int(x) for x in re.findall(r"alpha Tool0 echo burst(\d+)", "\n".join(events("ScriptMessage")))]; check(got == list(range(20)), f"and plugins to scripts, in order {got}")
    crowd.type(a, "probe echo"); crowd.run(2); check("alpha Tool0 echo " + "x" * 1000 in events("ScriptMessage"), "long text survives both ways")
    crowd.type(b, "say hello everyone"); crowd.run(.6); crowd.type(b, "say_team hello team"); crowd.run(1); chat = events("PlayerChat"); check("Tool1 team=False hello everyone" in chat and f"Tool1 team={t.SPECTATORS_ARE_A_TEAM} hello team" in chat, f"plugins see chat {chat}")
    if hasattr(t, "special"): t.special(crowd, a, query, events, check)

    port = b.sock.getsockname()[1]; row = next((l for l in rcon(t.game_address(ALPHA), "status").split("\n") if "Tool1" in l), ""); check(f"127.0.0.1:{port}" in row, f"a server's own status shows where a player really is: {row.strip()}")
    check_commands(crowd, tool, a, b, port)

    try: servers = json.load(urllib.request.urlopen(f"http://{t.IW4MADMIN}/api/server", timeout=5))
    except OSError: servers = None; print("SKIP no IW4MAdmin")
    if servers is not None:
        crowd.run(12); servers = json.load(urllib.request.urlopen(f"http://{t.IW4MADMIN}/api/server", timeout=5)); seen = sorted(sorted(p["name"] for p in s["players"]) for s in servers); check(seen == [[], ["Tool0", "Tool1"]], f"IW4MAdmin shows them on their server {seen}")

    before = len(tool.events)
    for p in crowd: p.log.clear(); crowd.type(p, "server bravo", times=1)  # then not another word
    crowd.freeze(9); check(crowd.told(MAPS["bravo"])(), "/server has the client load the new map")
    here = [t.me(BRAVO, p.qport) for p in crowd]; check(all(m and int(m["state"]) >= 3 for m in here), "taking 9 seconds to load does not lose them their slot"); check(crowd.settle(BRAVO), "both in the game on bravo"); check(t.me(ALPHA, a.qport) is None, "alpha has let go")
    crowd.run(2, lambda: len([e for e in tool.events[before:] if e.type == "player.left"]) >= 2); news = tool.events[before:]
    came = [e.fields for e in news if e.type == "player.joined" and e.server == "bravo"]; gone = [e.fields for e in news if e.type == "player.left" and e.server == "alpha"]
    check(sorted((one(f, 3), one(f, 6), one(f, 7)) for f in came) == [(b"Tool0", 1, b"alpha"), (b"Tool1", 1, b"alpha")], f"the tool is told that they were moved, and from where {came}"); check([one(f, 4) for f in gone] == [3, 3], f"and that they left for another server {gone}")
    check(first_mention(tool, "bravo", "Tool0") > next(i for i, e in enumerate(tool.events) if e.type == "player.joined" and e.server == "bravo"), "they join before the log speaks of them")

    for what, commands in ("restarted", [["restart", "-t", "10"]]), ("killed", [["kill"], ["start"]]):
        before = t.me(BRAVO, a.qport)
        for c in commands: docker(*c, f"{STACK}-proxy")
        crowd.run(6); after = t.me(BRAVO, a.qport); check(after and after["state"] == "5" and after["slot"] == before["slot"] and int(after["in"]) > int(before["in"]) + 100, f"proxy {what}: still playing")
    for p in crowd: p.log.clear(); crowd.type(p, "server alpha")
    check(crowd.settle(ALPHA), "back to a server they had left"); crowd.run(4)
    # The next proxy has only seen them play when it has to rescue them, not load a map.
    docker("restart", "-t", "10", f"{STACK}-proxy"); crowd.run(10); check(crowd.playing(ALPHA), "playing on after another restart")

    for p in crowd: p.log.clear()
    last_words(ALPHA); crowd.run(.2)
    docker("kill", f"{STACK}-alpha"); started = time.time(); crowd.run(t.NOTICED_WITHIN + 4, crowd.told(MAPS["bravo"])); took = time.time() - started
    check(crowd.told(MAPS["bravo"])(), f"alpha dies: told to load bravo after {took:.1f}s"); check(crowd.settle(BRAVO), "and in the game there"); docker("start", f"{STACK}-alpha")
    crowd.run(3, lambda: tool.who("Tool1") and tool.who("Tool1")[0] == "bravo"); came = [one(e.fields, 6) for e in tool.of("player.joined", "bravo")[-2:]]; check(came == [2, 2], f"the tool is told that they were rescued {came}")
    check(not [e for e in tool.of("player.left", "alpha") if e.at > started * 1000], "and that nobody left by themselves"); check(tool.of("server.down"), "and that alpha is down")
    # A server starting a new game cannot do it just then, and zombies may be, so ask again as an admin would.
    for _ in range(5):
        person = tool.who("Tool1"); said = tool.command(person[0], "kick", pack((1, person[1]["connection"]), (2, "testing"))) if person else "not there"; crowd.run(3, lambda: not (m := t.me(BRAVO, b.qport)) or m["state"] == "1"); m = t.me(BRAVO, b.qport)
        if not m or m["state"] == "1": break
    crowd.remove(b); check(not m or m["state"] == "1", f"kicking works wherever they are {said}"); crowd.run(1); check(one(tool.of("player.left", "bravo")[-1].fields, 4) == 2, "and is told of as that")
    m = t.me(BRAVO, a.qport); check(m and int(m["state"]) >= 3, "and only them")  # a zombies game may be starting over
    for p in (a, b):
        for s in (ALPHA, BRAVO):
            try: ask(s[1], "release", str(p.qport))
            except (OSError, ValueError): pass  # may still be starting
    print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
