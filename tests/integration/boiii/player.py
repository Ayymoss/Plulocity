"""An emulated Black Ops III player (Ezz BOIII). Messages go through a layer of their own, which names accounts and numbers everything itself."""
import json, os, random, re, socket, struct, time, zlib
from fake_player import ask as _ask
from link import only_for

SYMBOLS = {v: int(k) for k, v in json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "huffman.json"))).items()}
O, ZOMBIES, STACK, GATEWAY, IW4MADMIN = 600, os.environ.get("ZOMBIES") == "1", "plut7", "172.16.244.1", "172.16.244.110:1624"
AGENTS = {30471: "172.16.244.11", 30472: "172.16.244.12"}  # by the number the tests know them by
if __name__ == "player": only_for("boiii")
ALPHA, BRAVO = (30461, 30471), (30462, 30472)
HOSTS = {30461: ("172.16.244.11", 28960), 30462: ("172.16.244.12", 28960)}
if "THROWAWAY" in os.environ: GATEWAY, STACK, AGENTS, HOSTS = "127.0.0.1", os.environ["THROWAWAY"], {}, {}  # all at one address, with ports of their own
HIGH = range(1000, 30000)  # it goes by accounts instead
COUNTS = False  # its servers do not say who is on when asked
MAPS = {"alpha": "zm_zod\nzclassic", "bravo": "zm_zod\nzclassic"} if ZOMBIES else {"alpha": "mp_biodome\ntdm", "bravo": "mp_sector\ntdm"}
SPECTATORS_ARE_A_TEAM = True  # for chat
TELLS_SETTINGS = False  # there is nothing players send of them
CHAT_LINE = "chat;0"  # how the log starts one
NAME_AT = 4  # which column of a status
NOTICED_WITHIN = 11  # seconds until the proxy is sure that a server is gone. Here the whole address goes silent, where elsewhere this machine turns connections away
OOB = b"\xff" * 4
ANY_SERVER = 0xDEADFA11  # clients name the server they mean, or this
# From engine.h: the blocks that move with a player.
TEXT, ENTITY, NAME, XUID, TYPING, STATS, ARRIVED, STATS_END = 0x828, 0x5598, 0x55A0, 0x55D0, 0x55E0, 0xBB368, 0xE0B78, 0xE0B7C


def ask(port, command, arg="-", payload=b""): return _ask(28970, command, arg, payload, host=AGENTS[port]) if AGENTS else _ask(port, command, arg, payload)
def game_address(server): return HOSTS.get(server[0], ("127.0.0.1", server[0]))
def account(number): return number if number > 1 << 32 else 0x110000100000000 + 10_000_000 + number


def blob(number, server_id, name, out=500, inc=900, emulated=True):
    identity = bytearray(TYPING - NAME); identity[:len(name)] = name.encode(); struct.pack_into("<Q", identity, XUID - NAME, account(number))
    stats = bytearray(STATS_END - STATS); struct.pack_into("<I", stats, 0, 1 << 6 | 1 << 10); struct.pack_into("<i", stats, ARRIVED - STATS, 1)
    body = struct.pack("<5iHH", out, inc, number, server_id, 25000, 1, 0) + socket.inet_aton(GATEWAY) + struct.pack("<HHii", 9, 0, 3, 0) + bytes(ENTITY - TEXT) + bytes(identity) + bytes(stats); body += bytes(-len(body) % 4)
    return struct.pack("<3i24s", 0x33333754, len(body) + 36, emulated, b"" if emulated else b"127.0.0.1:1") + body


def inflate(data):
    out, code = bytearray(), ""
    for b in data:
        for i in range(8):
            code += "1" if b >> i & 1 else "0"
            if code in SYMBOLS: out.append(SYMBOLS[code]); code = ""
    return bytes(out)


