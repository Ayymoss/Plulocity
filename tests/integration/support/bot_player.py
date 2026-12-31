"""Emulated players that follow the T4 protocol closely enough to play through the proxy, in multiplayer or zombies.

They enter the game, look around, run /server and follow switches. The login is skipped:
an agent imports a fabricated connection first. Test servers only.
"""
import itertools, json, os, re, selectors, socket, struct, time
from fake_player import ask, blob

HERE = os.path.dirname(os.path.abspath(__file__))
CODES = {int(k): v for k, v in json.load(open(os.path.join(HERE, "huffman_t4.json"))).items() if int(k) < 256}
SYMBOLS = {v: k for k, v in CODES.items()}
OOB = b"\xff" * 4

def deflate(data):
    bits = "".join(CODES[b] for b in data)
    bits += "0" * (-len(bits) % 8)
    return int(bits[::-1], 2).to_bytes(len(bits) // 8, "little") if bits else b""

def inflate(data):
    """Yields bytes one at a time, so callers can stop after the part they need."""
    code = ""
    for b in data:
        for i in range(8):
            code += "1" if b >> i & 1 else "0"
            if code in SYMBOLS:
                yield SYMBOLS[code]
                code = ""

def scramble(data, key, text):
    """The engine's XOR layer. It is its own inverse."""
    out, text, at = bytearray(data), text + b"\0\0", 0
    for i in range(len(out)):
        if not text[at]: at = 0
        key ^= (text[at] << (i & 1)) & 255
        at += 1
        out[i] ^= key
    return bytes(out)

def command_hash(text):
    total = 0
    for i, c in enumerate(text[:32]): total += (c - 256 if c > 127 else c) * (0x77 + i)
    folded = total ^ (total >> 10)
    return total ^ (folded >> 10)

class Writer:
    """Bit fields share a byte that is claimed when first needed; whole bytes go after it."""
    def __init__(self): self.data, self.bit = bytearray(), 0
    def bits(self, value, count):
        for i in range(count):
            if self.bit & 7 == 0:
                self.bit = len(self.data) * 8
                self.data.append(0)
            self.data[self.bit >> 3] |= (value >> i & 1) << (self.bit & 7)
            self.bit += 1
    def raw(self, data): self.data += data

class Multiplayer:
    """How multiplayer wraps messages: compressed, then scrambled with the last text the other side confirmed."""
    # Client number, movement key, then short sections 5, 6 and 7 and the end marker.
    mapstate_tail = re.compile(rb"[\x00-\x3f]\0\0\0(.{4})\x05.{2,60}?\x0c", re.S)
    unchanged_after_turn = 2       # parts of a movement command

    @staticmethod
    def pack(bot, data): return scramble(deflate(data), (bot.server_id ^ bot.acknowledge) & 255, bot.commands[bot.reliable])
    @staticmethod
    def unpack(seq, body, confirmed): return inflate(scramble(body, seq & 255, confirmed))
    @staticmethod
    def confirm(bot): return bot.reliable
    @staticmethod
    def fragment(bot, raw, p):
        """Returns sequence, place, data, and whether it is the last."""
        start, length = struct.unpack_from("<IH", p, 4)
        return raw & 0x7FFFFFFF, start, p[10:10 + length], length != 0x48C

class Zombies:
    """Zombies only compresses, and says how. Lost fragments are sent again until confirmed."""
    mapstate_tail = re.compile(rb"[\x00-\x03]\0\0\0(.{4})\x05.{2,60}?\x0b", re.S)
    unchanged_after_turn = 9

    @staticmethod
    def pack(bot, data): return b"\1" + deflate(data)
    @staticmethod
    def unpack(seq, body, confirmed): return inflate(body[1:]) if body[0] == 1 else iter(body[1:])
    @staticmethod
    def confirm(bot): return bot.reliable | (10 if bot.feed is not None else 7) << 28  # playing, or loading
    @staticmethod
    def fragment(bot, raw, p):
        seq = raw & 0x1FFFFFFF
        place, last, size, length = struct.unpack_from("<BBHH", p, 4)
        have = set(bot.parts.get(seq, ())) | {place}
        if raw & 0x40000000 and seq >= bot.acknowledge:
            bits = [0xFFFFFFFF] * 4 if seq == bot.acknowledge else [sum(1 << (i & 31) for i in have if i >> 5 == w) for w in range(4)]
            bot.send(struct.pack("<IHBBHH4I", seq | 0xA0000000, bot.qport & 0xFFFF, place, last, size, length, *bits))
        return seq, place, p[10:10 + length], len(have) == last + 1

WIRE = {"t4mp": Multiplayer, "t4sp": Zombies}[os.environ.get("STACK_GAME", "t4mp")]

class Statistics:
    """What a server wants of someone before they get into a map, in pieces. One can get lost, and without it they never do, so
    those that it still lacks are sent again."""
    def __init__(self, send, qport, pieces=7, last=752): self.send, self.qport, self.pieces, self.last, self.lacks, self.sent = send, qport, pieces, last, 0, 0
    def hear(self, p):
        """True if it was about them."""
        if p.startswith(b"requeststats"):  # some say so with every packet until they have something
            if not self.lacks: self.lacks = (1 << self.pieces) - 1; self.tick(time.time())
        elif p.startswith(b"statResponse"): self.lacks = int(p.split()[1].rstrip(b"\0"))  # as bits
        else: return False
        return True
    def tick(self, now):
        if not self.lacks or now - self.sent < .5: return
        self.sent = now
        for i in range(self.pieces):
            if self.lacks >> i & 1: self.send(OOB + b"stats\0" + struct.pack("<HB", self.qport & 0xFFFF, i) + bytes(self.last if i == self.pieces - 1 else 1240))

class Bot:
    def __init__(self, name, qport, target, server_id=0x70, out=500, inc=900, source="0.0.0.0"):
        self.name, self.qport = name, qport
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 1 << 20)
        self.sock.bind((source, 0)); self.sock.connect(target); self.sock.setblocking(False)
        self.server_id, self.sequence, self.acknowledge = server_id, inc + 1, out - 1
        self.reliable, self.commands = 0, {0: b""}
        self.sent_number, self.sent = 0, {0: b""}
        self.server_ack = 0
        self.statistics = Statistics(self.send, qport)
        self.feed = None               # set while in a map
        self.map, self.maps, self.dead = None, 0, None
        self.surprises = 0             # maps it was not told to expect, which a real client does not survive
        self.parts, self.last_packet, self.longest_gap, self.errors = {}, time.time(), 0, []

    def say_command(self, text):
        self.sent_number += 1
        self.sent[self.sent_number] = text.encode()

    def tick(self, now):
        if self.dead: return
        w = Writer()
        if self.feed is not None:
            for n in range(self.server_ack + 1, self.sent_number + 1):
                w.bits(2, 3); w.raw(struct.pack("<i", n) + self.sent[n] + b"\0")
            key = command_hash(self.commands[self.reliable]) ^ self.acknowledge ^ self.feed
            t = int(now * 1000) & 0x7FFFFFFF
            w.bits(0, 3); w.raw(b"\1")                      # one movement command
            w.bits(0, 1); w.raw(struct.pack("<i", t))
            w.bits(1 ^ key & 1, 1); w.bits(key & 1, 1)      # short form
            key ^= t
            w.bits(key & 1, 1)                              # no buttons
            w.bits(0, 1)
            w.bits(1, 1); w.raw(struct.pack("<H", ((t * 20) ^ key) & 0xFFFF))  # turn
            w.bits(0, WIRE.unchanged_after_turn)
            w.raw(bytes(16))
        body = WIRE.pack(self, w.data)
        self.send(struct.pack("<IHBiI", self.sequence, self.qport & 0xFFFF, self.server_id, self.acknowledge, WIRE.confirm(self)) + body)
        self.sequence += 1
        self.statistics.tick(now)

    def send(self, data):
        try: self.sock.send(data)
        except OSError as e: self.errors.append(type(e).__name__)

    def receive(self, now):
        while True:
            try: p = self.sock.recv(65535)
            except BlockingIOError: return
            except OSError as e: self.errors.append(type(e).__name__); return
            if self.dead: continue
            if p[:4] == OOB: self.out_of_band(p[4:]); continue
            raw, = struct.unpack_from("<I", p)
            if raw >> 31: seq, place, piece, last = WIRE.fragment(self, raw, p)
            else: seq = raw
            if seq <= self.acknowledge: continue
            self.longest_gap = max(self.longest_gap, now - self.last_packet)
            self.last_packet = now
            if raw >> 31:
                parts = self.parts.setdefault(seq, {})
                parts[place] = piece
                if not last: continue
                message = b"".join(parts[k] for k in sorted(parts))
                self.parts.clear()
                if WIRE is Multiplayer and len(message) != place + len(piece): continue
            else: message = p[4:]
            self.acknowledge = seq
            self.message(seq, message)

    def out_of_band(self, p):
        if self.statistics.hear(p): return
        if p.startswith(b"loadingnewmap"): self.feed = None
        # Tests put players on a server without the proxy knowing. If the server then freezes for a moment, as zombies
        # does when a game starts, the proxy says it has never heard of them. They have to be in for it to count.
        elif p.startswith(b"disconnect") and self.maps: self.dead = "told to disconnect"

    def message(self, seq, message, whole=False):
        if len(message) < 5: return
        self.server_ack, = struct.unpack_from("<i", message)
        text = self.sent.get(self.server_ack)
        if text is None: self.errors.append("unknown command ack"); return
        # Only the leading commands matter, so unscramble a prefix unless a map state follows.
        body = message[4:]
        whole = whole or len(body) < 4000 or self.feed is None
        stream = WIRE.unpack(seq, body if whole else body[:4000], text)
        for op in stream:
            if op == 8:
                number = bytes(itertools.islice(stream, 4))
                if len(number) < 4: return      # padding after the last symbol
                number, = struct.unpack("<i", number)
                line = bytearray()
                while c := next(stream, 0): line.append(c)
                if number == self.reliable + 1 or self.feed is None and number > self.reliable:
                    self.reliable = number
                    self.commands[number] = bytes(line)
                    self.commands.pop(number - 200, None)
                    if line[:1] == b"w": self.dead = "kicked: " + line.decode("latin-1")
                elif number > self.reliable: self.errors.append("missed a command")
            elif op == 1:
                if not whole: return self.message(seq, message, whole=True)
                self.surprises += self.feed is not None
                rest = bytes(stream)
                found = WIRE.mapstate_tail.search(rest, max(0, len(rest) - 90))
                ident = re.search(rb"sv_serverId\\+(\d+)", rest, re.I)
                if not found or not ident: self.errors.append("unreadable map state " + rest[-60:].hex()); return
                self.reliable, = struct.unpack_from("<i", rest)
                self.commands.setdefault(self.reliable, b"")
                self.feed, = struct.unpack("<i", found[1])
                self.server_id = int(ident[1]) & 255
                self.map = re.search(rb"\\mapname\\(\w+)", rest)[1].decode()
                self.maps += 1
                return
            else: return

class Crowd:
    """Drives many bots from one thread."""
    def __init__(self, rate=50): self.bots, self.rate, self.selector = [], rate, selectors.DefaultSelector()

    def add(self, bot):
        self.bots.append(bot)
        self.selector.register(bot.sock, selectors.EVENT_READ, bot)

    def run(self, seconds, until=None):
        """Runs until the condition holds; returns how long that took, or None."""
        begin = time.time(); due = begin; end = begin + seconds
        while (now := time.time()) < end:
            if until and until(): return now - begin
            if now >= due:
                for b in self.bots: b.tick(now)
                due = max(due + 1 / self.rate, now)
            for key, _ in self.selector.select(max(0, min(due - time.time(), 0.02))): key.data.receive(time.time())
        return None

def slots(agent):
    """qport -> engine state for everyone on a server."""
    ok, text, _ = ask(agent, "status")
    return {int(q): int(s) for s, q in re.findall(r"state=(\d) qport=(-?\d+)", text)} if ok else {}
