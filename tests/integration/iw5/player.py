"""An emulated Modern Warfare 3 player, put into the game by an agent as a move would.

Its messages are compressed, then scrambled with the login's challenge and the last text the other side
confirmed, so unlike the Black Ops players it has to read what it gets.
"""
import json, os, re, socket, struct, time, zlib
from bot_player import Statistics, Writer, scramble
from fake_player import ask
from link import only_for

HERE = os.path.dirname(os.path.abspath(__file__))
CODES = {int(k): v for k, v in json.load(open(os.path.join(HERE, "huffman.json"))).items()}
SYMBOLS = {v: k for k, v in CODES.items()}
O, ZOMBIES, STACK, GATEWAY = 300, False, "pluiw5", "172.16.252.1"
if "THROWAWAY" in os.environ: GATEWAY, STACK = "127.0.0.1", os.environ["THROWAWAY"]
if __name__ == "player": only_for("iw5")
ALPHA, BRAVO = (30161, 30171), (30162, 30172); IW4MADMIN = "127.0.0.1:1630"
COUNTS = False  # its servers do not say who is on when asked
MAPS = {"alpha": "mp_dome\nwar", "bravo": "mp_hardhat\nwar"}
# From engine.h: where the blocks that move with a player begin and end, and what in them says that all statistics have arrived.
USERINFO, CHALLENGE, ENTITY, NAME, TYPING, LOGIN, SCRIPT_ID, STATS, ARRIVED, XUID, STATS_END = 0x670, 0x20E88, 0x21428, 0x2142C, 0x21468, 0x41CA0, 0x41CB2, 0x41CBC, 0x452BE, 0x452C8, 0x452D0
PIECE = 0x4DE
STATISTICS = 10  # pieces
COMMAND, LONG_COMMAND, MAP = 2, 3, 0  # what the parts of a server's message start with
HOSTS = {}  # for servers that have their own address, by port
OOB = b"\xff" * 4


def account(number): return f"{0x110000100000000 + number:016x}"  # as the agent reports whose it is
SPECTATORS_ARE_A_TEAM = True  # for chat
NAME_AT = 5  # which column of a status
NOTICED_WITHIN = 4  # seconds until the proxy is sure that a server is gone
def game_address(server): return "127.0.0.1", server[0]


def blob(qport, server_id, name, out=500, inc=900, emulated=True):
    connection = bytearray(ENTITY - USERINFO); info = rf"\name\{name}\rate\25000\snaps\20\xnaddr\0a0a0a0a\password\x\protocol\20604\qport\{qport}\xuid\{10_000_000 + qport:016x}".encode(); connection[:len(info)] = info
    struct.pack_into("<i", connection, CHALLENGE - USERINFO, qport * 7)
    identity = bytearray(TYPING - NAME); identity[:len(name)] = name.encode()
    stats = bytearray(STATS_END - STATS); struct.pack_into("<H", stats, ARRIVED - STATS, 0x3FF); struct.pack_into("<Q", stats, XUID - STATS, 10_000_000 + qport)
    body = struct.pack("<5i", out, inc, 0, qport, server_id) + struct.pack("<i4sH14x", 4, socket.inet_aton(GATEWAY), 9) + bytes(connection) + bytes(identity) + f"{0x110000100000000 + 10_000_000 + qport:016x}".encode().ljust(SCRIPT_ID - LOGIN, b"\0") + bytes(stats)
    body += bytes(-len(body) % 4); return struct.pack("<3i24s", 0x31355749, len(body) + 36, emulated, b"" if emulated else b"127.0.0.1:1") + body


