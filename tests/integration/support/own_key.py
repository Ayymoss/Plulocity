"""Logs in to Modern Warfare 2 (IW4x) and Black Ops III (Ezz BOIII) as their players do: with a key that the player's game has made for itself."""
import hashlib, os, random, socket, struct, sys, time

OOB = b"\xff" * 4
# The curve P-521, which is what both use.
P = 2 ** 521 - 1
N = 2 ** 521 - 0x5ae79787c40d069948033feb708f65a2fc44a36477663b851449048e16ec79bf7
G = (0xc6858e06b70404e9cd9e3ecb662395b4429c648139053fb521f828af606b4d3dbaa14b5e77efe75928fe1dc127a2ffa8de3348b3c1856a429bf97e7e31c2e5bd66,
     0x11839296a789a3bc0045c8a5fb42c7d1bd998f54449579b446817afbd17273e662c97ee72995ef42640c550b9013fad0761353c7086a272c24088be94769fd16650)


def plus(a, b):
    if a is None or b is None: return a or b
    if a[0] == b[0] and (a[1] + b[1]) % P == 0: return None
    m = (3 * a[0] * a[0] - 3) * pow(2 * a[1], -1, P) if a == b else (b[1] - a[1]) * pow(b[0] - a[0], -1, P)
    x = (m * m - a[0] - b[0]) % P; return x, (m * (a[0] - x) - a[1]) % P
def times(k, point):
    out = None
    while k: out, point, k = plus(out, point) if k & 1 else out, plus(point, point), k >> 1
    return out
def tagged(tag, body): return bytes([tag]) + (bytes([len(body)]) if len(body) < 128 else bytes([129, len(body)])) + body
def integer(n): return tagged(2, n.to_bytes(n.bit_length() // 8 + 1, "big"))


class Key:
    def __init__(self): self.secret = random.SystemRandom().randrange(1, N); self.point = times(self.secret, G)
    @property
    def public(self): return b"\4" + b"".join(c.to_bytes(66, "big") for c in self.point)
    @property
    def account(self): return struct.unpack("<Q", hashlib.sha1(self.public).digest()[:8])[0]
    # As libtomcrypt writes one.
    @property
    def exported(self): return tagged(48, tagged(3, b"\7\0") + integer(66) + integer(self.point[0]) + integer(self.point[1]))
    def sign(self, digest):
        e = int.from_bytes(digest[:66], "big"); e >>= max(0, 8 * len(digest[:66]) - 521); k = random.SystemRandom().randrange(1, N); r = times(k, G)[0] % N
        return tagged(48, integer(r) + integer(pow(k, -1, N) * (e + r * self.secret) % N))


def ask(s, to, text, start, tries=4):
    for _ in range(tries):
        s.sendto(OOB + text, to); until = time.time() + 1
        while time.time() < until:
            try: data = s.recv(9999)
            except OSError: break
            if data[4:4 + len(start)] == start: return data[4 + len(start):]
            if data[4:9] == b"error": return data[4:]
    return None


def answer(s, *packets, to, tries=3):
    """What the server says to a login."""
    for _ in range(tries):
        for p in packets: s.sendto(p, to)
        until = time.time() + 1.5
        while time.time() < until:
            try: data = s.recv(9999)
            except OSError: break
            for word in (b"connectResponse", b"error"):
                if word in data[:24]: return data[data.index(word):].split(b"\0")[0].decode("latin-1")
    return None


def info(**values): return "".join(f"\\{k}\\{v}" for k, v in values.items())


# What its servers want to hear about the game's files.
IW4X_FILES = {"checksum": -1740007858, "statver": "161 2424652939"}


def iw4x(to, name, key=None, claims=None, s=None, number=None):
    """With no key, only a claim to be someone. Returns the answer, and the socket."""
    s = s or socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.settimeout(1); number = number or random.randrange(1000, 30000); id = claims or key.account
    challenge = ask(s, to, f'getchallenge 0 "{id:016x}"'.encode(), b"challengeResponse ")
    if challenge is None or challenge.startswith(b"error"): return challenge, s
    challenge = challenge.split(b"\0")[0].split()[0].decode()
    text = f'connect {id:016x} "{info(cg_predictItems=1, rate=25000, snaps=20, protocol=0x99, **IW4X_FILES, challenge=challenge, qport=number, name=name, xuid=f"{id:016x}", steamid=f"{id & 0xFFFFFFFF:08x}{id >> 32:08x}", invited=1)}"'.encode()
    def part(n, b): return bytes([n << 3 | 2]) + (bytes([len(b)]) if len(b) < 128 else bytes([len(b) & 127 | 128, len(b) >> 7])) + b
    body = (part(1, key.sign(challenge.encode())) + part(2, key.public) + part(3, b"\1") if key else b"") + part(4, text)
    return answer(s, OOB + b"connect " + body, to=to), s


def boiii(to, name, key):
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.settimeout(1); asked = ask(s, to, b"getchallenge", b"getChallengeResponse ")
    if asked is None: return None, s
    text = f'connect "{info(cg_predictItems=1, rate=25000, snaps=20, protocol=18532, netfieldchk=1555298985, sessionmode="mp", xnaddr="e9" * 37, natType=2, challenge=0, qport=random.randrange(1, 60000), name=name, xuid=f"{key.account:x}")}"'.encode()
    long = lambda b: struct.pack("<I", len(b)) + b
    whole = long(key.exported) + long(key.sign(hashlib.sha512(asked[-32:]).digest())) + struct.pack("<i", 0) + long(b"") + long(text)
    pieces = [whole[i:i + 1024] for i in range(0, len(whole), 1024)]; which = random.randrange(1 << 40)
    return answer(s, *[OOB + b"connect " + struct.pack("<QII", which, len(pieces), i) + p for i, p in enumerate(pieces)], to=to), s


if __name__ == "__main__":  # own_key.py iw4x|boiii HOST:PORT [CLAIM]
    host, port = sys.argv[2].split(":"); to = host, int(port); key = Key(); claim = int(sys.argv[3], 16) if len(sys.argv) > 3 else None
    if sys.argv[1] == "iw4x": print("with a key:", iw4x(to, "Keyed", key)[0]); claim and print("claims only:", iw4x(to, "Claimer", claims=claim)[0])
    else: print("with a key:", boiii(to, "Keyed", key)[0])
