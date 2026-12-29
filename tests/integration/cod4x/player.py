"""An emulated Call of Duty 4 player (CoD4x), put into the game by an agent as a move would.

Like a real one it only takes a map after the server has told it to load one, and has a second channel,
over which it gets the map.
"""
import re, socket, struct, time
from bot_player import Writer, command_hash, deflate, inflate, scramble
from fake_player import ask as _ask
from link import only_for

O, ZOMBIES, STACK, GATEWAY, IW4MADMIN = 400, False, "plucod4", "172.16.253.1", "172.16.253.110:1624"
SERVERS = {30271: "172.16.253.11", 30272: "172.16.253.12"}  # agents, by the number the tests know them by
if __name__ == "player": only_for("cod4", "cc-cod4")
ALPHA, BRAVO = (30261, 30271), (30262, 30272)
HIGH = range(33000, 65000)
MAPS = {"alpha": "mp_crash\nwar", "bravo": "mp_strike\nwar"}
# From engine.h: the blocks that move with a player.
USERINFO, CHALLENGE, ENTITY, STATS, STATS_END = 0x384, 0x20B98, 0x20FC0, 0xA33A1, 0xA53A8
OOB, SECOND, PIECE = b"\xff" * 4, 0xFFFFFFF0, 1300


def ask(port, command, arg="-", payload=b""): return _ask(28970, command, arg, payload, host=SERVERS[port])


SPECTATORS_ARE_A_TEAM = False  # for chat, which the game sends to everyone
NAME_AT = 5  # which column of a status
NOTICED_WITHIN = 11  # seconds until the proxy is sure that a server is gone. Here the whole address goes silent, where elsewhere this machine turns connections away
def game_address(server): return SERVERS[server[1]], 28960


def blob(qport, server_id, name, out=500, inc=900, emulated=True):
    connection = bytearray(ENTITY - USERINFO); info = rf"\name\{name}\rate\25000\snaps\20\xnaddr\0a0a0a0a\password\x\cl_voice\0\protocol\21\qport\{qport}".encode(); connection[:len(info)] = info
    struct.pack_into("<i", connection, CHALLENGE - USERINFO, qport * 7)
    stats = bytearray(STATS_END - STATS); stats[0] = 1; stats[200:260] = b"\1" * 60  # they are in, and not empty, which gets people kicked
    body = struct.pack("<5i", out, inc, 0, qport, server_id) + struct.pack("<iiHHi4s12x", 4, 0, 9, 0, 0, socket.inet_aton(GATEWAY)) + struct.pack("<3i", 0, 0, 0) + bytes(8 * 1204)
    body += struct.pack("<8si", b"21.1", 21) + struct.pack("<5Q3i", 0, 0, 0, 0, 2310346613000000000 + qport, 0, 0, 0) + name.encode().ljust(0x34, b"\0") + bytes(connection) + bytes(33) + bytes(stats)
    body += bytes(-len(body) % 4); return struct.pack("<3i24s", 0x31583443, len(body) + 36, emulated, b"" if emulated else b"127.0.0.1:1") + body


