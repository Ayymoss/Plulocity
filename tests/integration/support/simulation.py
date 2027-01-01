"""A proxy of its own, with World at War servers and players that are only simulated. Runs anywhere with .NET.

What the servers do is what the proxy sees of real ones: their agent, and answers to queries. For whether games go along
with it there are the tests on real servers.
"""
import json, os, re, shutil, socket, ssl, struct, subprocess, sys, tempfile, threading, time
import control_port, hashlib, link

SECRETS = {}  # of the proxies here, by their fingerprints
OOB = b"\xff" * 4; failures = []


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what); return ok
def finish(): print("PASS" if not failures else f"FAIL {len(failures)}"); raise SystemExit(bool(failures))
def until(condition, seconds=8):
    end = time.time() + seconds
    while not (result := condition()) and time.time() < end: time.sleep(.05)
    return result


def bound(port, address="127.0.0.1"):
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try: s.bind((address, port)); return s
    except OSError: s.close(); raise


def more(s):
    """What comes next, or an error if the proxy was killed before it had said all."""
    if not (data := s.recv(65536)): raise ConnectionError
    return data


def soon(work):
    """The port of a server that has just stopped can take a moment to be free."""
    for _ in range(40):
        try: return work()
        except OSError: time.sleep(.05)
    return work()


def counted(began=time.time()):
    """The number of a server's message. It only goes up, also for somebody who is moved."""
    return int((time.time() - began) * 1000) + 1

# What the agents send beside these words, which the proxy must not go by.
CAUSES = {"no such client": 1, "they are not on this server any more": 1, "client is still loading": 2, "not yet": 3, "loading a map": 4, "server is full": 5, "no such setting": 6}


