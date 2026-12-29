"""Moves to a server with a custom map and to one with a mod, with an emulated player whose game has neither and downloads as a
real one does: it stays connected, asks for each file, and then for the map again. For a stack with sv_pure 0, of alpha, bravo
with a custom map and charlie with a mod. PROXY=ADDRESS:PORT is where players join, CONTROL the proxy's port for its host, and
CONTAINERS what the names of the servers start with. Each game's test_downloads.py has the player, and takes the parts to run:
udp http quiet silent cancel given_up.
"""
import os, re, socket, subprocess, sys, time, urllib.request
import player as t

HOST, PORT = os.environ["PROXY"].split(":"); PORT = int(PORT); CONTROL = int(os.environ["CONTROL"])
NAMES = "alpha", "bravo", "charlie"; failures = []
t.GATEWAY = os.environ["STACK_GATEWAY"]; t.SERVERS.clear(); t.SERVERS.update({n: f"{t.GATEWAY.rsplit('.', 1)[0]}.{11 + n}" for n in range(3)})


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what); return ok
def rcon(server, text): subprocess.run(["docker", "exec", f"{os.environ['CONTAINERS']}-{NAMES[server]}", "rcon-cli", text], capture_output=True)
def control(line):
    with socket.create_connection(("127.0.0.1", CONTROL), 5) as s: s.sendall(line.encode() + b"\n"); s.shutdown(socket.SHUT_WR); return b"".join(iter(lambda: s.recv(65536), b"")).decode()
def on(server, q): m = re.search(rf"\| slot=\d+ state=(\d) qport={q & 0xFFFF} ", t.ask(server, "status")[1]); return m and int(m[1])


class Downloading(t.Player):
    """Has the game's own files, and what it has downloaded before. Each game adds how it says `begin`, `redirected`, `complete` and `all_done`."""
    has, asked, wants, name, www, info = (), (), (), None, None, {}
    got = quiet_for = next_tick = looks = 0; silent = False; map = None

    def go(s, port): s.sock.connect((HOST, PORT)); s.sock.setblocking(False)
    def say(s, text): s.sent[max(s.sent) + 1] = text.encode()

    def new_map(s, body, files):
        """The settings that come with a map name the files it needs: `files` picks the ones that are not the game's own."""
        found = re.search(rb"\\sv_serverid\\(-?\d+)", body); s.server_id = int(found[1]); at = body.rfind(b"\0", 0, found.start()) + 1
        system = body[at:body.find(b"\0", at)].decode("latin-1").split("\\"); s.info = dict(zip(system[1::2], system[2::2]))
        s.map = re.search(rb"\\mapname\\([^\\\0]+)", body)[1].decode(); s.wants = [f for f in files(s.info) if f not in s.has]; s.next()

    def next(s):
        if s.wants: s.name = s.wants.pop(0); s.data = bytearray(); s.expected = 0; s.asked = (*s.asked, s.name); s.begin()
        elif s.name: s.name = None; s.all_done()

    def redirect(s, address, size, leaves):
        if s.name and not s.www: s.www, s.size, s.leaves = address, size, leaves; s.resumes = time.time() + s.quiet_for; s.redirected()

    def done(s): s.has = (*s.has, s.name); s.got += len(s.data); check(len(s.data) == s.size, f"has {s.name}, {s.size} bytes"); s.next()

    def is_in(s, server):
        """Asks the server, but not all the time."""
        if s.name or time.time() < s.looks: return False
        there = on(server, s.qport) == 4; s.looks = time.time() + 1; return there

    def play(s, seconds, until=lambda: False):
        end = time.time() + seconds
        while time.time() < end:
            if until(): return True
            if time.time() >= s.next_tick and not (s.www and s.silent): s.tick(); s.next_tick = time.time() + (1 if s.www else 0)  # as rarely as the game while it downloads
            time.sleep(.02 if not s.name or s.www else .002); s.read()
            if s.www and time.time() >= s.resumes: s.data = urllib.request.urlopen(s.www).read(); s.www = None; s.quiet_for = 0; s.complete(); s.done()
        return False


def join(kind, q, www=1, server=0):
    """Someone on alpha or another server, as after joining there."""
    copy = t.blob(q, 7, f"Dora{q}"); more = b"\\cl_wwwDownload\\%d" % www; end = copy.index(b"\0", copy.index(b"\\name\\")); print("  ", t.ask(server, "import", payload=copy[:end] + more + copy[end + len(more):])[:2])
    p = kind(q, 0, 7); ok = p.play(30, lambda: p.states and p.is_in(server))
    if not ok: print("  ", p.states, p.map, p.packets, p.log[-4:], t.ask(server, "status")[1][-400:]); raise SystemExit(f"cannot get onto {NAMES[server]}")
    check(ok, f"is on {NAMES[server]}"); return p

