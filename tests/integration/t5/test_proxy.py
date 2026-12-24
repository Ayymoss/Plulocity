"""Black Ops through the proxy: unwrapping, identity, /server and coming back. Emulated player, and a stand-in for the listed server.

Run in ~/plulocity-t5test with its .env loaded, and tests/integration/support and this folder on PYTHONPATH.
"""
import os, random, socket, struct, subprocess, threading, time
from fake_player import ask
import player as t
from translator import OOB, unwrap, wrap

ALPHA, BRAVO, PROXY, DOOR = (29761, 29771), (29762, 29772), ("127.0.0.1", 29755), ("127.0.0.1", 29756)
t.GATEWAY = "172.16.248.1"
SESSION, failures = os.urandom(8), []


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what)


class Door:
    """Answers greetings and says what its session is, as the listed server and its agent do."""
    def __init__(self):
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); self.sock.bind(DOOR); self.got = []; self.receiver = 0x1000
        self.agent = socket.create_server(("127.0.0.1", 29773)); self.last = None; self.listing = None
        for work in (self.greet, self.answer): threading.Thread(target=work, daemon=True).start()
    def greet(self):
        while True:
            data, self.last = self.sock.recvfrom(4096); self.got.append(data)
            if data[:4] == OOB: self.sock.sendto(OOB + b"infoResponse\nhostname\\Test\\mapname\\mp_nuked\\clients\\0\\com_maxclients\\18\\pure\\0", self.last); continue
            if data[0] == 1: self.receiver += 1
            self.sock.sendto(bytes([{1: 2, 3: 4, 13: 12}[data[0]], 2]) + self.receiver.to_bytes(2, "little") + b"hi", self.last)
    def answer(self):
        while True:
            with self.agent.accept()[0] as s:
                data = s.recv(65536); head, _, body = data.partition(b"\n"); _, command, argument, size = head.decode().split(" ")
                while len(body) < int(size): body += s.recv(65536)
                if command == "listing": self.listing = int(argument), body.decode().split("\n")[2:-1]
                s.sendall(b"ok 8 \n" + SESSION if command == "session" else b"ok 0 \n")


class Wrapped:
    """A client's socket."""
    def __init__(self, tag=None):
        self.s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); self.s.settimeout(2); self.tag = tag or os.urandom(8); self.n = 0; self.replies = []
    def greet(self, session=SESSION):
        self.s.settimeout(2)
        for kind, answer in ((13, 12), (1, 2), (3, 4)):
            self.s.sendto(bytes([kind, 2, 0, 0]) + b"x" * 25 + (session if kind == 3 else b""), PROXY)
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


def enter(p, server, q):
    p.run(12, lambda: p.states > p.seen); got = p.states > p.seen; p.seen = p.states; p.server_id = t.ident(server); m = t.me(server, q); p.reliable = int(m["rel"]) if m else 0
    p.run(1); p.server_id ^= 8; p.run(.5); p.server_id ^= 8; p.run(1.5); m = t.me(server, q); return got and bool(m) and m["state"] == "5"


def say(p, number, text):
    for _ in range(5):
        p.sock.send(struct.pack("<IHBii", p.sequence, p.qport & 0xFFFF, p.server_id & 255, p.ack, p.reliable) + b"\0\x1a" + struct.pack("<i", number) + text.encode() + b"\0"); p.sequence += 1; time.sleep(.02)


def listing(door):
    """More people than an entry has slots. The listed server is the stand-in, so none of this goes anywhere."""
    crowd = []
    for i in range(20):
        c = Wrapped(); c.greet(); q = 31000 + i; ask(ALPHA[1], "import", payload=t.blob(q, 7, f"Person{i}", emulated=False)); p = t.Player(q, ALPHA[0], 7); p.sock.close(); p.sock = c; crowd.append(p)
        for other in crowd: other.tick(); other.read()
    def run(seconds):
        end = time.time() + seconds
        while time.time() < end:
            for p in crowd: p.tick(); p.read()
            time.sleep(.03)
    def query():
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s: s.settimeout(1); s.sendto(OOB + b"getinfo x", PROXY); return s.recv(900)
    run(8); slots, lines = door.listing; names = [l.split(" ", 2)[2] for l in lines]
    check(slots == 18 and len(names) == 18 and len(set(names)) == 18, f"20 people are listed as 18 of 18, never more ({len(names)} of {slots})"); check(b"\\clients\\18\\com_maxclients\\18\\pure\\0" in query(), "a query gets the same numbers")
    for p in crowd[3:]: ask(ALPHA[1], "release", str(p.qport))
    del crowd[3:]; run(12); slots, lines = door.listing; check(slots == 18 and sorted(l.split(" ", 2)[2] for l in lines) == ["Person0", "Person1", "Person2"], f"after most leave, only those still on ({len(lines)})"); check(b"\\clients\\3\\" in query(), "and so does a query")
    for p in crowd: ask(ALPHA[1], "release", str(p.qport))


def docker(command, *options): subprocess.run(["docker", command, *options, "plut5t-proxy"], capture_output=True)


