"""A proxy of its own, with World at War servers and players that are only simulated. Runs anywhere with .NET.

What the servers do is what the proxy sees of real ones: their agent, and answers to queries. For whether games go along
with it there are the tests on real servers.
"""
import json, os, re, shutil, socket, struct, subprocess, tempfile, threading, time

SECRET = "test"; OOB = b"\xff" * 4; failures = []


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what); return ok
def finish(): print("PASS" if not failures else f"FAIL {len(failures)}"); raise SystemExit(bool(failures))
def until(condition, seconds=8):
    end = time.time() + seconds
    while not (result := condition()) and time.time() < end: time.sleep(.05)
    return result


def bound(port):
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try: s.bind(("127.0.0.1", port)); return s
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


class Server:
    """A game server with its agent. Without `queries`, as a game that does not say who is on."""
    def __init__(self, port, number, slots=4, map="mp_castle", mode="dm"):
        self.port, self.agent, self.number, self.slots, self.map, self.mode = port, port + 1, number, slots, map, mode
        self.stamp = int(time.time() * 1000); self.players, self.typed, self.told, self.asked, self.reported, self.up = {}, [], [], [], None, False; self.first, self.addressed = {}, {}; self.bots = 0; self.follows, self.kept, self.cuts = True, 0, 0; self.version = "dev"; self.platform = b"5417"; self.log = b"  0:01 J;1;0;Before\n"; self.start()

    @property
    def config(self): return {"game": f"127.0.0.1:{self.port}", "agent": f"127.0.0.1:{self.agent}"}

    def start(self):
        """Again, it knows nothing of who was on."""
        self.stamp += 1; self.players = {}; self.up = True
        self.game = soon(lambda: bound(self.port)); self.door = soon(lambda: socket.create_server(("127.0.0.1", self.agent), backlog=64))
        threading.Thread(target=self.play, args=(self.game,), daemon=True).start(); threading.Thread(target=self.listen, args=(self.door,), daemon=True).start()

    def stop(self, agent_only=False):
        self.up = agent_only
        for s in (self.door,) if agent_only else (self.game, self.door):
            try: s.shutdown(socket.SHUT_RDWR)  # on Linux, one that a thread waits on keeps its port until that wakes up
            except OSError: pass  # which it does all the same
            s.close()

    def send(self, game, data, to):
        try: game.sendto(data, to)
        except OSError: pass  # stopped meanwhile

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
        if own := self.answer_query(p): self.send(game, own, sender)
        elif p.startswith(OOB + b"getstatus") or p.startswith(OOB + b"getinfo"):
            word = p[4:].split()[0]; text = b" ".join(p[4:].split()[1:]).decode()
            people = [f'0 999 "bot{i}"' for i in range(self.bots)] + [f'0 50 "{x["name"]}"' for x in self.players.values()]; info = rf"\build\1154\sv_hostname\Server {self.number}\hostname\Server {self.number}\mapname\{self.map}\sv_maxclients\{self.slots}\challenge\{text}"
            answer = f"infoResponse\n{info}\\clients\\{len(people)}" if word == b"getinfo" else "\n".join(["statusResponse", info, *people, ""])
            self.send(game, OOB + answer.encode(), sender)
        elif p.startswith(OOB + b"connect "): self.send(game, OOB + b"connectResponse", sender)
        elif p[:4] != OOB and (n := struct.unpack_from("<h", p, 4)[0]) in self.players: self.first.setdefault(n, time.time()); self.send(game, struct.pack("<I", 5) + b"play", sender)

    def listen(self, door):
        while True:
            try: s, _ = door.accept()
            except OSError: return
            try:
                with s:
                    s.settimeout(2); data = b""
                    while b"\n" not in data: data += more(s)
                    head, _, body = data.partition(b"\n"); _, command, arg, size = head.decode().split(" ")
                    while len(body) < int(size): body += more(s)
                    if command == "follow": threading.Thread(target=self.follow, args=(s.dup(), arg), daemon=True).start(); continue
                    try: text, payload = self.answer(command, arg, body); ok = "ok"
                    except LookupError as e: ok, text, payload = "err", str(e.args[0]), b""
                    s.sendall(f"{ok} {len(payload)} {text}\n".encode() + payload)
            except OSError: pass

    def follow(self, s, arg):
        """Sends the log as it grows. For the test it counts bytes, not lines, and keeps what is after self.kept."""
        if not self.follows: s.sendall(b"err 0 unknown command\n"); s.close(); return
        self.asked.append(f"follow {arg}"); at = len(self.log) if ":" not in arg else int(arg.split(":")[1]) if arg.startswith(f"{self.stamp}:") else 0; first = True; cut = self.cuts
        try:
            s.sendall(b"ok 0 log\n")
            while self.up and self.cuts == cut:
                missed = max(0, self.kept - at); at = max(at, self.kept); new = self.log[at:]; at += len(new)
                if new or missed or first: s.sendall(f"{self.stamp}:{at} {missed} {len(new)}\n".encode() + new)
                first = False; time.sleep(.02)
        except OSError: pass
        s.close()

    def answer(self, command, arg, body):
        self.asked.append(command); number = lambda: int(arg) if int(arg) in self.players else (_ for _ in ()).throw(LookupError("no such client"))
        if command == "roster":
            lines = "".join(f"{p['id']} 50 {n} {p.get('emulated', 0)} 0 0 {p['address']} {p['name']}\n" for n, p in self.players.items())
            return f"{self.slots} {self.stamp} {self.map} {self.mode} 1 0 {self.slots - len(self.players) - self.bots} {self.bots} {self.number}", lines.encode()
        if command == "events": typed, self.typed = self.typed, []; return "", "".join(l + "\n" for l in typed).encode()
        if command == "export": return "", json.dumps([number(), self.players[int(arg)]]).encode()
        if command == "import":
            n, p = json.loads(body)
            if len(self.players) >= self.slots: raise LookupError("server is full")
            self.players[n] = p; return f"{self.map} {self.mode}", b""
        if command == "release": self.players.pop(int(arg), None); return "", b""
        if command == "version": return self.version, self.platform
        if command == "tell": self.told.append((number(), body.decode("latin-1"))); return "", b""
        if command == "kick": self.players.pop(number()); return "", b""
        if command == "address": n, address = arg.split(","); self.players[int(n)]["address"] = address; self.addressed.setdefault(int(n), time.time()); return "", b""
        if command == "listing": self.reported = (int(arg), body.decode("latin-1").split("\n")); return "", b""
        return "", b""