def send(p, server): found = re.search(r"#?(\d+)[^\n]*:%d\b" % p.sock.getsockname()[1], control("main sessions")); print("  ", control(f"main switch {found[1]} {NAMES[server]}").strip()[:120])
def move(p, server, seconds=int(os.environ.get('WITHIN', 300))):
    before = p.states; send(p, server); began = time.time(); ok = p.play(seconds, lambda: p.states > before and p.is_in(server))
    if not ok: print("  ", p.log[-4:], p.name, p.unreadable, p.www, p.states, [l for l in t.ask(server, 'status')[1].split('|')[1:]])
    return check(ok, f"plays on {NAMES[server]} after {time.time() - began:.1f} s, on {p.map}, fs_game {p.info.get('fs_game')!r}, asked for {list(p.asked)}")


def downloads(kind, www, route):
    for server in (1, 2): rcon(server, f"set sv_wwwDownload {int(www)}"); rcon(server, "set sv_wwwDlDisconnected 1")
    p = join(kind, 5000 + int(time.time()) % 900, int(www))
    for server in route:
        p.asked = (); move(p, server); check(p.asked, f"downloaded what {NAMES[server]} has")
        if www: check(p.leaves == 0, "and was not told to leave for it")
    p.asked = ()
    for server in (0, *route, 0):
        move(p, server); mod = p.info.get("fs_game")
        # Named also if there is none, or their game keeps the last one's. Call of Duty 4 runs custom maps only with a mod.
        if server == 0: check(mod == "", f"is told that there is no mod on alpha ({mod!r})")
        if server == 2: check(mod, f"is told of the mod on charlie ({mod!r})")
    check(p.asked == (), "has them from then on"); check(p.unreadable == 0, "could read all"); p.say("disconnect"); p.play(1)

def udp(kind): downloads(kind, False, (2,) if os.environ.get("SMALL") else (1, 2))
def http(kind): downloads(kind, True, (1, 2))

def slow(kind, silent):
    rcon(1, "set sv_wwwDownload 1"); p = join(kind, 6000 + int(time.time()) % 900); p.quiet_for, p.silent = 180, silent; return p

def quiet(kind):
    """A first file that takes 3 minutes, in which the game only says once a second that it is still there."""
    p = slow(kind, False); move(p, 1, 260); p.say("disconnect"); p.play(1)

def silent(kind):
    """The same without a word, as a game that hangs meanwhile."""
    p = slow(kind, True); send(p, 1); ok = p.play(230, lambda: p.states > 2 and p.is_in(1)); print("  ", "plays on bravo" if ok else "was let go", on(1, p.qport), p.log[-2:])
    check(ok or any(b"disconnect" in l for l in p.log), "goes on, or is told that it is over"); p.say("disconnect"); p.play(1)

def cancel(kind):
    """Gives up while it downloads, which tells the server. Whoever joins again starts where everyone does."""
    p = slow(kind, False); send(p, 1); check(p.play(20, lambda: p.www), "is downloading"); p.play(3); p.next_tick = 0; p.say("disconnect"); p.www = None; p.play(.5); time.sleep(3); check(not (on(1, p.qport) or 0) > 1, "bravo has let go of them")
    p.sock.send(t.OOB + b"getchallenge 0"); time.sleep(1); check(re.search(r":%d on alpha" % p.sock.getsockname()[1], control("main sessions")), "and they log in on alpha")

def given_up(kind):
    """The proxy asks for a player to leave, and then no more, as when the answer comes too late for it."""
    p = join(kind, 9500 + int(time.time()) % 400); number, states = p.reliable, p.states; who = str(p.qport & 0xFFFF)
    said = lambda: [c for n, c in sorted(p.commands.items()) if n > number and c.startswith(b"v activeAction")]
    def ready():
        for _ in range(60):
            if t.ask(0, "rejoin", who)[0]: return True
            p.play(.1)
    t.ask(0, "rejoin", who); p.play(3); check(len(said()) == 2 and said()[1] == b'v activeAction ""', f"asked once, the setting is taken back ({said()})")
    check(ready(), "ready to leave"); p.play(4); check(len(said()) == 4 and said()[3] == b'v activeAction ""', f"never told of the map, it is taken back too ({len(said())})")
    check(p.states == states and on(0, p.qport) == 4 and "arriving=1" not in t.ask(0, "status")[1], f"and they play on, without getting a map ({p.states - states})")
    t.ask(0, "announced", who); check(p.play(15, lambda: p.states > states and p.is_in(0)), "told of it late, they get it after all"); p.play(2); check(len(said()) == 4 and on(0, p.qport) == 4, "and stay"); p.say("disconnect"); p.play(1)

def run(kind):
    for part in [globals()[a] for a in sys.argv[1:]] or [udp, http, cancel]: print("==", part.__name__); part(kind)
    print("PASS" if not failures else f"FAIL {len(failures)}"); sys.exit(bool(failures))
