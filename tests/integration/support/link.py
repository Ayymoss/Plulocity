"""The messages of src/contract/link.proto, without any library: as the proxy towards an agent, as an agent towards the proxy, and as an admin tool.

As the proxy it needs the proxy's key: proxy.pem in PLULOCITY_KEYS, or in config/keys of the current folder.
"""
import base64, hashlib, hmac, os, re, select, socket, ssl, struct, sys, threading, time

HELLO, STATE, EVENT, COMMAND, RESULT, ALIVE = range(1, 7)
ADMIN, MOVES = 0, 1

# ---- Protobuf ----

def varint(n):
    n &= (1 << 64) - 1; out = b""
    while n > 127: out += bytes((n & 127 | 128,)); n >>= 7
    return out + bytes((n,))
def zigzag(n): return n << 1 ^ n >> 63
def unzigzag(n): return n >> 1 ^ -(n & 1)
def pack(*fields):
    """(number, value) with an int, str or bytes. What is 0 or empty is left out, unless there is a third item."""
    out = b""
    for number, value, *always in fields:
        if value in (0, "", b"", None, False) and not always: continue
        if isinstance(value, (int, bool)): out += varint(number << 3) + varint(int(value))
        else: value = value.encode() if isinstance(value, str) else value; out += varint(number << 3 | 2) + varint(len(value)) + value
    return out
def unpack(data):
    """{number: [values]}"""
    at, out = 0, {}
    def number():
        nonlocal at
        value = shift = 0
        while True:
            b = data[at]; at += 1; value |= (b & 127) << shift; shift += 7
            if b < 128: return value
    while at < len(data):
        key = number()
        if key & 7 == 0: value = number()
        elif key & 7 == 2: size = number(); value = data[at:at + size]; at += size
        else: raise ValueError(f"wire type {key & 7}")
        out.setdefault(key >> 3, []).append(value)
    return out
def one(fields, number, otherwise=0): return fields.get(number, [otherwise])[-1]
def text(fields, number): return one(fields, number, b"").decode("utf-8", "replace")

class Message:
    def __init__(self, data):
        f = unpack(data); self.kind, self.server, self.start, self.sequence, self.request, self.type, self.body, self.at = one(f, 1), text(f, 2), one(f, 3), one(f, 4), one(f, 5), text(f, 6), one(f, 7, b""), one(f, 8)
    @property
    def fields(self): return unpack(self.body)
def message(kind, body=b"", type="", server="", start=0, sequence=0, request=0, at=0): return pack((1, kind), (2, server), (3, start), (4, sequence), (5, request), (6, type), (7, body, True), (8, at))

# ---- keys ----

def url64(b): return base64.urlsafe_b64encode(b).decode().rstrip("=")
class Key:
    """The proxy's own, from its file."""
    def __init__(self, folder=None):
        self.path = os.path.join(folder or os.environ.get("PLULOCITY_KEYS") or "config/keys", "proxy.pem"); pem = open(self.path).read()
        self.certificate, private = (base64.b64decode(re.search(f"BEGIN {what}-----(.*?)-----END", pem, re.S)[1]) for what in ("CERTIFICATE", "PRIVATE KEY"))
        self.number = private[private.index(b"\x02\x01\x01\x04\x20") + 5:][:32]; self.fingerprint = url64(hashlib.sha256(self.certificate).digest())
        self.context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); self.context.load_cert_chain(self.path)
    def secret(self, whom): return url64(hmac.new(self.number, b"plulocity/" + whom.encode(), "sha256").digest())[:32]
    @property
    def agents(self): return self.secret("agents")
    @property
    def line(self): return f"{self.fingerprint}.{self.agents}"
    def tool(self, network, role="run"): return self.secret(f"tool/{network}/{role}")
_keys = {}
def own_key():
    folder = os.environ.get("PLULOCITY_KEYS") or os.path.abspath("config/keys")
    return _keys.setdefault(folder, None) or _keys.update({folder: Key(folder)}) or _keys[folder]

# ---- connections ----

class Stream:
    """A TLS connection that one thread reads while others write. Python 3.14 itself can crash on that, so only one of them is at it at a time."""
    def __init__(self, tls): self.tls, self.patience, self.one = tls, tls.gettimeout(), threading.Lock(); tls.settimeout(0)
    def __getattr__(self, name): return getattr(self.tls, name)
    def settimeout(self, seconds): self.patience = seconds
    def shutdown(self, how): socket.socket.shutdown(self.tls, how)
    def close(self):
        with self.one: self.tls.close()
    def once(self, work):
        """As soon as the connection is ready for it."""
        end = None if self.patience is None else time.time() + self.patience
        while True:
            with self.one:
                try: return work()
                except ssl.SSLWantReadError: writes = False
                except ssl.SSLWantWriteError: writes = True
            if end and time.time() > end: raise TimeoutError("timed out")
            self.ready(writes)
    def ready(self, writes):
        if (number := self.tls.fileno()) < 0: raise ConnectionError("closed")
        if not hasattr(select, "poll"): select.select([] if writes else [number], [number] if writes else [], [], .2); return  # Windows
        p = select.poll(); p.register(number, select.POLLOUT if writes else select.POLLIN); p.poll(200)
    def recv(self, size): return self.once(lambda: self.tls.recv(size))
    def sendall(self, data):
        rest = memoryview(data)
        while rest: rest = rest[self.once(lambda: self.tls.send(rest)):]


