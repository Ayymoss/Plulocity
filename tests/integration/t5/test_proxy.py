"""Black Ops through the proxy: unwrapping (multiplayer only), identity, /server and coming back. Emulated player. The first server runs with -lan, and
a stand-in before it does what one that is logged in would: test_online.py has a real one.

Multiplayer: run in ~/call-of-duty/plulocity/stacks/t5test with its .env loaded, and tests/integration/support and this folder on PYTHONPATH.
Zombies: deploy/test/zombies/push t5zm t5/test_proxy.py
"""
import os, random, socket, struct, subprocess, threading, time
from fake_player import ask
import link
import player as t
from place import *
from translator import OOB, unwrap, wrap

t.GATEWAY = GATEWAY
SESSION, failures = os.urandom(8), []


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what)


class OnlineServer:
    """The first server as if it were logged in: greets clients at the game's port, and lets the proxy's in by the agent's, over UDP."""
    def __init__(self):
        self.got = []; self.last = self.listing = None; self.asked = 0
        if t.ZOMBIES: return  # which are not greeted
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); self.sock.bind(ONLINE); self.receiver = 0x1000
        self.agent = socket.create_server(("127.0.0.1", ONLINE_AGENT)); self.door = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); self.door.bind(("127.0.0.1", ONLINE_AGENT)); self.inside = {}
        for work in (self.greet, self.answer, self.let_in): threading.Thread(target=work, daemon=True).start()
    def let_in(self):
        while True:
            data, sender = self.door.recvfrom(65535)
            if sender not in self.inside:
                self.inside[sender] = s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.connect(("127.0.0.1", ALPHA[0])); threading.Thread(target=self.let_out, args=(s, sender), daemon=True).start()
            try: self.inside[sender].send(data)
            except OSError: pass  # down
    def let_out(self, s, to):
        while True:
            try: self.door.sendto(s.recv(65535), to)
            except OSError: time.sleep(.05)
    def greet(self):
        while True:
            data, self.last = self.sock.recvfrom(4096); self.got.append(data)
            if data[:5] == OOB + b"\6": self.sock.sendto(OOB + b"\7" + data[5:] + b"1 9 500 5 4 3 50 [TAG]Person0\n2 1 90 1 1 1 0 bot1\n", self.last); continue
            if data[:4] == OOB and data[4] in (4, 8): self.sock.sendto(OOB + bytes([data[4] + 1]) + data[5:] + b"\\com_maxclients\\7\\sv_maxclients\\7", self.last); continue
            if data[:5] == OOB + b"\2": self.sock.sendto(OOB + b"\3" + data[5:] + b"\\protocol\\4738\\sv_maxclients\\7\\hw\\2\0", self.last); continue
            if data[:4] == OOB: self.sock.sendto(OOB + b"infoResponse\nhostname\\Test\\mapname\\mp_nuked\\clients\\0\\com_maxclients\\18\\pure\\0", self.last); continue
            if data[0] not in (1, 3, 13): continue
            if data[0] == 1: self.receiver += 1
            self.sock.sendto(bytes([{1: 2, 3: 4, 13: 12}[data[0]], 2]) + self.receiver.to_bytes(2, "little") + b"hi", self.last)
    def answer(self):
        while True: threading.Thread(target=self.stand_between, args=(self.agent.accept()[0],), daemon=True).start()
    def stand_between(self, connection):
        """The real agent of the first server, except for what one that is logged in would say."""
        try:
            to_proxy = link.Lane(link.client_context().wrap_socket(connection)); real = link.Lane(link.own_key().context.wrap_socket(socket.create_connection(("127.0.0.1", ALPHA[1]), 3), server_side=True)); real.stream.settimeout(None)
            to_proxy.send(link.message(link.HELLO, real.read().body)); real.send(link.message(link.HELLO, to_proxy.read().body))
        except (OSError, IndexError): return connection.close()
        def back():
            try:
                while True: to_proxy.send(real.raw())
            except OSError: pass
            real.close(); to_proxy.close()
        threading.Thread(target=back, daemon=True).start()
        try:
            while True:
                data = to_proxy.raw(); m = link.Message(data)
                if m.type not in ("agent.session", "agent.listing"): real.send(data); continue
                output = b""
                if m.type == "agent.session": self.asked += 1; output = SESSION if self.asked > 1 else bytes(8)  # none at first
                else: self.listing = int(link.text(m.fields, 1)), link.text(m.fields, 2).split("\n")[2:-1]
                to_proxy.send(link.message(link.RESULT, link.pack((3, output)), request=m.request))
        except OSError: pass
        real.close(); to_proxy.close()


