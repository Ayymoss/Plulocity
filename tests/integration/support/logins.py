"""Logs in to a -lan server of Plutonium's as a game does. This plays the proxy, whose place the test has to be at."""
import re, socket, time
import link
OOB = b"\xff" * 4


def new(): return socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
def talk(s, data):
    s.send(OOB + data); end = time.time() + 2
    while time.time() < end:
        try: r = s.recv(4096)
        except TimeoutError: return b""
        if r[:4] == OOB: return r[4:]
    return b""


class Logins:
    def __init__(s, game, port, agent=None, host="127.0.0.1", protocol=None):
        """Without an agent, only to be refused."""
        s.game, s.port, s.agent, s.host, s.protocol, s.is_iw5 = game, port, agent, host, protocol, game[:3] == "iw5"
        s.at, s.numbers, s.challenges, s.last, s.more, s.revision = 1000 + int(time.time()) % 20000, {}, {}, b"", "", 5417  # numbers: by socket, as a game that asks again says the same
        if not agent: return
        if not s.protocol and game[:2] in ("t6", "iw"):
            with new() as one: one.connect((host, port)); one.settimeout(2); s.protocol = re.search(rb"protocol.(\d+)", talk(one, b"getinfo x"))[1].decode()
        if not s.protocol: lane = link.AsProxy(agent, lane=0); s.protocol = lane.ask("dvar.get", link.pack((1, "protocol")))[2].decode(); lane.close()
        s.more = s.wants()

    def expect(s, key="", account=0x1a2b, name=b"Made"): ok = link.ask(s.agent, "login.expect", payload=link.pack((1, key), (2, account), (3, name), (4, "1.2.3.4:5"), (5, 15))); assert ok[0], ok

    def join(s, *a, **k):
        """As a game does, which asks again while nobody answers. And while the last player's slot is not free yet."""
        for _ in range(8):
            s.last = s.try_once(*a, **k)
            if s.last and b"FULL" not in s.last.upper(): break
            time.sleep(1)
        return s.last

    def whole(s, account): return f"01000000{account:0>8}" if s.is_iw5 else f"{account:0>16}"

    def wants(s):
        """What the server compares with its own."""
        with new() as one: one.connect((s.host, s.port)); one.settimeout(2); info = talk(one, b"getinfo x").decode("latin-1").split("\\"); info = dict(zip(info[1::2], info[2::2]))
        said = "".join(rf"\{k}\{info[k]}" for k in ("netfieldchk", "sessionmode", "checksum") if k in info and s.game[:2] in ("t6", "iw"))
        if not s.is_iw5: return said
        version = check = 0
        for _ in range(2):
            r = s.try_once(new(), "", more=said + rf"\statver\{version} {check}").decode("latin-1"); right = re.findall(r"(\d+)\D*$", r)
            if "Stat version" in r: version = right[0]
            elif "Stat format" in r: check = right[0]
        return said + rf"\statver\{version} {check}"

    def ids(s, account): return rf"\steamid\{account:0>8}01000000\bdOnlineUserID\{1 << 56 | int(account, 16):{"x" if s.game == "t5mp" else "d"}}" if s.game[:2] == "t5" else rf"\xuid\{account if s.game[:2] == "t4" else s.whole(account)}"

    def try_once(s, sock, extra="", account="1a2b", name="Made", more=None):
        s.at += 1; number = s.numbers.setdefault(sock, s.at); sock.connect((s.host, s.port)); sock.settimeout(1); ask = lambda: talk(sock, (f'getchallenge 0 "{s.whole(account)}" {"0" * 32} "offline" {s.revision}' if s.is_iw5 else f'getchallenge {account} "offline" {s.revision}').encode()); r = ask()
        if newer := re.search(rb"outdated \(r\d+ against r(\d+)", r): s.revision = int(newer[1]); time.sleep(1); r = ask()  # Modern Warfare 3 only takes Plutonium's own
        m = re.search(rb"challengeResponse (-?\d+)", r)
        if m: s.challenges[sock] = int(m[1])
        return talk(sock, rf'connect {s.whole(account) + " " if s.is_iw5 else ""}"{extra}\challenge\{m[1].decode()}\qport\{number}\protocol\{s.protocol}\name\{name}\rate\25000\snaps\20\cl_voice\1\password\x\xnaddr\0a0a0a0a{s.ids(account)}{s.more if more is None else more}"'.encode()) if m else b"no challenge"