class Lane:
    def __init__(self, stream): self.stream = Stream(stream); self.lock = threading.Lock()
    def send(self, data):
        with self.lock: self.stream.sendall(struct.pack("<I", len(data)) + data)
    def exactly(self, size):
        data = b""
        while len(data) < size:
            if not (part := self.stream.recv(min(65536, size - len(data)))): raise ConnectionError("it hung up")
            data += part
        return data
    def raw(self): return self.exactly(struct.unpack("<I", self.exactly(4))[0])
    def read(self): return Message(self.raw())
    def close(self):
        try: self.stream.close()
        except OSError: pass

def client_context():
    c = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT); c.check_hostname = False; c.verify_mode = ssl.CERT_NONE
    return c

class AsProxy(Lane):
    """To an agent. `since` is (start, sequence), and None begins with what happens next."""
    def __init__(self, port, host="127.0.0.1", lane=MOVES, since=None, key=None, timeout=6):
        key = key or own_key(); s = socket.create_connection((host, port), timeout); s.settimeout(timeout); s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        try:
            super().__init__(key.context.wrap_socket(s, server_side=True)); self.hello = self.read().fields
            if text(self.hello, 2) != key.agents: raise PermissionError("another secret")
            self.send(message(HELLO, pack((1, 1), (11, lane), *([(6, pack((2, since[0]), (3, since[1])), True)] if since else [])))); self.requests = 0; self.others = []
        except BaseException: s.close(); raise
    def ask(self, type, body):
        """Whatever else comes meanwhile is kept in others."""
        self.requests += 1; mine = self.requests; self.send(message(COMMAND, body, type, request=mine)); output = b""
        while True:
            m = self.read()
            if m.kind != RESULT or m.request != mine: self.others.append(m); continue
            r = m.fields; output += one(r, 3, b"")
            if not one(r, 4): return one(r, 1), text(r, 2), output, bool(one(r, 5))

def person(data):
    p = unpack(data); score = one(p, 7)
    return dict(connection=one(p, 1), id=text(p, 2), name=text(p, 3), slot=one(p, 4), bot=one(p, 5), ping=one(p, 6), score=score - (1 << 64) if score >> 63 else score, address=text(p, 8), arriving=one(p, 9), emulated=one(p, 10), client=unzigzag(one(p, 11)), confirmed=one(p, 12))
def state(body):
    s = unpack(body)
    return dict(map=text(s, 1), mode=text(s, 2), slots=one(s, 3), hostname=text(s, 4), players=[person(p) for p in s.get(5, [])], match=one(s, 6), over=one(s, 7), free=one(s, 8), more=text(s, 10), proxy_address=text(s, 11),
                dvars={text(d, 1): text(d, 2) for d in map(unpack, s.get(12, []))}, online=one(s, 13), open=one(s, 14), first=one(s, 15), address=text(s, 16), unmanaged=one(s, 17), game=text(s, 18))

def only_for(*stacks):
    """For what has a stack's addresses in it: another one may be in use, by someone who is playing."""
    if "THROWAWAY" in os.environ: return  # made by scripts/try-update, with a network of its own
    keys = os.environ.get("PLULOCITY_KEYS"); folder = os.path.basename(os.path.dirname(os.path.abspath(keys))) if keys else os.path.basename(os.getcwd())
    if folder not in stacks: sys.exit(f"this is for {' and '.join(stacks)}, and not for {folder}")

def ask(port, command, arg="-", payload=b"", host="127.0.0.1", patience=20):
    """One request to an agent: (whether it did it, what it said, what came with that)."""
    if command == "roster":  # who is on, in one line for each
        lane = AsProxy(port, host, ADMIN)
        try:
            while (m := lane.read()).kind != STATE: pass
        finally: lane.close()
        s = state(m.body); people = [p for p in s["players"] if not p["bot"]]
        head = f"{s['slots']} {m.start} {s['map']} {s['mode']} {s['match']} {s['over']} {s['free']} {len(s['players']) - len(people)} {s['proxy_address']}" + (" " + s["more"] if s["more"] else "")
        return True, head, "".join(f"{p['id'] or '-'} {p['ping']} {p['client']} {p['emulated']} {p['score']} {p['arriving']} {p['address'] or '-'} {p['name']}\n" for p in people).encode("latin-1", "replace")
    lane = AsProxy(port, host)
    try: outcome, said, output, _ = lane.ask("agent." + {"export": "copy"}.get(command, command), pack((1, arg), (2, payload), (3, 5000), (7, command == "import" and payload[8] >> 1 & 1)))  # the last: the proxy is certain who they are. For test players, their copy has that
    finally: lane.close()
    if command == "export" and not outcome: output = one(unpack(output), 2, b"")
    if said == "loading a map" and command in ("import", "release") and patience > 0: time.sleep(.5); return ask(port, command, arg, payload, host, patience - 1)
    return outcome == 0, said, output

