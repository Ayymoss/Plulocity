"""Who a -lan server of ours takes: test_announced.py AGENT_PORT GAME_PORT GAME [direct ADDRESS]. Its proxy has to be stopped.

In every game of Plutonium's: what a server wants to be told in a login besides that is in its answer to getinfo, and in what
Modern Warfare 3 says to a wrong one. This plays the proxy. Not with the bots of test_bots.py on, which
fill a zombies server. With "direct" it is only someone who comes to the server itself, from another address.
"""
import os, re, socket, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
OOB = b"\xff" * 4; AGENT, GAME_PORT, GAME = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3]; HOST = sys.argv[5] if "direct" in sys.argv else "127.0.0.1"
IW5 = GAME[:3] == "iw5"; PROTOCOL = os.environ.get("PROTOCOL"); failed = []; at = 1000 + int(time.time()) % 20000
last = b""
def check(ok, what): print("PASS" if ok else "FAIL", what, "" if ok else last[:90], flush=True); ok or failed.append(what)
def talk(s, data):
    s.send(OOB + data); end = time.time() + 2
    while time.time() < end:
        try: r = s.recv(4096)
        except TimeoutError: return b""
        if r[:4] == OOB: return r[4:]
    return b""


def join(*a, **k):
    """As a game does, which asks again while nobody answers. And while the last player's slot is not free yet."""
    global last
    for _ in range(8):
        last = try_once(*a, **k)
        if last and b"FULL" not in last.upper(): break
        time.sleep(1)
    return last
def whole(account): return f"01000000{account:0>8}" if IW5 else f"{account:0>16}"
def wants():
    """What the server compares with its own."""
    with new() as s: s.connect((HOST, GAME_PORT)); s.settimeout(2); info = talk(s, b"getinfo x").decode("latin-1").split("\\"); info = dict(zip(info[1::2], info[2::2]))
    said = "".join(rf"\{k}\{info[k]}" for k in ("netfieldchk", "sessionmode", "checksum") if k in info and GAME[:2] in ("t6", "iw"))
    if not IW5: return said
    version = check = 0
    for _ in range(2):
        r = try_once(new(), "", more=said + rf"\statver\{version} {check}").decode("latin-1"); right = re.findall(r"(\d+)\D*$", r)
        if "Stat version" in r: version = right[0]
        elif "Stat format" in r: check = right[0]
    return said + rf"\statver\{version} {check}"
def ids(account): return rf"\steamid\{account:0>8}01000000\bdOnlineUserID\{1 << 56 | int(account, 16):{"x" if GAME == "t5mp" else "d"}}" if GAME[:2] == "t5" else rf"\xuid\{account if GAME[:2] == "t4" else whole(account)}"
numbers = {}  # by socket, as a game that asks again says the same
MORE, revision = "", 5417
def try_once(s, extra="", account="1a2b", name="Made", more=None):
    global at, revision; at += 1; number = numbers.setdefault(s, at); s.connect((HOST, GAME_PORT)); s.settimeout(1); ask = lambda: talk(s, (f'getchallenge 0 "{whole(account)}" {"0" * 32} "offline" {revision}' if IW5 else f'getchallenge {account} "offline" {revision}').encode()); r = ask()
    if newer := re.search(rb"outdated \(r\d+ against r(\d+)", r): revision = int(newer[1]); time.sleep(1); r = ask()  # Modern Warfare 3 only takes Plutonium's own
    m = re.search(rb"challengeResponse (-?\d+)", r)
    return talk(s, rf'connect {whole(account) + " " if IW5 else ""}"{extra}\challenge\{m[1].decode()}\qport\{number}\protocol\{PROTOCOL}\name\{name}\rate\25000\snaps\20\cl_voice\1\password\x\xnaddr\0a0a0a0a{ids(account)}{MORE if more is None else more}"'.encode()) if m else b"no challenge"
def new(): return socket.socket(socket.AF_INET, socket.SOCK_DGRAM)


if "direct" in sys.argv: r = join(new()); print("LET IN" if r.startswith(b"connectResponse") else "REFUSED", r[:80]); sys.exit()
import link
if not PROTOCOL and GAME[:2] in ("t6", "iw"):
    with new() as s: s.connect((HOST, GAME_PORT)); s.settimeout(2); PROTOCOL = re.search(rb"protocol.(\d+)", talk(s, b"getinfo x"))[1].decode()
if not PROTOCOL: lane = link.AsProxy(AGENT, lane=0); PROTOCOL = lane.ask("dvar.get", link.pack((1, "protocol")))[2].decode(); lane.close()
MORE = wants()
def expect(key="", account=0x1a2b, name=b"Made"): ok = link.ask(AGENT, "login.expect", payload=link.pack((1, key), (2, account), (3, name), (4, "1.2.3.4:5"), (5, 15))); assert ok[0], ok
def on(): return link.ask(AGENT, "roster")[2].decode("latin-1").count(" Made")
def leave():
    for l in link.ask(AGENT, "roster")[2].decode("latin-1").splitlines(): link.ask(AGENT, "release", l.split()[2])
    time.sleep(4)  # for as long as their slot is closing, it counts as taken, and they are not answered


let_in = lambda r: r.startswith(b"connectResponse"); key = "0123456789abcdef0123456789abcdef"
check(not let_in(join(new())), "nobody announced: refused"); expect(key); check(not let_in(join(new())), "announced with a key, and without it in the login: refused"); check(not let_in(join(new(), rf"\plulocity\{key}", account="1a2c")), "with it, but another account: refused")
one = new(); check(let_in(join(one, rf"\plulocity\{key}")), "with it: let in"); time.sleep(.5); n = on(); check(n == 1, f"one is on ({n})"); check(not let_in(join(new(), rf"\plulocity\{key}")), "with the same key again, from elsewhere: refused"); time.sleep(.5); n = on()
# Black Ops II lets go of whoever is on with the same account before it asks anyone. Another reason why nobody but the proxy may reach a server.
check(n == (GAME[:2] != "t6"), f"the first is {'still on' if n else 'out, as that game does by itself'}"); leave()
r = link.ask(AGENT, "login.expect", payload=link.pack((2, 0x1a2b), (3, b"Made"), (4, "1.2.3.4:5"), (5, 15))); check(not r[0] and not let_in(join(new())), f"nobody is announced without a key ({r[1]})"); expect(key); check(let_in(join(new(), rf"\plulocity\{key}")), "with it again: let in"); leave()
print("PASS" if not failed else f"FAIL {len(failed)}"); sys.exit(bool(failed))
