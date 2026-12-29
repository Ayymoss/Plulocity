"""An emulated player of Call of Duty, United Offensive, Call of Duty 2 or CoD2x, put into the game by an agent as a move
would. Which game comes from the stack's .env. It speaks all of the protocol, but does not mean where it moves.
"""
import json, os, re, socket, struct, time
from bot_player import Writer, scramble
from fake_player import ask as _ask
from link import only_for

GAME = os.environ.get("GAME", "")
if __name__ == "player": only_for("cod1", "coduo", "cod2", "cod2x", *(f"cc-{g}" for g in ("cod1", "coduo", "cod2", "cod2x")))
O, ZOMBIES, STACK, GATEWAY = int(os.environ["O"]), False, f"plu{GAME}", os.environ["STACK_GATEWAY"]
NET = GATEWAY.rsplit(".", 1)[0]; IW4MADMIN = f"{NET}.110:1624"
SERVERS = {O + 29871: f"{NET}.11", O + 29872: f"{NET}.12"}  # agents, by the number the tests know them by
ALPHA, BRAVO = (O + 29861, O + 29871), (O + 29862, O + 29872)
HIGH = range(33000, 65000)
MAPS = dict(zip(("alpha", "bravo"), (m + "\ntdm" for m in os.environ["MAPS"].split())))
NAME_AT, SPECTATORS_ARE_A_TEAM, NOTICED_WITHIN, OOB, PIECE = 4, True, 11, b"\xff" * 4, 1300
SECOND = GAME.startswith("cod2")  # the second generation: more of everything
# From family.h and engine.h: the block that moves with a player, and where the challenge is in it.
USERINFO, CHALLENGE, ENTITY, REST = (0xC, 0x20820, 0x20C44, 32 + 66) if SECOND else (0xC, 0x10620, 0x10A40, 36)
MAGIC = {"cod1": b"COD1", "coduo": b"COUO", "cod2": b"CO21", "cod2x": b"CO2X"}[GAME]
# How they number what a message can hold, the bits in which players say what theirs does, and where a piece of one goes.
COMMAND, MAP, BITS, PLACE = (4, 1, 3, "<IH") if SECOND else (5, 2, 2, "<HH")
with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), f"huffman_cod{2 if SECOND else 1}.json")) as f: CODES = {int(k): v for k, v in json.load(f).items()}
SYMBOLS = {v: k for k, v in CODES.items()}