class Server:
    """A game server with its agent. Without `queries`, as a game that does not say who is on."""
    frozen = 0  # until when the game stands still, while its agent goes on
    paused = 0  # until when all of it does, as when its machine stops for a moment
    still = 0  # since when
    checks = True  # whether it can ask who has a ticket
    online_too = False  # whether it runs without -lan
    speaks = 1  # version of link.proto
    lacks = ()  # what its agent did not find in the game
    mutes = True  # whether it can keep what someone says from others
    def hello(self, secret, now=0): return link.pack((1, self.speaks), (2, secret), (3, self.version), (4, "simulated"), *((5, c) for c in ("say", "tell", "kick", "exec", "dvar.get", "dvar.set", "script.send", "player.settings", *(["login.expect"] if self.announced else []), *(["mute"] if self.mutes else []), *(["agent.restart"] if self.restarts else []))), (7, link.pack((2, self.stamp), (3, now)), True), (9, self.platform), (14, self.now()), (15, self.online_too), (16, self.build), *((17, x) for x in self.lacks))
    def says_again(self):
        """What it can do, once that has changed."""
        self.to_all(link.message(link.HELLO, self.hello(""), start=self.stamp))
    def to_all(self, message):
        for lane in list(self.lanes):
            try: lane.send(message)
            except OSError: pass  # of a proxy that is gone
    announced = True  # whether it wants to be told of logins
    forgotten = ()  # questions that nobody wants an answer to any more
    build = ""  # which agent it has
    restarts = False  # whether something starts it again
    def __init__(self, port, number, slots=4, map="mp_castle", mode="dm"):
        self.port, self.agent, self.number, self.slots, self.map, self.mode = port, port + 1, number, slots, map, mode
        self.stamp = int(time.time()); self.kicked = []; self.players, self.typed, self.told, self.asked, self.reported, self.up = {}, [], [], [], None, False; self.why = {}; self.first, self.addressed, self.tickets, self.expected = {}, {}, [], {}; self.bots = 0; self.cuts = 0; self.late = 0; self.slow = 0; self.asked_for = []; self.imported = []; self.clock = 0; self.mod = self.more = ""; self.version = "dev"; self.platform = b"5417"; self.log = b"  0:01 J;1;0;Before\n"; self.start()

    @property
    def config(self): return {"game": f"127.0.0.1:{self.port}", "agent": f"127.0.0.1:{self.agent}"}

    def start(self):
        """Again, it knows nothing of who was on."""
        self.stamp += 1; self.players = {}; self.up = True; self.events, self.count, self.visits, self.logged, self.lock, self.lanes = [], 0, {}, 0, threading.RLock(), []
        self.game = soon(lambda: bound(self.port)); self.door = soon(lambda: socket.create_server(("127.0.0.1", self.agent), backlog=64))
        for work, *what in ((self.play, self.game), (self.listen, self.door), (self.look, self.stamp)): threading.Thread(target=work, args=what, daemon=True).start()

    def stop(self, agent_only=False):
        self.up = agent_only; self.hang_up()
        for s in (self.door,) if agent_only else (self.game, self.door):
            try: s.shutdown(socket.SHUT_RDWR)  # on Linux, one that a thread waits on keeps its port until that wakes up
            except OSError: pass  # which it does all the same
            s.close()
        self.hang_up()  # who was let in just then

    def send(self, game, data, to):
        try: game.sendto(data, to)
        except OSError: pass  # stopped meanwhile

    def ran(self, command): """What the game prints for a console command. For servers with an answer of their own."""; return b"ran " + command
    def asked_script(self, number, channel, text, question): """For servers whose scripts listen. The number is None for the whole server. The question is 0 if it is none."""
    def script_answers(self, question, text):
        self.to_all(link.message(link.EVENT, link.pack((1, question), (2, text.encode("latin-1"), True)), "proxy.answer", start=self.stamp))
    def script_says(self, number, channel, text):
        with self.lock: self.notice(); self.tell("script", link.pack((1, self.visits[number][0] if number else 0), (2, channel), (3, text.encode("latin-1"), True), (4, link.zigzag(number or 0))))
    def answer_query(self, p): """For servers that say something of their own."""
    def takes(self, p): """For servers that take their time: how many seconds."""

    def play(self, game):
        while True:
            try: p, sender = game.recvfrom(65535)
            except ConnectionResetError: continue  # Windows says so when someone has gone
            except OSError: return
            if not p: continue  # stopping
            if wait := self.takes(p): threading.Timer(wait, self.reply, (game, p, sender)).start()
            else: self.reply(game, p, sender)

    def reply(self, game, p, sender):
        if self.stands_still(): return
        if own := self.answer_query(p): self.send(game, own, sender)
        elif p.startswith(OOB + b"getstatus") or p.startswith(OOB + b"getinfo"):
            word = p[4:].split()[0]; text = b" ".join(p[4:].split()[1:]).decode()
            people = [f'0 999 "bot{i}"' for i in range(self.bots)] + [f'0 50 "{x["name"]}"' for x in self.players.values()]; info = rf"\build\1154\sv_hostname\Server {self.number}\hostname\Server {self.number}\mapname\{self.map}\sv_maxclients\{self.slots}\challenge\{text}"
            answer = f"infoResponse\n{info}\\clients\\{len(people)}" if word == b"getinfo" else "\n".join(["statusResponse", info, *people, ""])
            self.send(game, OOB + answer.encode(), sender)
        elif p.startswith(OOB + b"connect "): self.send(game, OOB + b"connectResponse", sender)
        elif p[:4] != OOB and (n := struct.unpack_from("<h", p, 4)[0]) in self.players: self.first.setdefault(n, time.time()); self.send(game, struct.pack("<I", counted()) + b"play", sender)

    # ---- the agent ----

    def stands_still(self): return max(self.frozen, self.paused) > time.time()
    def frame_age(self):
        """After a pause, the agent speaks before the game has had its next frame."""
        now = time.time()
        if self.stands_still(): self.still = self.still or now; return int((now - self.still) * 1000)
        since, self.still = self.still, 0; return int((now - since) * 1000) if since and self.paused else 5

    def now(self): return int((time.time() + self.clock) * 1000)  # by its machine's clock
    def tell(self, type, body): self.count += 1; self.events.append((self.count, type, body, self.now()))

    def hang_up(self):
        lanes, self.lanes = self.lanes, []
        for lane in lanes:
            try: lane.stream.shutdown(socket.SHUT_RDWR)
            except OSError: pass
            lane.close()

    def look(self, stamp):
        """Notices who has come and gone, and what is new in the log."""
        cut = self.cuts
        while self.up and self.stamp == stamp:
            self.notice(); time.sleep(.02)
            if cut != self.cuts: cut = self.cuts; self.hang_up()

    def notice(self):
        with self.lock:
            for n, (visit, p) in list(self.visits.items()):
                if self.players.get(n) is not p: del self.visits[n]; self.tell("player.left", link.pack((1, visit), (2, p["id"]), (4, self.why.pop(n, 0))))
            for n, p in list(self.players.items()):
                if n not in self.visits:
                    self.visits[n] = (self.stamp << 20) + self.count + 1, p; self.tell("player.joined", link.pack((1, self.visits[n][0]), (2, p["id"]), (3, p["name"]), (4, len(self.visits) - 1), (6, 1 if p.get("from") else 0), (7, p.get("from", "")), (8, p["address"].strip("-"))))
            while (end := self.log.find(b"\n", self.logged)) >= 0: self.tell("log", link.pack((1, self.log[self.logged:end], True))); self.logged = end + 1

    def state(self):
        people = [link.pack((1, self.visits.get(n, (0,))[0]), (2, p["id"]), (3, p["name"]), (4, i), (6, 50), (8, p["address"].strip("-")), (10, p.get("emulated", 0)), (11, link.zigzag(n)), (12, p.get("confirmed", True)), (13, p.get("muted", 0))) for i, (n, p) in enumerate(list(self.players.items()))]
        people += [link.pack((1, 1 + i), (3, f"bot{i}"), (4, 40 + i), (5, 1)) for i in range(self.bots)]
        return link.pack((1, self.map), (2, self.mode), (3, self.slots), (4, f"Server {self.number}"), *((5, p, True) for p in people), (6, 1), (8, max(0, self.slots - len(self.players) - self.bots)), (10, self.more), (11, getattr(self, "sees_proxy_at", "")), *((12, link.pack((1, k), (2, v)), True) for k, v in (("fs_game", self.mod), ("plulocity_files", getattr(self, "allowed", ""))) if v), (20, self.checks))

    def listen(self, door):
        while True:
            try: s, _ = door.accept()
            except OSError: return
            threading.Thread(target=self.serve, args=(s, self.stamp), daemon=True).start()

    def serve(self, s, stamp):
        try:
            time.sleep(self.late); s.settimeout(5); s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1); lane = link.Lane(link.client_context().wrap_socket(s)); secret = SECRETS.get(link.url64(hashlib.sha256(lane.stream.getpeercert(True)).digest()))
            if not secret: return lane.close()
            self.lanes.append(lane)
            if self.door.fileno() < 0: return self.hang_up()
            with self.lock: now = self.count
            lane.send(link.message(link.HELLO, self.hello(secret, now), start=stamp)); hello = lane.read().fields; lane.hands_out = link.text(hello, 16)
            if not link.one(hello, 11):
                place = link.unpack(link.one(hello, 6, b"")) if 6 in hello else None; sent = now if place is None else min(link.one(place, 3), now) if link.one(place, 2) == stamp else 0
                threading.Thread(target=self.write, args=(lane, stamp, sent), daemon=True).start()
            s = lane.stream; s.settimeout(None)
            while self.up and self.stamp == stamp:
                m = lane.read()
                while self.paused > time.time(): time.sleep(.02)
                if m.kind == link.ALIVE and m.request: lane.send(link.message(link.ALIVE, link.pack((1, 5)), request=m.request))
                if m.kind != link.COMMAND: continue
                if m.type.startswith("agent.") and self.stands_still():  # the game stands still, and later finds that nobody waits any more
                    end = time.time() + link.one(m.fields, 3) / 1000
                    while time.time() < min(end, self.frozen): time.sleep(.02)
                    if time.time() >= end: continue
                try: text, payload = self.answer(m.type.removeprefix("agent."), m); outcome = 0
                except LookupError as e: outcome, text, payload = ([*e.args, 1][1]), str(e.args[0]), b""
                if payload is None: continue  # it never says
                cause = CAUSES.get(text, 0); lane.send(link.message(link.RESULT, link.pack((1, outcome), (2, text + " (in other words)" * (cause > 0)), (3, payload), (6, cause)), request=m.request))
        except (OSError, ValueError, IndexError, struct.error): pass
        finally:
            s.close()
            if "lane" in locals() and lane in self.lanes: self.lanes.remove(lane)

    def write(self, lane, stamp, sent):
        state, stated, alive = None, 0, 0
        try:
            while self.up and self.stamp == stamp and lane in self.lanes:
                if self.paused > time.time(): self.frame_age(); time.sleep(.01); continue
                with self.lock:
                    self.notice(); new = self.events[sent:]; sent += len(new); typed, self.typed = self.typed, []; now = self.state(); count = self.count
                for number, type, body, at in new: lane.send(link.message(link.EVENT, body, type, start=stamp, sequence=number, at=at))
                for line in typed:  # "number text" as a command, and "! number all text" as chat
                    chat = line.startswith("! "); n, text = line.removeprefix("! ").split(" ", 1); team, text = text.split(" ", 1) if chat else ("", text)
                    lane.send(link.message(link.EVENT, link.pack((1, link.zigzag(int(n))), (2, text), (3, team == "team"), (4, self.players.get(int(n), {}).get("muted", 0))), "proxy.chat" if chat else "proxy.typed", start=stamp))
                if now != state or time.time() - stated > 2: state, stated = now, time.time(); lane.send(link.message(link.STATE, now, start=stamp, sequence=count))
                if time.time() - alive > .25: alive = time.time(); lane.send(link.message(link.ALIVE, link.pack((1, self.frame_age()), (4, self.now()))))
                time.sleep(.01)
        except OSError: pass
        lane.close()

    def answer(self, command, m):
        self.asked.append(command); self.asked_for.append(m); f = m.fields; arg, body = link.text(f, 1), link.one(f, 2, b"")
        def client(n):
            if int(n) not in self.players: raise LookupError("no such client")
            return int(n)
        def visitor():
            for n, (visit, _) in list(self.visits.items()):
                if visit == link.one(f, 1): return n
            raise LookupError("they are not on this server any more")
        if not m.type.startswith("agent."):  # from a tool
            if command == "say": self.told += [(n, link.text(f, 1)) for n in self.players]
            elif command == "tell": self.told.append((visitor(), link.text(f, 2)))
            elif command == "kick": self.why[visitor()] = 2; self.players.pop(visitor())
            elif command == "player.settings": visitor(); return "", link.pack((1, link.one(f, 1)), (2, link.pack((1, "rate"), (2, "25000"))))
            elif command == "exec": return "", self.ran(link.one(f, 1, b""))
            elif command == "dvar.get": found = {"mapname": self.map, "g_empty": ""}.get(link.text(f, 1)); return "" if found is not None else "no such setting", (found or "").encode()
            return "", b""
        if command == "login.expect": e = link.unpack(body); self.expected[link.text(e, 1)] = link.one(e, 2), link.text(e, 3), link.text(e, 4), time.time() + link.one(e, 5); return "", b""
        if command == "login.check":  # "good.ACCOUNT.NAME" is genuine
            time.sleep(self.slow); ticket = link.one(link.unpack(body), 1, b"").decode("latin-1"); kind, account, name = (ticket.split(".") + ["", ""])[:3]; self.tickets.append(ticket)
            if kind == "good": return "", link.pack((1, 1), (3, int(account)), (4, name.encode("latin-1")))
            return "", link.pack((2, "expired" if kind == "expired" else "invalid signature"))
        if command == "copy": return "", link.pack((1, 1), (2, json.dumps([client(arg), self.players[int(arg)]]).encode()))
        if command == "import":
            time.sleep(self.slow); n, p = json.loads(body); self.imported.append((link.text(f, 6), link.one(f, 7)))
            if link.text(f, 6) not in ("", p["id"]): raise LookupError("the copy is of somebody else")
            if link.unzigzag(link.one(f, 8, 1)) != n: raise LookupError("the copy is of another connection")  # said for every number, 0 too
            if n in self.players and self.players[n].get("address") != p.get("address"): raise LookupError("client is already here")
            if len(self.players) >= self.slots: raise LookupError("server is full")
            self.players[n] = {**p, "from": link.text(f, 4), "muted": 0, "confirmed": link.one(f, 7)}; return f"{self.map} {self.mode} {self.more}".strip(), b""
        if command == "release":
            if getattr(self, "loading", False): raise LookupError("loading a map")
            self.players.pop(client(arg))
        if command == "rejoin":
            client(arg); self.not_yet = getattr(self, "not_yet", 0) - 1
            if self.not_yet >= 0: raise LookupError("not yet")
            if getattr(self, "changes_map", False): raise LookupError("client is still loading")
            return f"{self.map} {self.mode}", b""
        if command == "mute": self.players[client(arg)]["muted"] = body == b"1"
        if command == "script.forget": self.forgotten.append(int(body))
        if command == "script": to, channel, *question = arg.split(","); self.asked_script(None if to == "-" else client(to), channel, body.decode("latin-1"), int(question[0]) if question else 0)
        if command == "tell": self.told.append((client(arg), body.decode("latin-1")))
        if command == "kick": self.kicked.append(body.decode("latin-1")); self.why[client(arg)] = 2; self.players.pop(client(arg))
        if command == "address": n, address = arg.split(","); self.players[int(n)]["address"] = address; self.addressed.setdefault(int(n), time.time())
        if command == "listing": self.reported = (int(arg), body.decode("latin-1").split("\n"))
        return "", b""


