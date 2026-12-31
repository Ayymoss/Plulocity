"""An emulated Black Ops player, in multiplayer or zombies, put into the game by an agent as a move would."""
import os, re, socket, struct, time
from fake_player import ask
from place import PROXY
ALPHA, BRAVO = (29561, 29571), (29562, 29572); GATEWAY = "172.16.245.1"
ZOMBIES = os.environ.get("STACK_GAME") == "t5sp"
# From each game's engine.h: carried_magic, where the blocks that move with a player begin and end, and what in them says that all statistics have arrived.
MAGIC, USERINFO, ENTITY, STATS, RESERVED, ARRIVED = (0x315A3554, 0x71C, 0x11370, 0x3E9D5, 0x406C0, (0x3EE60, 1, 0)) if ZOMBIES else (0x31433554, 0x718, 0x556C, 0x5CE49, 0x7C2E0, (0x7C278, -1, 0xF))
ACTIVE = "4" if ZOMBIES else "5"
def blob(qport, server_id, name, out=500, inc=900, emulated=True, stats_in=True, address=None, checked=True):  # not emulated: counted as a person, whose login was checked, as the network asks of them. Only where nothing can be listed
    connection = bytearray(ENTITY - USERINFO); info = rf"\name\{name}\rate\25000\snaps\20\xnaddr\0a0a0a0a\password\x\cl_voice\1\protocol\1046\qport\{qport}".encode(); connection[:len(info)] = info
    stats = bytearray(RESERVED - STATS); stats_in and struct.pack_into("<ii", stats, ARRIVED[0] - STATS, *ARRIVED[1:])
    body = struct.pack("<7i", out, inc, 0, qport, server_id, 10_000_000 + qport, 0) + struct.pack("<4s4sH6x", b"\4\0\0\0", socket.inet_aton(GATEWAY), 9) + bytes(connection) + bytes(stats)
    body += bytes(-(len(body)) % 4); return struct.pack("<3i24s", MAGIC, len(body) + 36, 1 if emulated else 2 * checked, b"" if emulated else (address or PROXY[0] + ":1").encode()) + body
class Player:
    def __init__(s, qport, port, server_id, out=500, inc=900):
        s.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.go(port); s.qport, s.server_id, s.sequence, s.ack, s.reliable = qport, server_id, inc + 1, out - 1, 0; s.parts, s.states, s.log, s.packets = {}, 0, [], 0; s.expects_map = False
    def go(s, port): s.sock.connect(("127.0.0.1", port)); s.sock.setblocking(False)
    def tick(s): s.sock.send(struct.pack("<IHBii", s.sequence, s.qport & 0xFFFF, s.server_id & 255, s.ack, s.confirmed()) + b"\0\3"); s.sequence += 1  # raw, and nothing to say
    def confirmed(s): return struct.unpack("<i", struct.pack("<I", s.reliable | (10 if s.states else 7) << 28))[0] if ZOMBIES else s.reliable  # zombies also say how far they have loaded
    def read(s):
        while True:
            try: p = s.sock.recv(65535)
            except (BlockingIOError, ConnectionRefusedError): return
            if p[:4] == b"\xff" * 4: s.log.append(p[4:60]); s.expects_map |= p[4:].startswith(b"loadingnewmap"); continue
            raw, = struct.unpack_from("<I", p); seq = raw & 0x1FFFFFFF; s.packets += 1
            if raw >> 31:
                index, last, size, length = struct.unpack_from("<BBHH", p, 4); parts = s.parts.setdefault(seq, set()); parts.add(index)
                if raw & 0x40000000:
                    bits = [sum(1 << b for b in range(32) if w * 32 + b in parts) for w in range(4)]
                    s.sock.send(struct.pack("<IHBBHH4I", seq | 0xA0000000, s.qport & 0xFFFF, index, last, size, length, *bits))
                if len(parts) == last + 1 and seq > s.ack:
                    # Its messages cannot be read here. The first large one after being told to load a map is the map, which can be small if nobody else is on. Without that, only one that no other can be as large as.
                    s.ack = seq; s.states += s.expects_map or last > 3; s.expects_map = False; s.log.append(f"map state of {last * size + length} bytes".encode())
            elif seq > s.ack: s.ack = seq
    def run(s, seconds, until=lambda: False):
        end = time.time() + seconds
        while time.time() < end and not until(): s.tick(); time.sleep(.02); s.read()
def me(server, q):
    m = re.search(rf"\| slot=(\d+) state=(\d) qport={q} out=(\d+) in=(\d+) client_server_id=(\w+) reliable=(\d+)/(\d+)", ask(server[1], "status")[1]); return m and dict(zip("slot state out in id rel ack".split(), m.groups()))
def ident(server): return int(re.search(r"server_id=(\w+)", ask(server[1], "status")[1])[1], 16)
