"""Packets and players made to do harm: test_malformed.py SOURCE_IP admin|names|claims|packets|player. The proxy must neither stop nor let go of anyone."""
from stack import AGENT, FIRST, GATEWAY, LAST, O, PREFIX, PROXY, SECOND
import multiprocessing, random, socket, struct, subprocess, sys, threading, time
from bot_player import Bot, Crowd, ask, blob, slots
from rcon import rcon

OOB = b"\xff" * 4
source, case = sys.argv[1:3]
A, B = AGENT[FIRST], AGENT[SECOND]
seed = random.randrange(1 << 30); random.seed(seed); print("INFO seed", seed)
base = random.randrange(1000, 30000); crowd = Crowd(); failures = 0; imported = []


def check(name, ok, detail=""):
    global failures
    failures += not ok; print("PASS" if ok else "FAIL", name, detail, flush=True)


def docker(*a): return subprocess.run(["docker", *a], capture_output=True, text=True, check=True)
def started(): return docker("inspect", "-f", "{{.State.StartedAt}} {{.RestartCount}} {{.State.Running}}", f"{PREFIX}-proxy").stdout.strip()
def logged(since): r = docker("logs", "--since", str(int(since)), f"{PREFIX}-proxy"); return (r.stdout + r.stderr).splitlines()


def sender(address):
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.bind((address, 0)); s.setblocking(False); return s


