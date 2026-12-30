"""Who a -lan server of ours takes: test_announced.py AGENT_PORT GAME_PORT GAME [direct ADDRESS]. Its proxy has to be stopped.

World at War and Black Ops, where a login can be made up. This plays the proxy. Not with the bots of test_bots.py on, which
fill a zombies server. With "direct" it is someone at another address, who says
the right account and name at the wrong moment, and is started by the first with the command in DIRECT.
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
def ids(account): return rf"\steamid\{account:0>8}01000000\bdOnlineUserID\{1 << 56 | int(account, 16)}" if GAME[:2] == "t5" else rf"\xuid\{account if GAME[:2] == "t4" else whole(account)}"
def try_once(s, extra="", account="1a2b", name="Made"):
    global at; at += 1; s.connect((HOST, GAME_PORT)); s.settimeout(1); m = re.search(rb"challengeResponse (-?\d+)", talk(s, (f'getchallenge 0 "{whole(account)}" {"0" * 32} "offline" 5417' if IW5 else f'getchallenge {account} "offline" 5417').encode()))
    return talk(s, rf'connect {whole(account) + " " if IW5 else ""}"{extra}\challenge\{m[1].decode()}\qport\{at}\protocol\{PROTOCOL}\name\{name}\rate\25000\snaps\20\cl_voice\1\password\x\xnaddr\0a0a0a0a{ids(account)}"'.encode()) if m else b"no challenge"
def new(): return socket.socket(socket.AF_INET, socket.SOCK_DGRAM)


if "direct" in sys.argv: r = join(new()); print("LET IN" if r.startswith(b"connectResponse") else "REFUSED", r[:80]); sys.exit()
import link
if not PROTOCOL: lane = link.AsProxy(AGENT, lane=0); PROTOCOL = lane.ask("dvar.get", link.pack((1, "protocol")))[2].decode(); lane.close()
def expect(key="", account=0x1a2b, name=b"Made"): ok = link.ask(AGENT, "login.expect", payload=link.pack((1, key), (2, account), (3, name), (4, "1.2.3.4:5"), (5, 15))); assert ok[0], ok
def on(): return link.ask(AGENT, "roster")[2].decode("latin-1").count(" Made")
def leave():
    for l in link.ask(AGENT, "roster")[2].decode("latin-1").splitlines(): link.ask(AGENT, "release", l.split()[2])
    time.sleep(4)  # for as long as their slot is closing, it counts as taken, and they are not answered


let_in = lambda r: r.startswith(b"connectResponse"); key = "0123456789abcdef0123456789abcdef"
check(not let_in(join(new())), "nobody announced: refused"); expect(key); check(not let_in(join(new())), "announced with a key, and without it in the login: refused"); check(not let_in(join(new(), rf"\plulocity\{key}", account="1a2c")), "with it, but another account: refused")
one = new(); check(let_in(join(one, rf"\plulocity\{key}")), "with it: let in"); check(not let_in(join(new(), rf"\plulocity\{key}")), "with the same key again, from elsewhere: refused"); check(on() == 1, "one is on"); leave()
if GAME in ("t4sp", "t5mp"):  # no real login has been seen, so the proxy may have to do without its key
    if os.environ.get("DIRECT"):  # what to run for that. @ stands for the protocol
        expect(); r = os.popen(os.environ["DIRECT"].replace("@", PROTOCOL)).read().strip(); check(r.startswith("REFUSED"), f"announced without a key, and somebody at another address says the same first: {r[:90]}"); check(let_in(join(new())), "and the real one still gets in after that"); leave()
    expect(); check(let_in(join(new())), "announced without a key: let in"); leave(); check(not let_in(join(new())), "only once"); expect(); check(let_in(join(new())), "announced again, from another port: let in"); leave()
else: r = link.ask(AGENT, "login.expect", payload=link.pack((2, 0x1a2b), (3, b"Made"), (4, "1.2.3.4:5"), (5, 15))); check(not r[0] and not let_in(join(new())), f"nobody is announced without a key ({r[1]})"); expect(key); check(let_in(join(new(), rf"\plulocity\{key}")), "with it again: let in"); leave()
print("PASS" if not failed else f"FAIL {len(failed)}"); sys.exit(bool(failed))