def deflate(data):
    bits = "".join(CODES[b] for b in data); bits += "0" * (-len(bits) % 8)
    return int(bits[::-1], 2).to_bytes(len(bits) // 8, "little") if bits else b""


def inflate(data):
    code = ""; out = bytearray()
    for bit in "".join(f"{b:08b}"[::-1] for b in data):
        code += bit
        if code in SYMBOLS: out.append(SYMBOLS[code]); code = ""
    return bytes(out)


def ask(port, command, arg="-", payload=b""): return _ask(28970, command, arg, payload, host=SERVERS[port])
def game_address(server): return SERVERS[server[1]], 28960


def blob(qport, server_id, name, out=500, inc=900, emulated=True):
    connection = bytearray(ENTITY - USERINFO); info = rf"\name\{name}\rate\25000\snaps\20\password\x\cl_voice\0\protocol\{118 if SECOND else 6}\qport\{qport}".encode(); connection[:len(info)] = info
    struct.pack_into("<i", connection, CHALLENGE - USERINFO, qport * 7)
    body = struct.pack("<6i", out, inc, 0, qport & 0xFFFF, server_id, 10_000_000 + qport) + struct.pack("<i4sH10x", 4, socket.inet_aton(GATEWAY), 9) + bytes(connection)
    body += (name.encode().ljust(32, b"\0") + bytes(66 + 2) + struct.pack("<i", 118) + bytes(0x3123 - 0x30E8)) if SECOND else bytes(REST)
    body += bytes(-len(body) % 4); return MAGIC + struct.pack("<2i24s", len(body) + 36, emulated, b"" if emulated else b"127.0.0.1:1") + body


class Player:
    def __init__(s, qport, port, server_id, out=500, inc=900):
        s.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.go(port); s.qport, s.server_id, s.sequence, s.ack, s.challenge = qport, server_id, inc + 1, out - 1, qport * 7
        s.reliable, s.commands, s.sent, s.server_ack = 0, {0: b""}, {0: b""}, 0  # what it has of the server's text commands, and has sent
        s.parts, s.states, s.log, s.packets, s.unreadable, s.moves = {}, 0, [], 0, 0, False

    def go(s, port): s.sock.connect((SERVERS[port + 10], 28960) if port + 10 in SERVERS else ("127.0.0.1", port)); s.sock.setblocking(False)
    def header(s, ahead): return struct.pack("<IHBii", s.sequence + ahead, s.qport & 0xFFFF, s.server_id & 0xFF, s.ack, s.reliable)

    def tick(s):
        w = Writer()
        for n in range(s.server_ack + 1, max(s.sent) + 1): w.bits(2, BITS); w.raw(struct.pack("<i", n) + s.sent[n] + b"\0")
        # One movement, for the server measures the ping by them. What it says is scrambled in another way, and so means nothing.
        if s.moves: w.bits(1, BITS); w.raw(b"\1" + bytes(48))
        else: w.bits(3, BITS)
        body = scramble(deflate(bytes(w.data)), (s.server_id ^ s.challenge ^ s.ack) & 255, s.commands[s.reliable])
        s.sock.send(s.header(0) + body); s.sequence += 1

    def type(s, text, times): s.sent[max(s.sent) + 1] = text.encode(); [(s.tick(), time.sleep(.02)) for _ in range(times)]
    def synchronise(s, engine): pass  # it has read what the server said

    def read(s):
        while True:
            try: p = s.sock.recv(65535)
            except (BlockingIOError, ConnectionRefusedError): return
            if p[:4] == OOB: s.log.append(p[4:60]); continue
            raw, = struct.unpack_from("<I", p); s.packets += 1; seq = raw & 0x7FFFFFFF
            if seq <= s.ack: continue
            if raw >> 31:
                start, length = struct.unpack_from(PLACE, p, 4); at = 4 + struct.calcsize(PLACE); parts = s.parts.setdefault(seq, {}); parts[start] = p[at:at + length]
                if length == PIECE: continue
                message = b"".join(parts[k] for k in sorted(parts))
                if len(message) != start + length: continue
            else: message = p[4:]
            s.parts.clear(); s.ack = seq; s.message(seq, message)

    def message(s, seq, message):
        if len(message) < 5: return
        s.server_ack, = struct.unpack_from("<i", message)
        body = inflate(scramble(message[4:], (seq ^ s.challenge) & 255, s.sent.get(s.server_ack, b""))); at = 0
        while at < len(body) and body[at] == COMMAND:  # text commands come first
            number, = struct.unpack_from("<i", body, at + 1); end = body.find(b"\0", at + 5)
            if end < 0: s.unreadable += 1; s.log.append(b"cannot read " + body[:40]); return
            text = body[at + 5:end]; at = end + 1
            if number == s.reliable + 1: s.reliable = number; s.commands[number] = text; s.commands.pop(number - 200, None)
            elif number > s.reliable: s.unreadable += 1; s.log.append(b"missed a command")
        if at + 5 <= len(body) and body[at] == MAP:
            s.moves = True; s.reliable, = struct.unpack_from("<i", body, at + 1); s.commands.setdefault(s.reliable, b""); s.states += 1; s.log.append(f"map state of {len(body)} bytes".encode())

    def run(s, seconds, until=lambda: False):
        end = time.time() + seconds
        while time.time() < end and not until(): s.tick(); time.sleep(.02); s.read()


def me(server, q):
    m = re.search(rf"\| slot=(\d+) state=(\d) qport={q & 0xFFFF} out=(\d+) in=(\d+) client_server_id=(\w+) reliable=(\d+)/(\d+)", ask(server[1], "status")[1]); m = m and dict(zip("slot state out in id rel ack".split(), m.groups()))
    if m: m["state"] = {"2": "3", "3": "4", "4": "5"}.get(m["state"], m["state"])  # numbered as in the other games
    return m
def ident(server): return int(re.search(r"server_id=(\w+)", ask(server[1], "status")[1])[1], 16)


def progress(p): return f"{p.ack + 1},{p.reliable}"  # what the proxy tells the next server about someone it rescues
