"""Closer to a real game than the players in simulation.py: they log in, get a new id each time, load, crash, and come back."""
import os, random, re, struct, threading, time
from simulation import OOB, Server, bound, soon

SESSION = b"SESSION8"  # of a Black Ops server that is logged in to the online service
def xor(data): return bytes(c ^ SESSION[i % 8] for i, c in enumerate(data))


class Real(Server):
    """As the engine does it: a slot for each upstream address or id, challenges, a full server, and silence for a while until it lets go."""
    def __init__(self, *a, game="t4mp", online=False, keeps=40, **k): self.kind, self.online, self.keeps, self.challenges, self.where = game, online, keeps, {}, {}; self.frame, self.takes_ms, self.loads, self.turned_away = threading.Lock(), 0, False, []; super().__init__(*a, **k)
    def start(self):
        super().start(); self.where = {}
        if self.online: self.others = soon(lambda: bound(self.agent)); threading.Thread(target=self.play, args=(self.others,), daemon=True).start()  # where its own players come in
        threading.Thread(target=self.forget, args=(self.stamp,), daemon=True).start()
    def stop(self, *a):
        super().stop(*a)
        if self.online: self.others.close()
    def forget(self, stamp):
        while self.up and self.stamp == stamp:
            time.sleep(.2)
            for n, (_, heard) in list(self.where.items()):
                if n in self.players and time.time() - heard > self.keeps: self.players.pop(n, None); self.where.pop(n, None)
    def answer(self, command, m):
        if command == "session": return "", SESSION
        if command not in ("import", "release"): return super().answer(command, m)
        with self.frame:  # one after the other, in the game's own time
            time.sleep(self.takes_ms / 1000)
            if self.loads: raise LookupError("loading a map")
            return super().answer(command, m)
    def change(self, map):
        self.map = map
        for n, (at, _) in list(self.where.items()):
            if n in self.players: self.send(self.game, (b"\4" if self.kind == "boiii" else b"") + OOB + f"loadingnewmap\n{map}\ndm".encode(), at)
    def mute(self, *what): self.takes = lambda p: 999 if any(w in p for w in what) else None  # does not answer these, as when packets are lost

    def reply(self, game, p, sender):
        if self.kind == "t5mp" and p[0] in (1, 3, 13): return self.send(game, bytes([{1: 2, 3: 4, 13: 12}[p[0]], 2, 0, 16]) + b"hi", sender)
        if p.startswith(OOB + b"getchallenge"): return self.send(game, OOB + b"challengeResponse %d" % self.challenges.setdefault(sender, random.randrange(1, 1 << 30)), sender)
        if p.startswith(OOB + b"connect "):
            before = re.match(rb'connect (\w+) "', p[4:]); said = dict(re.findall(rb"\\(\w+)\\([^\\\"]*)", p)); n = int(said[b"qport"])
            if int(said[b"challenge"]) != self.challenges.get(sender): return self.send(game, OOB + b"error\nbad challenge", sender)
            if self.kind[:2] in ("t4", "t5", "t6", "iw") and self.announced:
                account, name, address, until = self.expected.get(said.get(b"plulocity", b"").decode(), (0, "", "", 0))
                if until < time.time() or account and account != (int(said[b"bdOnlineUserID"], 16 if self.kind == "t5mp" else 10) if self.kind[:2] == "t5" else int(said[b"xuid"], 16)) & 0xFFFFFFFF or name and name != said[b"name"].decode(): self.turned_away.append(p); return self.send(game, OOB + b"error\nJoin through the network's own address.", sender)
            old = [k for k, (at, _) in self.where.items() if k in self.players and (at == sender or k == n)]
            if not old and len(self.players) >= self.slots: return self.send(game, OOB + b"error\nserver is full", sender)
            for k in old: self.players.pop(k, None); self.where.pop(k, None)
            self.players[n] = {"id": before[1].decode() if self.kind == "iw5mp" else str(int(said[b"xuid"], 16) & 0xFFFFFFFF) if self.kind[:2] in ("t4", "t6") else str(int(said[b"bdOnlineUserID"], 16 if self.kind == "t5mp" else 10) & 0xFFFFFFFF) if self.kind[:2] == "t5" else said[b"id"].decode(), "name": said[b"name"].decode(), "address": "-", "confirmed": self.kind[:2] not in ("t4", "t5", "t6", "iw") or not self.announced or bool(account)}; self.where[n] = sender, time.time(); return self.send(game, OOB + b"connectResponse", sender)
        if p[:4] != OOB and p[1:5] != OOB:
            three = self.kind == "boiii"; n = struct.unpack_from("<q", p, 10)[0] if three else struct.unpack_from("<h", p, 4)[0]
            if n not in self.players: return self.send(game, (b"\4" if three else b"") + OOB + b"disconnect", sender)
            self.where[n] = sender, time.time()
            return self.send(game, b"\4\xe0" + p[10:18] + p[2:10] + b"p" * 30 if three else struct.pack("<I", 5) + b"play" + bytes(20), sender)
        super().reply(game, p, sender)