class Wrapped:
    """A client's socket."""
    def __init__(self, tag=None):
        self.s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); self.s.settimeout(2); self.tag = tag or os.urandom(8); self.n = 0; self.replies = []
    def greet(self, session=SESSION):
        self.s.settimeout(2)
        for kind, answer in ((13, 12), (1, 2), (3, 4)):
            self.s.sendto(bytes([kind, 2, 0, 0]) + (b"x" * 25 + session + b"key".ljust(100, b"\0") if kind == 3 else b"x" * 25), PROXY)
            while (r := self.s.recv(4096))[0] != answer: pass
        self.receiver = r[2:4]; self.s.setblocking(False); return True
    def connect(self, address): pass
    def setblocking(self, on): self.s.setblocking(on)
    def send(self, payload): self.s.sendto(wrap(payload, SESSION, 7, self.n, self.tag), PROXY); self.n += 1
    def recv(self, size):
        r = self.s.recv(size)
        if r[:2] != b"\x06\x02": return OOB + b"raw"
        self.replies.append((r[2:4], struct.unpack_from("<H", r, 4)[0], r[6:14])); return unwrap(r, SESSION)
    def hears(self, seconds=1.0):
        end = time.time() + seconds
        while time.time() < end:
            try: return self.recv(4096)
            except BlockingIOError: time.sleep(.01)


class Plain(Wrapped):
    """The same for zombies, where nothing is wrapped and nobody is greeted."""
    def greet(self, session=SESSION): self.s.setblocking(False); return True
    def send(self, payload): self.s.sendto(payload, PROXY)
    def recv(self, size): r = self.s.recv(size); self.replies.append((None, len(self.replies), None)); return r


if t.ZOMBIES: Wrapped = Plain


def enter(p, server, q):
    p.run(12, lambda: p.states > p.seen); got = p.states > p.seen; p.seen = p.states; p.server_id = t.ident(server); m = t.me(server, q); p.reliable = int(m["rel"]) if m else 0
    p.run(1); p.server_id ^= 8; p.run(.5); p.server_id ^= 8; p.run(1.5); m = t.me(server, q); return got and bool(m) and m["state"] == t.ACTIVE


def drive(crowd, seconds, until=lambda: False):
    end = time.time() + seconds
    while time.time() < end and not until():
        for p in crowd: p.tick(); p.read()
        time.sleep(.02)


def settle(crowd, server):
    """As enter, but for several at once."""
    drive(crowd, 12, lambda: all(p.states > p.seen for p in crowd))
    for p in crowd: p.seen = p.states; p.server_id = t.ident(server); m = t.me(server, p.qport); p.reliable = int(m["rel"]) if m else 0
    drive(crowd, 1)
    for flip in range(2):
        for p in crowd: p.server_id ^= 8
        drive(crowd, .6)
    drive(crowd, 1.5); return all((m := t.me(server, p.qport)) and m["state"] == t.ACTIVE for p in crowd)


def join(crowd, server, names, q):
    """More players, in the way a move brings them."""
    for i, name in enumerate(names):
        s = Wrapped(); s.greet(); ask(server[1], "import", payload=t.blob(q + i, 7, name)); p = t.Player(q + i, server[0], 7); p.sock.close(); p.sock = s; p.seen = 0; p.name = name; crowd.append(p); drive(crowd, .05)
    return crowd