def deflate(data):
    bits = "".join(CODES[b] for b in data); bits += "0" * (-len(bits) % 8)
    return int(bits[::-1], 2).to_bytes(len(bits) // 8, "little") if bits else b""


def inflate(data):
    out, code = bytearray(), ""
    for b in data:
        for i in range(8):
            code += "1" if b >> i & 1 else "0"
            if code in SYMBOLS: out.append(SYMBOLS[code]); code = ""
    return bytes(out)


def understood(text):
    """The real client takes no notice of a map change in the older games' form. Theirs is what the tests look for."""
    if not text.startswith(b"loadingnewmap"): return text
    told = re.fullmatch(rb'loadingnewmap "(\w+)" "(\w+)" "" 0\0', text)
    return b"loadingnewmap\n" + told[1] + b"\n" + told[2] if told else b"ignored " + text


class Player:
    def __init__(s, qport, port, server_id, out=500, inc=900):
        s.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.go(port); s.qport, s.server_id, s.sequence, s.ack, s.challenge = qport, server_id, inc + 1, out - 1, qport * 7
        s.reliable, s.commands, s.sent, s.server_ack = 0, {0: b""}, {0: b""}, 0  # what it has of the server's text commands, and has sent
        s.parts, s.states, s.log, s.packets, s.unreadable = {}, 0, [], 0, 0
        s.statistics = Statistics(lambda p: s.sock.send(p), qport, STATISTICS, 1240)  # after a map change of their own server

    def go(s, port): s.sock.connect(HOSTS.get(port, ("127.0.0.1", port))); s.sock.setblocking(False)

    def tick(s):
        s.statistics.tick(time.time()); w = Writer()
        for n in range(s.server_ack + 1, max(s.sent) + 1): w.bits(2, 3); w.raw(struct.pack("<i", n) + s.sent[n] + b"\0")
        w.bits(3, 3); s.send(bytes(w.data))  # nothing more to say

    def send(s, message):
        body = scramble(deflate(message), (s.server_id ^ s.challenge ^ s.ack) & 255, s.commands[s.reliable])
        s.sock.send(struct.pack("<IHBii", s.sequence, s.qport & 0xFFFF, s.server_id & 255, s.ack, s.reliable) + body); s.sequence += 1

    def type(s, text, times): s.sent[max(s.sent) + 1] = text.encode(); [(s.tick(), time.sleep(.02)) for _ in range(times)]
    def header(s, ahead): return struct.pack("<IHBii", s.sequence + ahead, s.qport & 0xFFFF, s.server_id & 255, s.ack, s.reliable)
    def synchronise(s, engine): pass  # it has read what the server said

    def read(s):
        while True:
            try: p = s.sock.recv(65535)
            except (BlockingIOError, ConnectionRefusedError): return
            if p[:4] == OOB: s.statistics.hear(p[4:]); s.log.append(understood(p[4:60])); continue
            raw, = struct.unpack_from("<I", p); seq = raw & 0x7FFFFFFF; s.packets += 1
            if seq <= s.ack: continue
            if raw >> 31:
                start, length = struct.unpack_from("<IH", p, 4); parts = s.parts.setdefault(seq, {}); parts[start] = p[10:10 + length]
                if length == PIECE: continue
                message = b"".join(parts[k] for k in sorted(parts))
                if len(message) != start + length: continue
            else: message = p[4:]
            s.parts.clear(); s.ack = seq; s.message(seq, message)

    def message(s, seq, message):
        if len(message) < 5: return
        first, = struct.unpack_from("<I", message); s.server_ack = first & 0x7FFFFFFF
        body = scramble(message[4:], (seq ^ s.challenge) & 255, s.sent.get(s.server_ack, b"")); at = 0
        body = zlib.decompressobj().decompress(body) if first >> 31 else inflate(body)  # large ones are compressed the ordinary way
        while at < len(body):
            kind = body[at]; at += 1
            if kind in (COMMAND, LONG_COMMAND):  # a text command, or a long one with its length
                if at + 6 > len(body): return
                number, = struct.unpack_from("<i", body, at); at += 4
                if kind == LONG_COMMAND: length, = struct.unpack_from("<H", body, at); text = b"Z"; at += 2 + length
                else:
                    end = body.find(b"\0", at)
                    if end < 0: s.unreadable += 1; s.log.append(b"cannot read " + body[:40]); return
                    text = body[at:end]; at = end + 1
                if number == s.reliable + 1: s.reliable = number; s.commands[number] = text; s.commands.pop(number - 200, None)
                elif number > s.reliable: s.unreadable += 1; s.log.append(b"missed a command")
            elif kind == MAP:  # everything about the map
                s.reliable, = struct.unpack_from("<i", body, at); s.commands.setdefault(s.reliable, b""); s.states += 1; s.log.append(f"map state of {len(message)} bytes".encode()); return
            else: return

    def run(s, seconds, until=lambda: False):
        end = time.time() + seconds
        while time.time() < end and not until(): s.tick(); time.sleep(.02); s.read()


def me(server, q):
    m = re.search(rf"\| slot=(\d+) state=(\d) qport={q} out=(\d+) in=(\d+) client_server_id=(\w+) reliable=(\d+)/(\d+)", ask(server[1], "status")[1]); return m and dict(zip("slot state out in id rel ack".split(), m.groups()))
def ident(server): return int(re.search(r"server_id=(\w+)", ask(server[1], "status")[1])[1], 16)


def progress(p): return f"{p.ack + 1},{p.reliable}"  # what the proxy tells the next server about someone it rescues