class Person:
    """One game. Its port stays, and its id is new with each start, unless that is an account."""
    count = 100
    def __init__(self, name, to, game="t4mp", load=3):
        Person.count += 1; self.name, self.to, self.kind, self.load, self.account, self.id = name, ("127.0.0.1", to), game, load, str(5000 + Person.count), 1000 + Person.count
        self.s = bound(0); self.state, self.maps, self.gone, self.heard, self.joined, self.silent_until, self.next, self.number = "off", [], 0, 0, None, 0, 0, 0
        for work in (self.run, self.listen): threading.Thread(target=work, daemon=True).start()
    @property
    def port(self): return self.s.getsockname()[1]
    @property
    def plays(self): return self.state == "on" and time.time() - self.heard < .5
    def raw(self, data):
        try: self.s.sendto(data, self.to)
        except OSError: pass
    def send(self, data):
        if self.kind != "t5mp": return self.raw(data)
        self.number = (self.number + 1) & 0xFFFF; self.raw(struct.pack("<BBHH", 6, 2, 7, self.number) + self.tag + struct.pack("<H", len(data)) + xor(data + b"\1" * (-len(data) % 8)))
    # As real games send it. Modern Warfare 3 has the whole id, and a number of 32 digits after it.
    @staticmethod
    def asks(kind, id, ticket, revision=5417): return f'getchallenge 0 "{id:0>16}" {"0123456789" * 3}01 "{ticket}" {revision}\0' if kind == "iw5mp" else f'getchallenge {id} "{ticket}" {revision}'
    ticket = says_id = says_name = None; revision = 5417  # what they log in with, if not what is right
    def first_words(self):
        ticket = self.ticket if self.ticket is not None else f"good.{self.account}.{self.name}"; upper = 1 << 56 if self.kind == "iw5mp" else 0
        return self.asks(self.kind, self.says_id or f"{int(self.account) | upper:x}", ticket, self.revision).encode()
    def packet(self): return struct.pack("<BBqq", 0, 0xE0, 0, self.id) + b"\x80" + bytes(20) if self.kind == "boiii" else struct.pack("<IhBii", 9, self.id, 7, 0, 0) + b"\1" * 6
    def crash(self, port=None):
        self.state = "off"
        if port == "another": old = self.s; self.s = bound(0, old.getsockname()[0]); old.close()
    def join(self):
        self.greeting, self.greeted, self.tag, self.number = 13, False, os.urandom(8), 0
        if self.kind != "boiii": self.id = random.randrange(2000, 30000)
        self.told = None; self.joined, self.challenge, self.gone, self.maps, self.next, self.began, self.state = None, None, 0, [], 0, time.time(), "login"; return self

    def run(self):
        while True:
            time.sleep(.03)
            if self.state == "login" and time.time() >= self.next:
                self.next = time.time() + 2
                if self.kind == "t5mp" and not self.greeted: self.next = time.time() + .5; self.raw(bytes([self.greeting, 2, 0, 0]) + b"x" * 25 + (SESSION + b"k" * 40 if self.greeting == 3 else b""))
                elif self.challenge is None: self.send(OOB + self.first_words())
                elif self.kind[:2] == "t6":  # word for word as a real one, but for the values
                    id = self.says_id or f"{int(self.account) | 1 << 56:x}"; zombies = self.kind == "t6zm"; steam = f"{int(id, 16) & 0xFFFFFFFF:08x}01000000"
                    self.send(OOB + rf'connect "\cg_holdToSprint\1\cl_voice\1\com_maxfps\0\rate\25000\shortversion\12345\name\{self.says_name or self.name}\natType\1\rank\1{r"\lastdaysplayed\0" if zombies else r"0\prestige\10"}\teamid\0\clanAbbrevEV\0\secondScreenClient\0\xPGroupMask\{0 if zombies else 123456789}\availableMapPackFlags\12345{r"\contentAvailable\12345" if zombies else ""}\emblem\123456\protocol\1234\netfieldchk\12345678901\sessionmode\0\challenge\{self.challenge}\invited\1\xuid\{id}\steamid\{steam}\qport\{self.id}\migrating\0"'.encode())
                elif self.kind[:2] == "t4":
                    zombies = self.kind == "t4sp"
                    self.send(OOB + rf'connect "\cg_predictItems\1\cl_punkbuster\0\cl_voice\1{"" if zombies else r"\cl_wwwDownload\1"}\com_maxfps\125\rate\25000\shortversion\12345\snaps\20\name\{self.says_name or self.name}\xuid\{self.says_id or f"{int(self.account):x}"}\protocol\{12 if zombies else 123}\challenge\{self.challenge}{r"\invited\1" if zombies else ""}\qport\{self.id}"'.encode())
                elif self.kind[:2] == "t5":
                    id = int(self.says_id or f"{int(self.account):x}", 16); online = self.kind == "t5mp"
                    self.send(OOB + rf'connect "\cg_predictItems\1\cl_punkbuster\0\cl_voice\1{r"\cl_wwwDownload\1" if online else ""}\com_maxfps\125\rate\25000\shortversion\12345\skills\0\snaps\20\name\{self.says_name or self.name}{r"\emblem\1 2" if online else ""}\protocol\1234\challenge\{self.challenge}{"" if online else r"\invited\1"}\steamid\{id:08x}01000000\qport\{self.id}\bdOnlineUserID\{1 << 56 | id:{"x" if self.kind == "t5mp" else "d"}}\nonce\1234567890\challengeNum\12345678901"'.encode())
                elif self.kind == "iw5mp":
                    id = self.says_id or f"{int(self.account) | 1 << 56:0>16x}"
                    self.send(OOB + rf'connect {id} "\cardtitle\123456\cl_enableDedicatedServerBrowser\1\cl_voice\1\rate\25000\name\{self.says_name or self.name}\natType\1\rank\1\prestige\10\ec_Level\0\ec_usingTag\0\ec_usingTitle\0\ec_TitleText\abcdef\ec_TitleBg\0\protocol\12345\checksum\1234567890\challenge\{self.challenge}\statver\12 3456789012\invited\1\xuid\{id}\qport\{self.id}\onlineStats\1\migrating\0\xnaddr\{"0a" * 28}0"'.encode())
                else: self.send(OOB + b'connect "\\challenge\\%d\\qport\\%d\\name\\%s\\id\\%s\\%s\\%s"' % (self.challenge, self.id, (self.says_name or self.name).encode(), self.account.encode(), b"xuid", (self.says_id or f"{int(self.account) | (0x1000000 << 32 if self.kind == 'iw5mp' else 0):x}").encode()))
            elif self.state == "on" and time.time() >= self.silent_until: self.send(self.packet())
    def listen(self):
        while True:
            try: data = self.s.recv(9999)
            except OSError: time.sleep(.01); continue
            if self.kind == "t5mp" and data[:4] != OOB:
                if data[0] in (12, 2, 4) and self.state == "login": self.greeting = {12: 1, 2: 3, 4: 0}[data[0]]; self.greeted = data[0] == 4; self.next = 0; continue
                if data[0] != 6 or data[6:14] != self.tag: continue
                size = struct.unpack_from("<H", data, 14)[0]; data = xor(data[16:16 + (size + 7) // 8 * 8])[:size]
            text = data[4:] if data[:4] == OOB else data[5:] if data[1:5] == OOB else None
            if text is None:
                if self.state == "on": self.heard = time.time(); self.joined = self.joined or self.heard - self.began
            elif text.startswith(b"challengeResponse") and self.state == "login" and self.challenge is None: self.challenge = int(text.split()[1]); self.next = 0
            elif text.startswith(b"connectResponse") and self.state == "login": self.state = "on"
            elif text.startswith(b"error"): self.challenge = None; self.told = text[6:].decode("latin-1")
            elif text.startswith(b"loadingnewmap") and self.state == "on": self.maps.append(text.split(b"\n")[1].decode()); self.silent_until = time.time() + self.load
            elif text.startswith(b"disconnect") and self.state == "on": self.gone += 1; self.state = "off"