def say(p, number, text):
    for _ in range(5):
        p.sock.send(struct.pack("<IHBii", p.sequence, p.qport & 0xFFFF, p.server_id & 255, p.ack, p.confirmed()) + b"\0\x1a" + struct.pack("<i", number) + text.encode() + b"\0"); p.sequence += 1; time.sleep(.02)


def slots_of_both(): return sum(int(ask(s[1], "roster")[1].split()[0]) for s in (ALPHA, BRAVO))


def listing(online):
    """Many people at once. The server that would report them is the stand-in, so none of this goes anywhere."""
    crowd = []; SLOTS = slots_of_both()
    # They never logged in through the proxy, which it only takes from a server about those who were on before it started.
    # Each at the address where the server knows them, as only that counts in the first half minute.
    def seat(): c = Wrapped(); c.s.bind(("127.0.0.1", 0)); return c, "127.0.0.1:%d" % c.s.getsockname()[1]
    seats = [seat() for _ in range(sum(CROWD))]
    for i in range(sum(CROWD)): ask((ALPHA if i < CROWD[0] else BRAVO)[1], "import", payload=t.blob(31000 + i, 7, f"Person{i}", emulated=False, address=seats[i][1]))
    if not t.ZOMBIES: docker("restart", "-t", "1"); time.sleep(6)
    for i in range(sum(CROWD)):
        c = seats[i][0]; c.greet(); p = t.Player(31000 + i, (ALPHA if i < CROWD[0] else BRAVO)[0], 7); p.sock.close(); p.sock = c; crowd.append(p)
        for other in crowd: other.tick(); other.read()
    def run(seconds):
        end = time.time() + seconds
        while time.time() < end:
            for p in crowd: p.tick(); p.read()
            time.sleep(.03)
    def query():
        for _ in range(5):  # a zombies server says nothing while it starts its next game
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
                s.settimeout(1); s.sendto(OOB + b"getinfo x", PROXY)
                try: return s.recv(900)
                except TimeoutError: pass
        return b""
    if not t.ZOMBIES:
        q = 31999; c, at = seat(); ask(BRAVO[1], "import", payload=t.blob(q, 7, "Unknown", emulated=False, checked=False, address=at)); c.greet(); p = t.Player(q, BRAVO[0], 7); p.sock.close(); p.sock = c; crowd.append(p); run(3); m = t.me(BRAVO, q)
        check(m is None or m["state"] == "1", f"someone whose login nobody has checked has to join again {m}"); crowd.remove(p); gone(p)
    run(8); slots, lines = online.listing or (SLOTS, []); names = [l.split(" ", 2)[2] for l in lines]
    check(t.ZOMBIES or slots == SLOTS and len(names) == len(set(names)) == sum(CROWD), f"{sum(CROWD)} people are listed on {SLOTS} slots ({len(names)} of {slots})"); check(b"\\clients\\%d\\com_maxclients\\%d\\" % (sum(CROWD), SLOTS) in query(), "a query gets the same numbers")
    if not t.ZOMBIES:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s: s.settimeout(1); s.sendto(OOB + b"\2" + SESSION, PROXY); r = s.recv(900)
        def browser(kind):
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s: s.settimeout(1); s.sendto(OOB + bytes([kind]) + SESSION, PROXY); a = s.recv(9000); return a[13:] if a[:13] == OOB + bytes([kind + 1]) + SESSION else b""
        check(browser(4) == browser(8) == b"\\com_maxclients\\%d\\sv_maxclients\\%d" % (SLOTS, SLOTS), "so are its server info and quick match")
        board = browser(6).decode().splitlines(); check(board[0] == "1 9 500 5 4 3 50 [TAG]Person0" and len(board) == sum(CROWD) and sorted(l.split(" ", 7)[7] for l in board[1:]) == sorted(names)[1:], f"its scoreboard has everyone on the network once, and no bots ({len(board)})")
        check(r == OOB + b"\3" + SESSION + b"\\protocol\\4738\\sv_maxclients\\%d\\hw\\2\0" % SLOTS, "the game's own browser is told the same number of slots")
    for p in crowd[3:]: gone(p)
    del crowd[3:]; run(12); slots, lines = online.listing or (SLOTS, []); check(t.ZOMBIES or slots == SLOTS and sorted(l.split(" ", 2)[2] for l in lines) == ["Person0", "Person1", "Person2"], f"after most leave, only those still on ({len(lines)})"); check(b"\\clients\\3\\" in query(), "and so does a query")
    for p in crowd: gone(p)