class Tool(Lane):
    """An admin tool, as IW4MAdmin is one. Reads in the background: see states, events and results."""
    def __init__(self, at, network, role="run", since={}, key=None, secret=None, comes_back=False, speaks=1):
        self.speaks = speaks
        self.at, self.network, self.role, self.since, self.key, self.given, self.comes_back = at, network, role, dict(since), key or own_key(), secret, comes_back
        self.states, self.events, self.results, self.asked, self.gaps, self.repeats, self.problem, self.leaving, self.news = {}, [], {}, 0, 0, 0, None, False, threading.Condition(); self.times = []; self.clocks, self.ages = {}, []
        self.connect(); self.reading = threading.Thread(target=self.run, daemon=True); self.reading.start()
    def connect(self):
        s = socket.create_connection(self.at, 5); s.settimeout(20); s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1); super().__init__(client_context().wrap_socket(s))
        if url64(hashlib.sha256(self.stream.getpeercert(True)).digest()) != self.key.fingerprint: raise PermissionError("not that proxy")
        self.send(message(HELLO, pack((1, self.speaks), (2, self.given or self.key.tool(self.network, self.role)), (3, "test"), *((6, pack((1, name), (2, start), (3, number)), True) for name, (start, number) in self.since.items()))))
        self.hello = self.read().fields; self.last_sign = time.time()
    def run(self):
        while not self.leaving:
            try:
                while True: self.take(self.read())
            except (OSError, ValueError, IndexError) as e: self.problem = e
            if not self.comes_back or self.leaving: return
            while not self.leaving:
                time.sleep(.2)
                try: self.connect(); break
                except OSError: pass
    def take(self, m):
        if m.kind == ALIVE and m.request: self.send(message(ALIVE, request=m.request))
        with self.news:
            if m.kind == ALIVE and m.server: self.clocks[m.server] = one(m.fields, 4) - time.time() * 1000
            if m.kind == STATE: self.states[m.server] = state(m.body) | dict(start=m.start, sequence=m.sequence)
            if m.kind == EVENT:
                start, number = self.since.get(m.server, (m.start, m.sequence - 1))
                if m.start == start and m.sequence <= number: self.repeats += 1
                elif m.start == start and m.sequence > number + 1: self.gaps += m.sequence - number - 1
                self.since[m.server] = (m.start, m.sequence); self.events.append(m); self.times.append(time.time()); self.ages.append((time.time() * 1000 + self.clocks[m.server] - m.at) / 1000 if m.server in self.clocks else None)
            if m.kind == RESULT: self.results.setdefault(m.request, []).append(m.fields)
            self.news.notify_all()
    def wait(self, condition, seconds=8):
        with self.news: self.news.wait_for(condition, seconds); return condition()
    def command(self, server, type, body=b"", seconds=20):
        """(outcome, reason, output), with outcome None if there was no answer."""
        with self.news: self.asked += 1; mine = self.asked
        self.send(message(COMMAND, body, type, server, request=mine)); done = lambda: (r := self.results.get(mine)) and not one(r[-1], 4) and r
        r = self.wait(done, seconds)
        return (one(r[-1], 1), text(r[-1], 2), b"".join(one(x, 3, b"") for x in r)) if r else (None, "no answer", b"")
    def exec(self, server, command, seconds=20): return self.command(server, "exec", pack((1, command), (2, 1)), seconds)
    def who(self, name):
        """(server, person) by name, or None."""
        with self.news: return next(((server, p) for server, s in self.states.items() for p in s["players"] if p["name"] == name), None)
    def of(self, type, server=None): return [m for m in list(self.events) if m.type == type and server in (None, m.server)]
    def lines(self, server=None): return [one(m.fields, 1, b"").decode("latin-1") for m in self.of("log", server)]
    def leave(self):
        """Not while it is still read from: the next connection can have the same handle, and would lose what the old one takes."""
        self.leaving = True
        try: self.stream.shutdown(socket.SHUT_RDWR)
        except OSError: pass
        if threading.current_thread() is not self.reading: self.reading.join(5)
        self.close()