def main():
    door = Door(); time.sleep(2.5); q = random.randrange(1000, 30000)
    raw = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); raw.settimeout(1)
    def answered(data):
        raw.sendto(data, PROXY)
        try: raw.recv(4096); return True
        except TimeoutError: return False
    check(answered(OOB + b"getinfo x"), "server browsers get an answer from the listed server")
    check(not answered(OOB + b"rcon x status") and not any(b"rcon" in d for d in door.got), "remote control does not reach it")
    check(not answered(OOB + b"getchallenge 0"), "logging in without greeting is ignored")
    raw.settimeout(.5); check(not answered(wrap(OOB + b"moddl_list", SESSION, 7, 0, b"stranger")), "so are wrapped packets from strangers")

    late = Wrapped(); late.greet(b"outdated"); check(any(b"outdated" in d for d in door.got), "a greeting for an old session still gets the server's answer")
    late.send(OOB + b"moddl_list"); check(late.hears(.5) is None, "but nothing after it")

    s = Wrapped(); check(s.greet(), "greeting passes both ways")
    s.send(OOB + b"moddl_list"); r = s.hears(); check(r and r[4:16] == b"moddl_list_r", "a game server answers, unwrapped and wrapped again")
    check(s.replies[0] == (s.receiver, 0, s.tag), "replies are addressed as the client expects")
    tag, s.tag = s.tag, b"imposter"; s.send(OOB + b"moddl_list"); check(s.hears(.5) is None, "a packet with another tag is refused"); s.tag = tag
    s.send(OOB + b"rcon x status"); check(s.hears(.5) is None, "wrapped remote control is refused")

    print(ask(ALPHA[1], "import", payload=t.blob(q, 7, "Traveller"))[:2]); p = t.Player(q, ALPHA[0], 7); p.sock.close(); p.sock = s; p.seen = 0
    check(enter(p, ALPHA, q), "in the game on alpha")
    roster = ask(ALPHA[1], "roster")[2]; check(b"democlient" not in roster and b"Traveller" in roster, "the roster has people only")
    p.run(6); check(door.listing == (18, []), "emulated players are not listed, and 48 slots are listed as 18")
    p.sock.send(struct.pack("<IHBii", p.sequence + 50, q & 0xFFFF, p.server_id, p.ack, p.reliable)); p.run(1); check(t.me(ALPHA, q) is not None, "a packet that would crash the server is refused")
    door.sock.sendto(b"\x05\x02\0\0bye", door.last); n = len(s.replies); p.run(.5); check(len(s.replies) > n, "the listed server giving up on them changes nothing")

    say(p, 1, "server bravo"); p.run(4, lambda: any(b"loadingnewmap" in x for x in p.log)); check(any(b"loadingnewmap\nmp_array\ndm" in x for x in p.log), "/server has the client load the new map")
    check(enter(p, BRAVO, q), "in the game on bravo"); check(t.me(ALPHA, q) is None, "alpha has let go")
    numbers = [x[1] for x in s.replies]; check(numbers == sorted(set(numbers)), "every packet to the client was numbered in order")

    # The proxy goes away with them in the game: asked to, and not.
    ahead = lambda a, b: 0 < (b - a) & 0xFFFF < 0x8000
    for what, commands in ("restarted", [["restart", "-t", "10"]]), ("killed", [["kill"], ["start"]]):
        s.replies.clear(); p.run(1.5); last = s.replies[-1][1]; s.replies.clear(); before = t.me(BRAVO, q)
        away = threading.Thread(target=lambda: [docker(*c) for c in commands]); away.start()
        while away.is_alive(): p.run(.1)
        s.replies.clear(); p.run(6); after = t.me(BRAVO, q)
        check(bool(s.replies) and after and int(after["in"]) > int(before["in"]) + 100, f"proxy {what}: still playing on bravo"); check(after and after["slot"] == before["slot"] and after["state"] == "5", f"proxy {what}: same slot, no new login")
        check(bool(s.replies) and ahead(last, s.replies[0][1]) and all(ahead(a[1], b[1]) for a, b in zip(s.replies, s.replies[1:])), f"proxy {what}: numbering only went forward")
        check(all(r[0] == s.receiver and r[2] == s.tag for r in s.replies), f"proxy {what}: addressed as before")
    # Loading a map, so silent, while the proxy restarts twice.
    s.replies.clear(); docker("restart", "-t", "10"); time.sleep(5); docker("restart", "-t", "10"); time.sleep(1.5); before = t.me(BRAVO, q); p.run(4); after = t.me(BRAVO, q)
    check(bool(s.replies) and before and after and after["state"] == "5" and int(after["in"]) > int(before["in"]) + 100, "silent through two restarts: still playing")
    raw2 = Wrapped(b"imposter"); raw2.setblocking(False); raw2.send(OOB + b"moddl_list"); check(raw2.hears(.5) is None, "a stranger gets nothing out of it")
    # Statistics name a player, and the server believes them. This one is waiting for a map, when it listens to them.
    victim = random.randrange(1000, 30000); stats = OOB + b"stats\0" + struct.pack("<H", victim)
    ask(ALPHA[1], "import", payload=t.blob(victim, 7, "Victim")); near = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); near.settimeout(1); near.sendto(stats, ("127.0.0.1", ALPHA[0]))
    try: got = near.recv(99)
    except TimeoutError: got = b""
    check(b"statsOK" in got, "a server believes statistics from anyone")
    thief = Wrapped(); thief.greet(); thief.send(stats); thief.send(stats); check(thief.hears(1) is None, "the proxy does not pass on someone else's"); ask(ALPHA[1], "release", str(victim))
    p.log.clear(); say(p, 2, "server alpha"); p.run(4, lambda: any(b"loadingnewmap" in x for x in p.log)); check(enter(p, ALPHA, q), "/server works afterwards, back to a server they had left")

    # Straight back in from the same port, as after a crash.
    time.sleep(1.3); s.tag = os.urandom(8); s.n = 0; s.replies.clear(); s.greet(); s.send(OOB + b"moddl_list"); r = s.hears(); check(r and r[4:16] == b"moddl_list_r" and s.replies[-1][2] == s.tag, "coming back from the same port works")
    ask(ALPHA[1], "release", str(q)); listing(door); print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