def gone(p):
    for server in (ALPHA, BRAVO):
        for _ in range(8):  # a zombies server says nothing while it starts its next game
            try: ask(server[1], "release", str(p.qport)); break
            except OSError: time.sleep(1)


def docker(command, *options): subprocess.run(["docker", command, *options, f"{PREFIX}-proxy"], capture_output=True)


def greetings(online, answered, raw):
    check(not answered(OOB + b"getchallenge 0"), "logging in without greeting is ignored")
    raw.settimeout(.5); check(not answered(wrap(OOB + b"moddl_list", SESSION, 7, 0, b"stranger")), "so are wrapped packets from strangers")
    late = Wrapped(); late.greet(b"outdated"); check(any(b"outdated" in d for d in online.got), "a greeting for an old session still gets the server's answer")
    late.send(OOB + b"moddl_list"); check(late.hears(.5) is None, "but nothing after it")


def main():
    if t.ZOMBIES: time.sleep(25)  # an emptied server starts its next game after 20 seconds, which this player cannot follow
    online = OnlineServer(); time.sleep(2.5); q = random.randrange(1000, 30000)
    raw = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); raw.settimeout(1)
    def answered(data):
        raw.sendto(data, PROXY)
        try: raw.recv(4096); return True
        except TimeoutError: return False
    check(answered(OOB + b"getinfo x"), "server browsers get an answer")
    if not t.ZOMBIES: check(answered(OOB + b"\2" + SESSION), "and so does the game's own browser, which asks in its own way"); check(not answered(OOB + b"\2" + SESSION + b"more"), "but nothing else that starts like it")
    check(not answered(OOB + b"rcon x status") and not any(b"rcon" in d for d in online.got), "remote control does not reach it")
    if not t.ZOMBIES: greetings(online, answered, raw)

    s = Wrapped(); check(s.greet(), "greeting passes both ways")
    s.send(OOB + b"moddl_list"); r = s.hears(); check(r and r[4:16] == b"moddl_list_r", "a game server answers")
    if not t.ZOMBIES:
        check(s.replies[0] == (s.receiver, 0, s.tag), "replies are addressed as the client expects")
        tag, s.tag = s.tag, b"imposter"; s.send(OOB + b"moddl_list"); check(s.hears(.5) is None, "a packet with another tag is refused"); s.tag = tag
    s.send(OOB + b"rcon x status"); check(s.hears(.5) is None, "nor does it from a client")

    print(ask(ALPHA[1], "import", payload=t.blob(q, 7, "Traveller"))[:2]); p = t.Player(q, ALPHA[0], 7); p.sock.close(); p.sock = s; p.seen = 0
    check(enter(p, ALPHA, q), f"in the game on {FIRST}")
    roster = ask(ALPHA[1], "roster")[2]; check(b"democlient" not in roster and b"Traveller" in roster, "the roster has people only")
    p.run(6); SLOTS = slots_of_both(); check(t.ZOMBIES or online.listing == (SLOTS, []), f"emulated players are not listed, and the slots are listed as {SLOTS}")
    p.sock.send(struct.pack("<IHBii", p.sequence + 50, q & 0xFFFF, p.server_id, p.ack, p.confirmed())); p.run(1); check(t.me(ALPHA, q) is not None, "a packet that would crash the server is refused")
    if not t.ZOMBIES: online.sock.sendto(b"\x05\x02\0\0bye", online.last)
    n = len(s.replies); p.run(.5); check(len(s.replies) > n, "they still hear from the server, whatever its own port says")

    say(p, 1, f"server {SECOND}"); p.run(4, lambda: any(b"loadingnewmap" in x for x in p.log)); check(any(b"loadingnewmap\n" + LEVEL in x for x in p.log), "/server has the client load the new map")
    check(enter(p, BRAVO, q), f"in the game on {SECOND}"); check(t.me(ALPHA, q) is None, f"{FIRST} has let go")
    numbers = [x[1] for x in s.replies]; check(numbers == sorted(set(numbers)), "every packet to the client was numbered in order")

    # The proxy goes away with them in the game: asked to, and not.
    ahead = lambda a, b: 0 < (b - a) & 0xFFFF < 0x8000
    for what, commands in ("restarted", [["restart", "-t", "10"]]), ("killed", [["kill"], ["start"]]):
        s.replies.clear(); p.run(1.5); last = s.replies[-1][1]; s.replies.clear(); before = t.me(BRAVO, q)
        away = threading.Thread(target=lambda: [docker(*c) for c in commands]); away.start()
        while away.is_alive(): p.run(.1)
        s.replies.clear(); p.run(6); after = t.me(BRAVO, q)
        check(bool(s.replies) and after and int(after["in"]) > int(before["in"]) + 100, f"proxy {what}: still playing on {SECOND}"); check(after and after["slot"] == before["slot"] and after["state"] == t.ACTIVE, f"proxy {what}: same slot, no new login")
        if t.ZOMBIES: continue
        check(bool(s.replies) and ahead(last, s.replies[0][1]) and all(ahead(a[1], b[1]) for a, b in zip(s.replies, s.replies[1:])), f"proxy {what}: numbering only went forward")
        check(all(r[0] == s.receiver and r[2] == s.tag for r in s.replies), f"proxy {what}: addressed as before")
    # Loading a map, so silent, while the proxy restarts twice.
    s.replies.clear(); docker("restart", "-t", "10"); time.sleep(5); docker("restart", "-t", "10"); time.sleep(1.5); before = t.me(BRAVO, q); p.run(4); after = t.me(BRAVO, q)
    check(bool(s.replies) and before and after and after["state"] == t.ACTIVE and int(after["in"]) > int(before["in"]) + 100, "silent through two restarts: still playing")
    if not t.ZOMBIES: raw2 = Wrapped(b"imposter"); raw2.setblocking(False); raw2.send(OOB + b"moddl_list"); check(raw2.hears(.5) is None, "a stranger gets nothing out of it")
    # Statistics name a player, and the server believes them. This one is waiting for a map, when it listens to them.
    victim = random.randrange(1000, 30000); stats = OOB + b"stats\0" + struct.pack("<H", victim) + b"\0\1" * t.ZOMBIES
    ask(ALPHA[1], "import", payload=t.blob(victim, 7, "Victim", stats_in=not t.ZOMBIES, emulated=False, address="10.9.8.7:77")); near = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); near.settimeout(1); near.sendto(stats, ("127.0.0.1", ALPHA[0]))
    try: got = near.recv(99)
    except TimeoutError: got = b""
    check(b"statsOK" in got or b"statresponse" in got, "a server believes statistics from anyone")
    thief = Wrapped(); thief.greet(); thief.send(stats); thief.send(stats); heard = thief.hears(1); check(heard is None, f"the proxy does not pass on someone else's {heard}"); ask(ALPHA[1], "release", str(victim))
    p.log.clear(); say(p, 2, f"server {FIRST}"); p.run(4, lambda: any(b"loadingnewmap" in x for x in p.log)); check(enter(p, ALPHA, q), "/server works afterwards, back to a server they had left")

    # Straight back in from the same port, as after a crash.
    time.sleep(1.3); s.tag = os.urandom(8); s.n = 0; s.replies.clear(); s.greet(); s.send(OOB + b"moddl_list"); r = s.hears()
    while r and r[:4] != OOB: r = s.hears()  # what the game still had to say
    check(r and r[4:16] == b"moddl_list_r" and (t.ZOMBIES or s.replies[-1][2] == s.tag), "coming back from the same port works")
    ask(ALPHA[1], "release", str(q)); listing(online); print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