def join(n, names=None):
    for i in range(n):
        name = names[i] if names else f"Bot{i}"; imported.append(base + i)
        ok, text, _ = ask(A, "import", payload=blob(base + i, 7, source, name=name))
        if not ok: sys.exit(f"import: {text}")
        crowd.add(Bot(name, base + i, PROXY, server_id=7)); crowd.run(0.02)
    crowd.run(8, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(2)
    if not all(b.feed is not None for b in crowd.bots): print("INFO only", sum(b.feed is not None for b in crowd.bots), "got in")
    for b in crowd.bots: b.longest_gap = 0


def playing(server, bots): on = slots(server); return [b for b in bots if on.get(b.qport) == 4 and not b.dead and time.time() - b.last_packet < 1]


def admin():
    """The admin port answers questions with the asker's own text in it, and wrong passwords."""
    view = (GATEWAY, O + 28952); s = sender("0.0.0.0")
    for size in (100, 60000, 65400, 65490, 65503): s.sendto(OOB + b"getinfo " + b"x" * (size - 12), view); time.sleep(0.1)
    for text in (b"rcon", b"rcon ", b"rcon  ", b'rcon "', b"rcon " + b"x" * 65000, b"rcon x " + b"y" * 65000, b"", b"\0"): s.sendto(OOB + text, view); time.sleep(0.05)
    time.sleep(2); check("the admin port still answers", "map:" in rcon(view, "status"))


def names():
    """What a server says of its players is one line for each, with the name last."""
    join(4, ["Good", "\n1 x 1 0 0 0 - a", "\r\n\r\n", f"\n9 5 {base} 0 0 0 - b"]); crowd.run(6)
    ok, _, roster = ask(A, "roster"); lines = roster.decode("latin-1").splitlines()
    check("a line for each player", len([l for l in lines if l.split(" ")[2:3] and l.split(" ")[2] in {str(base + i) for i in range(4)}]) == 4 == len(lines), lines)
    check("all play on", len(playing(A, crowd.bots)) == 4)


def claims():
    """Strangers use the connection ids of players on the server where strangers go too, and then it dies."""
    join(8); strangers = [(sender(f"127.66.{n}.{i + 1}"), b.qport) for i, b in enumerate(crowd.bots) for n in range(50)]; stop = threading.Event()
    def claim():
        n = 1000
        while not stop.is_set():
            for s, q in strangers: s.sendto(struct.pack("<IHBiI", n, q & 0xFFFF, 7, 0, 0) + b"abc", PROXY); time.sleep(0.001)
            n += 1; stop.wait(0.5)
    t = threading.Thread(target=claim); t.start()
    try:
        crowd.run(25); check("nobody minds", len(playing(A, crowd.bots)) == 8)
        docker("kill", f"{PREFIX}-{FIRST}"); crowd.run(25, lambda: all(b.map != "mp_castle" and b.feed is not None or b.dead for b in crowd.bots)); crowd.run(3)
    finally: stop.set(); t.join()
    kept = playing(B, crowd.bots) + (playing(AGENT[LAST], crowd.bots) if LAST != SECOND else [])  # spread over those with the same game mode
    check("everyone is rescued", len(kept) == 8, f"{len(kept)}/8, {[b.dead for b in crowd.bots if b.dead]}")
    taken = 0
    for s, _ in strangers:
        try:
            while True: taken += s.recv(65535)[4:].startswith(b"loadingnewmap")
        except OSError: pass
    check("nobody else is", taken == 0, f"{taken} strangers were told to follow")


def damaged(qport):
    """Something like a packet of the game."""
    known = [b"getinfo x", b"getstatus x", b"getchallenge 0", b"connect \"\\name\\x\\qport\\1\"", b"stats\0" + struct.pack("<HB", qport & 0xFFFF, 1) + bytes(100), b"v\0" + struct.pack("<H", qport & 0xFFFF), b"rcon x status", b"ping", b"disconnect", b"ipAuthorize", b"steamauth"]
    data = bytearray(OOB + random.choice(known) if random.random() < 0.6 else struct.pack("<IHBiI", random.getrandbits(32), random.choice((qport & 0xFFFF, random.getrandbits(16))), 7, random.getrandbits(31), random.getrandbits(32)) + random.randbytes(random.randrange(60)))
    match random.randrange(5):
        case 0: del data[random.randrange(len(data) + 1):]
        case 1: data += random.randbytes(random.choice((1, 50, 1300, 9000, 60000)))
        case 2:
            for _ in range(random.randrange(1, 6)): data[random.randrange(len(data))] = random.getrandbits(8)
        case 3: data = bytearray(random.randbytes(random.randrange(100)))
    return bytes(data)


def packets():
    """Damaged packets from strangers."""
    join(6); socks = [sender(f"127.77.0.{i + 1}") for i in range(40)]; stop = threading.Event(); sent = [0]
    def send():
        while not stop.is_set():
            random.choice(socks).sendto(damaged(random.choice(crowd.bots).qport), PROXY); sent[0] += 1; time.sleep(0.0005)
    t = threading.Thread(target=send); t.start()
    try: crowd.run(25)
    finally: stop.set(); t.join()
    crowd.run(1); kept = playing(A, crowd.bots); gap = max(b.longest_gap for b in crowd.bots)
    check("players play on", len(kept) == 6 and gap < 1, f"{len(kept)}/6, silent for {gap:.2f}s, {sent[0]} packets")


def shout(sock, seconds, sent):
    end = time.time() + seconds
    while time.time() < end:
        for _ in range(10):
            try: sock.send(random.choice((OOB + b"getchallenge 0", OOB + b"connect x", OOB + b"ping"))); sent.value += 1
            except OSError: pass
        time.sleep(0.0005)


def player():
    """Someone in the game sends as much as they can."""
    join(6); bad, others = crowd.bots[0], crowd.bots[1:]; sent = multiprocessing.Value("i", 0)
    flood = multiprocessing.Process(target=shout, args=(bad.sock, 10, sent)); flood.start(); crowd.run(11); flood.join()
    kept = playing(A, others); gap = max(b.longest_gap for b in others)
    check("the others play on", len(kept) == 5 and gap < 0.5, f"{len(kept)}/5, silent for {gap:.2f}s, {sent.value // 10}/s")


begin, was = time.time(), started()
try: {"admin": admin, "names": names, "claims": claims, "packets": packets, "player": player}[case]()
finally:
    for q in imported:
        for a in (A, B):
            try: ask(a, "release", q)
            except OSError: pass
check("the proxy never stopped", started() == was, f"{was} -> {started()}")
errors = [l for l in logged(begin) if any(w in l for w in ("fail:", "crit:", "Exception", "forwarding"))]; check("and has no complaints", not errors, errors[:3])
print("INFO log lines", len(logged(begin)))
print("PASS" if not failures else f"FAIL {failures}"); sys.exit(failures > 0)