class Player:
    """Plays through the proxy, having got onto a server by itself, as when the proxy has just restarted."""
    everyone = []

    def __init__(self, name, number, server, proxy_port):
        self.name, self.number, self.sequence, self.maps, self.gone, self.quiet, self.heard = name, number, 1, [], None, False, time.time()
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); self.sock.bind(("127.0.0.1", 0)); self.sock.setblocking(False); self.to = ("127.0.0.1", proxy_port)
        server.players[number] = {"id": str(1000 + number), "name": name, "address": f"127.0.0.1:{self.sock.getsockname()[1]}"}
        if not Player.everyone: threading.Thread(target=Player.play, daemon=True).start()
        Player.everyone.append(self); self.longest = 0

    @staticmethod
    def play():
        while True:
            for p in list(Player.everyone):
                if p.quiet: continue
                try: p.sock.sendto(struct.pack("<IhBii", p.sequence, p.number, 7, 0, 0) + b"\1", p.to); p.sequence += 1
                except OSError: pass
                while True:
                    try: data = p.sock.recv(65535)
                    except ConnectionResetError: continue
                    except OSError: break
                    p.longest = max(p.longest, time.time() - p.heard); p.heard = time.time()
                    if data.startswith(OOB + b"loadingnewmap"): p.maps.append(data.split(b"\n")[1].decode())
                    elif data.startswith(OOB + b"disconnect"): p.gone = True
            time.sleep(.05)

    def leave(self): self.quiet = True


class Proxy:
    def __init__(self, source, control=27002):
        self.place = tempfile.mkdtemp(prefix="plulocity-"); self.folder, self.config = os.path.join(self.place, "proxy"), os.path.join(self.place, "config")
        shutil.copytree(source, self.folder); os.makedirs(self.config); self.plugins = os.path.join(self.config, "plugins"); self.control_port, self.environment, self.process, self.said = control, {}, None, ""
        self.write("proxy.json", {"admin": f"127.0.0.1:{control}"}); os.makedirs(self.plugins)

    def path(self, name): return os.path.join(self.config, *name.split("/"))
    def write(self, name, content):
        path = self.path(name); os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path + ".part", "w", encoding="utf-8", newline="\n") as f: f.write(content if isinstance(content, str) else json.dumps(content, indent=2))
        os.replace(path + ".part", path)
    def remove(self, name): path = self.path(name); shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)
    def network(self, folder, port, servers, /, game="t4mp", **more): self.write(f"networks/{folder}/network.json", {"game": game, "listen": f"127.0.0.1:{port}", "servers": {n: s.config for n, s in servers.items()}, **more})

    def start(self, text="listening on", seconds=15):
        """Starts it, waits until it has said something, and returns how long that took."""
        self.mark = len(self.said); began = time.time()
        self.process = subprocess.Popen(["dotnet", os.path.join(self.folder, "Plulocity.Proxy.dll"), self.path("proxy.json")], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", env={**os.environ, "PLULOCITY_SECRET": SECRET, **self.environment})
        threading.Thread(target=self.read, args=(self.process,), daemon=True).start(); self.wait(text, seconds); return time.time() - began
    def read(self, process):
        for line in process.stdout: self.said += line
    def stop(self):
        if self.process: self.process.kill(); self.process.wait(); self.process = None; time.sleep(.1)
    @property
    def news(self): return self.said[self.mark:]
    def listen(self): self.mark = len(self.said)
    def wait(self, pattern, seconds=8): return until(lambda: re.search(pattern, self.news), seconds)
    def close(self): self.stop(); shutil.rmtree(self.place, ignore_errors=True)
    def control(self, line, seconds=20):
        with socket.create_connection(("127.0.0.1", self.control_port), 5) as s:
            s.settimeout(seconds); s.sendall(line.encode() + b"\n"); s.shutdown(socket.SHUT_WR); out = b""
            while chunk := s.recv(65536): out += chunk
        return out.decode().strip()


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
