"""Can one Black Ops server take a player over from another, mid-game?

An emulated player, straight to the servers of deploy/test/t5, without the proxy. Run it in that folder with
the .env loaded and tests/integration/support on PYTHONPATH. A header with nothing after it crashes T5, so every
packet has a body.
"""
import random, re, socket, struct, sys, time
from fake_player import ask
ALPHA, BRAVO = (29561, 29571), (29562, 29572); GATEWAY = "172.16.245.1"
USERINFO, ENTITY, STATS, RESERVED = 0x718, 0x556C, 0x5CE49, 0x7C2E0
def blob(qport, server_id, name, out=500, inc=900):
    connection = bytearray(ENTITY - USERINFO); info = rf"\name\{name}\rate\25000\snaps\20\protocol\1046\qport\{qport}".encode(); connection[:len(info)] = info
    stats = bytearray(RESERVED - STATS); struct.pack_into("<ii", stats, 0x7C278 - STATS, -1, 0xF)
    body = struct.pack("<7i", out, inc, 0, qport, server_id, 10_000_000 + qport, 0) + struct.pack("<4s4sH6x", b"\4\0\0\0", socket.inet_aton(GATEWAY), 9) + bytes(connection) + bytes(stats)
    body += bytes(-(len(body)) % 4); return struct.pack("<3i24x", 0x31433554, len(body) + 36, 1) + body
class Player:
    def __init__(s, qport, port, server_id, out=500, inc=900):
        s.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.go(port); s.qport, s.server_id, s.sequence, s.ack, s.reliable = qport, server_id, inc + 1, out - 1, 0; s.parts, s.states, s.log, s.packets = {}, 0, [], 0
    def go(s, port): s.sock.connect(("127.0.0.1", port)); s.sock.setblocking(False)
    def tick(s): s.sock.send(struct.pack("<IHBii", s.sequence, s.qport & 0xFFFF, s.server_id & 255, s.ack, s.reliable) + b"\0\3"); s.sequence += 1  # raw, and nothing to say
    def read(s):
        while True:
            try: p = s.sock.recv(65535)
            except (BlockingIOError, ConnectionRefusedError): return
            if p[:4] == b"\xff" * 4: s.log.append(p[4:60]); continue
            raw, = struct.unpack_from("<I", p); seq = raw & 0x1FFFFFFF; s.packets += 1
            if raw >> 31:
                index, last, size, length = struct.unpack_from("<BBHH", p, 4); parts = s.parts.setdefault(seq, set()); parts.add(index)
                if raw & 0x40000000:
                    bits = [sum(1 << b for b in range(32) if w * 32 + b in parts) for w in range(4)]
                    s.sock.send(struct.pack("<IHBBHH4I", seq | 0xA0000000, s.qport & 0xFFFF, index, last, size, length, *bits))
                if len(parts) == last + 1 and seq > s.ack: s.ack = seq; s.states += 1; s.log.append(f"map state of {last * size + length} bytes".encode())
            elif seq > s.ack: s.ack = seq
    def run(s, seconds, until=lambda: False):
        end = time.time() + seconds
        while time.time() < end and not until(): s.tick(); time.sleep(.02); s.read()
def me(server, q):
    m = re.search(rf"\| slot=(\d+) state=(\d) qport={q} out=(\d+) in=(\d+) client_server_id=(\w+) reliable=(\d+)/(\d+)", ask(server[1], "status")[1]); return m and dict(zip("slot state out in id rel ack".split(), m.groups()))
def ident(server): return int(re.search(r"server_id=(\w+)", ask(server[1], "status")[1])[1], 16)
q = random.randrange(1000, 30000); print("alpha:", ask(ALPHA[1], "status")[:2]); print("bravo:", ask(BRAVO[1], "status")[:2])
def enter(p, server):
    p.run(10, lambda: p.states > p.seen); print("  map state:", p.states > p.seen, p.log[-3:], me(server, q)); p.server_id = ident(server); m = me(server, q); p.reliable = int(m["rel"]) if m else 0; p.run(1); p.server_id ^= 8; p.run(.5); p.server_id ^= 8; p.run(2); m = me(server, q); print("  then:", m); return bool(m) and m["state"] == "5"
print("import:", ask(ALPHA[1], "import", payload=blob(q, 7, "Traveller"))[:2]); p = Player(q, ALPHA[0], 7); p.seen = 0
one = enter(p, ALPHA); print("PASS" if one else "FAIL", "in the game on alpha")
p.run(5); before = me(ALPHA, q); n = p.packets; print("roster:", ask(ALPHA[1], "roster")[2])
ok, text, state = ask(ALPHA[1], "export", str(q)); print("export:", ok, text, len(state))
p.seen = p.states; ok2, text2, _ = ask(BRAVO[1], "import", payload=state); print("import:", ok2, text2); p.go(BRAVO[0]); two = enter(p, BRAVO); print("release:", ask(ALPHA[1], "release", str(q))[:2]); p.run(5); after = me(BRAVO, q)
print("before", before, "\nafter ", after); print("PASS" if two and after["state"] == "5" and int(after["out"]) > int(before["out"]) else "FAIL", "taken over by bravo mid-game"); print("roster:", ask(BRAVO[1], "roster")[1:])
ask(BRAVO[1], "release", str(q))