class Player:
    def __init__(s, number, port, server_id, out=500, inc=900):
        s.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.go(port); s.login_number, s.qport, s.server_id, s.sequence, s.ack = number, account(number), server_id, inc + 1, out - 1
        s.reliable, s.sent, s.server_ack = 0, {0: b""}, 0  # what it has of the server's text commands, and has sent
        s.newest, s.parts, s.states, s.log, s.packets, s.unreadable, s.old, s.commands = (1, 1), {}, 0, [], 0, 0, 0, {}

    def go(s, port): s.sock.connect(HOSTS.get(port, ("127.0.0.1", port))); s.sock.setblocking(False)

    def tick(s):
        said = b"".join(b"\2" + struct.pack("<i", n) + s.sent[n] + b"\0" for n in range(s.server_ack + 1, max(s.sent) + 1))
        s.sock.send(s.packet(s.sequence, struct.pack("<BiiB", s.server_id & 255, s.ack, s.reliable, 0) + said + b"\3")); s.sequence += 1

    def packet(s, sequence, message): return b"\x40\xe0" + struct.pack("<QQBHIBBH", ANY_SERVER, s.qport, 1, 1, sequence, 0, 1, len(message)) + message
    def header(s, ahead): return s.packet(s.sequence + ahead, struct.pack("<Bii", s.server_id & 255, s.ack, s.reliable))
    def type(s, text, times): s.sent[max(s.sent) + 1] = text.encode(); [(s.tick(), time.sleep(.02)) for _ in range(times)]
    def synchronise(s, engine): pass  # it has read what the server said

    def read(s):
        while True:
            try: p = s.sock.recv(65535)
            except (BlockingIOError, ConnectionRefusedError): return
            p = p if p[:4] == OOB else p[1:]  # who it is from
            if p[:4] == OOB: s.log.append(p[4:60]); continue
            if p[:1] != b"\xe0": continue
            s.packets += 1; at = 17
            while at < len(p):
                kind = p[at]; at += 1
                if kind >> 7:
                    at += 4 if kind >> 6 == 3 else 20; continue
                session, number, index, count, length = struct.unpack_from("<HIBBH", p, at); at += 10; piece = p[at:at + length]; at += length
                if kind & 63: continue  # not about the game
                which = (session, number)
                # Only what is newer than the last, by session first. The same rule as the client's.
                if which < s.newest and not kind & 0x40: s.old += 1; continue
                parts = s.parts.setdefault(which, {}); parts[index] = piece
                if kind & 0x40: s.sock.send(b"\x40\xe0" + struct.pack("<QQBI", ANY_SERVER, s.qport, 0x80 | kind & 63, number) + sum(1 << i for i in parts).to_bytes(16, "little"))
                if len(parts) < count or which <= s.newest: continue
                s.newest = which; message = b"".join(parts[i] for i in range(count)); s.parts = {k: v for k, v in s.parts.items() if k >= which}; s.message(message)

    def message(s, message):
        s.ack, s.server_ack, size, kind = struct.unpack_from("<iiHB", message); body = message[11:10 + size]; at = 0
        body = body if kind == 0 else inflate(body) if kind == 1 else zlib.decompressobj(-13).decompress(body)
        while at < len(body):
            kind = body[at]; at += 1
            if kind == 0x0A:
                number, = struct.unpack_from("<i", body, at); at_text = at + 4; end = body.find(b"\0", at + 4); at = end + 1
                if number == s.reliable + 1: s.reliable = number; s.commands[number] = body[at_text:end]
                elif number > s.reliable: s.unreadable += 1; s.log.append(b"missed a command")
            elif kind == 1: s.reliable, = struct.unpack_from("<i", body, at); s.states += 1; s.log.append(f"map state of {len(message)} bytes".encode()); return
            else: return

    def run(s, seconds, until=lambda: False):
        end = time.time() + seconds
        while time.time() < end and not until(): s.tick(); time.sleep(.02); s.read()


def me(server, q):
    m = re.search(rf"\| slot=(\d+) state=(\d) qport={account(q)} out=(\d+) in=(\d+) client_server_id=(\w+) reliable=(\d+)/(\d+)", ask(server[1], "status")[1]); return m and dict(zip("slot state out in id rel ack".split(), m.groups()))
def ident(server): return int(re.search(r"server_id=(\w+)", ask(server[1], "status")[1])[1], 16)


def special(crowd, p, query, events, check):
    """Its clients ask for the server's lobby first, and their console keeps commands to itself, so they go through the chat."""
    check(query(b"lobbyJoin match 0a0a") == OOB + b"lobbyGame match", "sent on without a lobby"); check(not query(b"lobbyJoin 0123 0a0a"), "but nobody's own one")
    seen, ran = len(events("PlayerChat")), len(events("ScriptMessage")); crowd.type(p, "chat 0 /probe echo"); crowd.run(2)
    check(len(events("ScriptMessage")) > ran, "a command from the chat runs"); check(len(events("PlayerChat")) == seen, "and nobody sees it")
    # Players put a slash before commands of IW4MAdmin to keep them out of the chat. It has to get those as they are.
    crowd.type(p, "chat 0 /!setpassword example"); crowd.run(1); check(any("/!setpassword example" in e for e in events("PlayerChat")), "but not what is for another tool")
    crowd.type(p, "chat 0 /server list"); crowd.run(2); check(any(c.startswith(b'v "18446744073709551615 0 0 ') and b"alpha" in c for c in p.commands.values()), "what the proxy says is in the chat, not among the kills")