TICKETS = bool(os.environ.get("TICKETS"))
if TICKETS:  # whoever begins a login without one, in tests that are about something else, gets theirs here
    def send_with_ticket(self, data, to, plain=socket.socket.sendto):
        if data == OOB + b"getchallenge 1":
            try: port = self.getsockname()[1]
            except OSError: self.bind(("127.0.0.1", 0)); port = self.getsockname()[1]  # Windows, before the first packet
            who = next(((1000 + p.number, p.name) for p in Player.everyone if p.sock is self), (port, f"Of{port}")); data = OOB + b'getchallenge %x "good.%d.%s" 5417' % (who[0], who[0], who[1].encode())
        return plain(self, data, to)
    socket.socket.sendto = send_with_ticket


class Player:
    """Plays through the proxy, having got onto a server by itself, as when the proxy has just restarted."""
    everyone = []

    def __init__(self, name, number, server, proxy_port):
        self.name, self.number, self.sequence, self.maps, self.gone, self.quiet, self.heard = name, number, 1, [], None, False, time.time()
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); self.sock.bind(("127.0.0.1", 0)); self.sock.setblocking(False); self.to = ("127.0.0.1", proxy_port)
        server.players[number] = {"id": str(1000 + number), "name": name, "address": f"127.0.0.1:{self.sock.getsockname()[1]}"}
        if not Player.everyone: threading.Thread(target=Player.play, daemon=True).start()
        self.message = 0; Player.everyone.append(self); self.longest = 0; self.info = ""

    @staticmethod
    def play():
        while True:
            for p in list(Player.everyone):
                try: p.quiet or p.sock.sendto(struct.pack("<IhBii", p.sequence, p.number, 7, p.message, 0) + b"\1", p.to); p.sequence += not p.quiet
                except OSError: pass
                while True:
                    try: data = p.sock.recv(65535)
                    except ConnectionResetError: continue
                    except OSError: break
                    p.longest = max(p.longest, time.time() - p.heard); p.heard = time.time()
                    if data[:4] != OOB and len(data) >= 4: p.message = struct.unpack_from("<I", data)[0] & 0x1FFFFFFF
                    if data.startswith(OOB + b"loadingnewmap"): p.maps.append(data.split(b"\n")[1].decode())
                    elif data.startswith(OOB + b"disconnect"): p.gone = True
                    elif b"\\mapname\\" in data: p.info = data.split(b"\\mapname\\")[1].split(b"\\")[0].decode()
            time.sleep(.05)

    def leave(self): self.quiet = True