class Player:
    def __init__(s, qport, port, server_id, out=500, inc=900):
        s.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.go(port); s.qport, s.server_id, s.sequence, s.ack, s.challenge = qport, server_id, inc + 1, out - 1, qport * 7
        s.reliable, s.commands, s.sent, s.server_ack = 0, {0: b""}, {0: b""}, 0  # what it has of the server's text commands, and has sent
        s.parts, s.states, s.log, s.packets, s.unreadable = {}, 0, [], 0, 0
        s.feed, s.told, s.surprises, s.map_id, s.config = None, None, 0, None, 0; s.clock, s.clock_at = 0, time.time()  # the server's, from what it sends
        s.steam, s.next_piece, s.pieces, s.stream, s.to_send, s.confirmed = [], 0, {}, b"", [], 0  # the second channel

    def go(s, port): s.sock.connect((SERVERS[port + 10], 28960) if port + 10 in SERVERS else ("127.0.0.1", port)); s.sock.setblocking(False)

    def tick(s):
        w = Writer()
        for n in range(s.server_ack + 1, max(s.sent) + 1): w.bits(2, 3); w.raw(struct.pack("<i", n) + s.sent[n] + b"\0")
        if s.feed is not None and s.server_id & ~255 == s.map_id & ~255:
            t = s.clock + int((time.time() - s.clock_at) * 1000); key = command_hash(s.commands[s.reliable]) ^ s.ack ^ s.feed
            w.bits(1, 3); w.raw(b"\1"); w.bits(0, 1); w.raw(struct.pack("<i", t))  # one movement
            w.bits(1 ^ key & 1, 1); w.bits(key & 1, 1); key ^= t; w.bits(key & 1, 1); w.bits(0, 1)
            w.bits(1, 1); w.raw(struct.pack("<H", ((t * 20) ^ key) & 0xFFFF)); w.bits(0, 1); w.raw(bytes(16))  # looking around
        w.bits(3, 3); body = scramble(deflate(bytes(w.data)), (s.server_id ^ s.challenge ^ s.ack) & 255, s.commands[s.reliable])
        s.sock.send(struct.pack("<IHiiii", s.sequence, s.qport & 0xFFFF, s.server_id, s.ack, s.reliable, s.config) + body); s.sequence += 1
        if s.to_send: s.second()

    def second(s):
        """Confirms what has come over the second channel, with something of its own if there is."""
        number, data = (s.confirmed, s.to_send[0]) if s.to_send else (-1, b"")
        s.sock.send(struct.pack("<IHiiBBHH", SECOND, s.qport & 0xFFFF, number, s.next_piece, 0, 0, 20, len(data)) + data)

    def type(s, text, times): s.sent[max(s.sent) + 1] = text.encode(); [(s.tick(), time.sleep(.02)) for _ in range(times)]
    def header(s, ahead): return struct.pack("<IHiiii", s.sequence + ahead, s.qport & 0xFFFF, s.server_id, s.ack, s.reliable, s.config)
    def synchronise(s, engine): pass  # it has read what the server said

    def read(s):
        while True:
            try: p = s.sock.recv(65535)
            except (BlockingIOError, ConnectionRefusedError): return
            if p[:4] == OOB: s.log.append(p[4:60]); continue
            raw, = struct.unpack_from("<I", p); s.packets += 1
            if raw == SECOND: s.take_piece(p); continue
            seq = raw & 0x7FFFFFFF
            if seq <= s.ack: continue
            if raw >> 31:
                start, length = struct.unpack_from("<IH", p, 4); parts = s.parts.setdefault(seq, {}); parts[start] = p[10:10 + length]
                if length == PIECE: continue
                message = b"".join(parts[k] for k in sorted(parts))
                if len(message) != start + length: continue
            else: message = p[4:]
            s.parts.clear(); s.ack = seq; s.message(seq, message)

    def take_piece(s, p):
        number, confirmed, _, ranges = struct.unpack_from("<iiBB", p, 6); at = 16 + 4 * ranges; _, length = struct.unpack_from("<HH", p, at)
        while s.to_send and confirmed > s.confirmed: s.to_send.pop(0); s.confirmed += 1
        if number >= s.next_piece: s.pieces[number] = p[at + 4:at + 4 + length]
        while s.next_piece in s.pieces: s.stream += s.pieces.pop(s.next_piece); s.next_piece += 1
        if number >= 0: s.second()
        while len(s.stream) >= 4 and len(s.stream) >= 4 + (size := struct.unpack_from("<i", s.stream)[0]): body, s.stream = s.stream[4:4 + size], s.stream[4 + size:]; s.large(body)

    def large(s, body):
        kind, = struct.unpack_from("<i", body)
        if kind == 9: s.to_send.append(struct.pack("<iiB", 5, 9, 0))  # statistics: it has none
        if kind == 8 and body[12:16] == bytes(4): s.steam.append(body[16:].split(b"\0")[0])  # what to do about Steam. It has none, so the servers must not either
        if kind != 1: return
        s.reliable, = struct.unpack_from("<i", body, 5); s.commands.setdefault(s.reliable, b""); s.config, _, s.feed, _ = struct.unpack("<4i", body[-16:])
        s.map_id = int(re.search(rb"\\sv_serverid\\(-?\d+)", body)[1]); s.states += 1; s.surprises += not s.told; s.told = None; s.clock, s.clock_at = 0, time.time(); s.log.append(f"map state of {len(body)} bytes".encode())

    def message(s, seq, message):
        if len(message) < 5: return
        s.server_ack, = struct.unpack_from("<i", message)
        body = bytes(inflate(scramble(message[4:], (seq ^ s.challenge) & 255, s.sent.get(s.server_ack, b"")))); at = 0
        while at < len(body) and body[at] == 4:  # text commands come first
            number, = struct.unpack_from("<i", body, at + 1); end = body.find(b"\0", at + 5); text = body[at + 5:end]; at = end + 1
            if number == s.reliable + 1:
                s.reliable = number; s.commands[number] = text; s.commands.pop(number - 200, None)
                if m := re.match(rb'l "(\w+)" "(\w+)"', text): s.told = m; s.feed = None; s.log.append(b"loadingnewmap\n" + m[1] + b"\n" + m[2])
            elif number > s.reliable: s.unreadable += 1; s.log.append(b"missed a command")
        if at + 5 <= len(body) and body[at] == 6: s.clock, = struct.unpack_from("<i", body, at + 1); s.clock_at = time.time()

    def run(s, seconds, until=lambda: False):
        end = time.time() + seconds
        while time.time() < end and not until(): s.tick(); time.sleep(.02); s.read()


def me(server, q):
    m = re.search(rf"\| slot=(\d+) state=(\d) qport={q} out=(\d+) in=(\d+) client_server_id=(\w+) reliable=(\d+)/(\d+)", ask(server[1], "status")[1]); m = m and dict(zip("slot state out in id rel ack".split(), m.groups()))
    if m: m["state"] = {"2": "3", "3": "4", "4": "5"}.get(m["state"], m["state"])  # numbered as in the other games
    return m
def ident(server): return int(re.search(r"server_id=(\w+)", ask(server[1], "status")[1])[1], 16)