class Proxy:
    def __init__(self, source, control=27002):
        self.place = tempfile.mkdtemp(prefix="plulocity-"); self.folder, self.config = os.path.join(self.place, "proxy"), os.path.join(self.place, "config")
        shutil.copytree(source, self.folder); os.makedirs(self.config); self.plugins = os.path.join(self.config, "plugins"); self.control_port, self.environment, self.process, self.said = control, {}, None, ""
        self.write("proxy.json", {"admin": f"127.0.0.1:{control}"}); os.makedirs(self.plugins); self.servers_line()

    def servers_line(self):
        """Has it make its key, and lets the simulated servers know it."""
        said = subprocess.run(["dotnet", os.path.join(self.folder, "Plulocity.Proxy.dll"), self.path("proxy.json"), "agents"], capture_output=True, text=True).stdout.strip()
        SECRETS.update(part.split(".") for part in said.split(",")); self.key = link.Key(os.path.join(self.config, "keys")); return said

    def path(self, name): return os.path.join(self.config, *name.split("/"))
    def write(self, name, content):
        path = self.path(name); os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path + ".part", "w", encoding="utf-8", newline="\n") as f: f.write(content if isinstance(content, str) else json.dumps(content, indent=2))
        os.replace(path + ".part", path)
    def remove(self, name): path = self.path(name); shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)
    def network(self, folder, port, servers, /, game="t4mp", **more):
        # The simulated players have no tickets, except in Black Ops multiplayer, which nobody plays without its online service. With
        # TICKETS=1 in the environment all have.
        if not TICKETS and game[:3] in ("t4m", "t4s", "t5s", "t6m", "t6z", "iw5") and not more.get("announce"): more = {"onlineMode": False, **more}
        self.write(f"networks/{folder}/network.json", {"game": game, "listen": f"127.0.0.1:{port}", "servers": {n: s.config for n, s in servers.items()}, **more})

    def start(self, text="listening on", seconds=15):
        """Starts it, waits until it has said something, and returns how long that took."""
        with socket.socket() as other:  # such as a proxy that a run which was stopped has left behind
            other.settimeout(.2)
            if other.connect_ex(("127.0.0.1", self.control_port)) == 0: sys.exit(f"port {self.control_port} is in use, most likely by a proxy of another run: stop that first")
        self.mark = len(self.said); began = self.began = time.time()
        self.process = subprocess.Popen(["dotnet", os.path.join(self.folder, "Plulocity.Proxy.dll"), self.path("proxy.json")], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", env={**os.environ, **self.environment})
        threading.Thread(target=self.read, args=(self.process,), daemon=True).start(); self.wait(text, seconds); return time.time() - began
    def read(self, process):
        for line in process.stdout: self.said += line
    def configure(self, name, value):
        """What only tests change, as it would take too long."""
        path = os.path.join(self.folder, "Plulocity.Proxy.runtimeconfig.json"); d = json.load(open(path)); d["runtimeOptions"].setdefault("configProperties", {})["Plulocity." + name] = str(value); json.dump(d, open(path, "w"))
    def shorten_downloads(self, seconds):
        """How long someone who has to download something may take. An hour otherwise."""
        self.configure("LongestDownloadSeconds", seconds)
    def stop(self):
        if self.process: self.process.kill(); self.process.wait(); self.process = None; time.sleep(.1)
    @property
    def news(self): return self.said[self.mark:]
    def listen(self): self.mark = len(self.said)
    def wait(self, pattern, seconds=8): return until(lambda: re.search(pattern, self.news), seconds)
    def close(self): self.stop(); shutil.rmtree(self.place, ignore_errors=True)
    def control(self, line, seconds=20):
        def ask():
            try: said = control_port.send(self.control_port, line, seconds, self.config)
            except FileNotFoundError: return None
            return None if said.startswith("not let in") else (said,)
        if not (answer := until(ask, 5)): raise ConnectionError("the control port lets nobody in")  # while it starts, the token may still be the last one's
        return answer[0]


def query(port, command="getstatus", source="127.0.0.1"):
    """What a server browser is told: the fields, and the players."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.bind((source, 0)); s.settimeout(1); s.sendto(OOB + command.encode() + b" abc", ("127.0.0.1", port))
        try: lines = s.recv(65535)[4:].decode("latin-1").split("\n")
        except OSError: return None, []
    parts = lines[1].split("\\"); return dict(zip(parts[1::2], parts[2::2])), [l for l in lines[2:] if l]


def plugin(name, body="", more="", head="", members=""):
    return f'''{head}using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Plulocity.Api.Plugins;

public sealed partial class {name}Plugin : Plugin
{{
    public override string Name => "{name}";
    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {{
        {body}
        return ValueTask.CompletedTask;
    }}
    {members}
}}
{more}'''


def say(text): return f'context.Logger.LogInformation("{{Text}}", {text});'
