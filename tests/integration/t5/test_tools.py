"""Scripts, chat and admin tools with Black Ops. Like test_proxy, but needs ApiProbe in the proxy and api_probe.gsc in scripts/mp of both servers."""
import json, os, random, re, socket, struct, subprocess, time, urllib.request
from fake_player import ask
import player as t
from test_proxy import ALPHA, BRAVO, Door, Wrapped, failures, check, say

VIEW, PASSWORD = ("172.16.248.1", 29758), os.environ["RCON_PASSWORD"]
began = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()); numbers = {}


def events(kind):
    r = subprocess.run(["docker", "logs", "--since", began, "plut5t-proxy"], capture_output=True); return re.findall(rf"EVENT {kind} (.*)", (r.stdout + r.stderr).decode("utf-8", "replace"))


def rcon(address, command, password=PASSWORD):
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.settimeout(1); s.sendto(b"\xff" * 4 + f"rcon {password} {command}".encode(), address); out = b""
        try:
            while True: out += s.recv(4096).removeprefix(b"\xff" * 4 + b"print\n")
        except TimeoutError: return out.decode("latin-1")


def admin_tool():
    """What a real IW4MAdmin makes of it, if one is running."""
    try: servers = json.load(urllib.request.urlopen("http://127.0.0.1:1627/api/server", timeout=5))
    except OSError: return print("SKIP no IW4MAdmin")
    seen = {s["id"]: (s["clientCount"], sorted(p["name"] for p in s["players"])) for s in servers}; print("  ", seen)
    check(sorted(seen.values()) == [(0, []), (2, ["Tool0", "Tool1"]), (2, ["Tool0", "Tool1"])], "IW4MAdmin shows them on their server and on the network, and nobody else")


def main():
    door = Door(); time.sleep(2.5); crowd = []
    def run(seconds):
        end = time.time() + seconds
        while time.time() < end:
            for p in crowd: p.tick(); p.read()
            time.sleep(.02)
    def type_(p, text): numbers[p.qport] = numbers.get(p.qport, 0) + 1; say(p, numbers[p.qport], text); run(.6)
    def settle(server):  # as in test_proxy, but for several at once
        end = time.time() + 12
        while time.time() < end and not all(p.states > p.seen for p in crowd): run(.1)
        for p in crowd: p.seen = p.states; p.server_id = t.ident(server); m = t.me(server, p.qport); p.reliable = int(m["rel"]) if m else 0
        run(1)
        for flip in range(2):
            for p in crowd: p.server_id ^= 8
            run(.6)
        run(1.5); return all((m := t.me(server, p.qport)) and m["state"] == "5" for p in crowd)
    base = random.randrange(1000, 30000)
    for i in range(2):
        s = Wrapped(); s.greet(); q = base + i; ask(ALPHA[1], "import", payload=t.blob(q, 7, f"Tool{i}")); p = t.Player(q, ALPHA[0], 7); p.sock.close(); p.sock = s; p.seen = 0; crowd.append(p); run(.05)
    a, b = crowd; check(settle(ALPHA), "both in the game on alpha"); run(2)

    heard = events("ScriptMessage"); check(all(f"alpha Tool{i} hello Tool{i}" in heard for i in range(2)), f"scripts can speak to plugins {heard[:3]}")
    type_(a, "probe burst"); run(2); got = [int(x) for x in re.findall(r"alpha Tool0 echo burst(\d+)", "\n".join(events("ScriptMessage")))]; check(got == list(range(20)), f"and plugins to scripts, in order {got}")
    type_(a, "probe echo"); run(2); check(any(e == 'alpha Tool0 echo {"a": "b\\c", "n": [1, 2]}  two  spaces ; %s ^1\u00e9' for e in events("ScriptMessage")) and "alpha Tool0 echo " + "x" * 1000 in events("ScriptMessage"), "odd and long text survives both ways")
    type_(a, "probe server bravo probe"); run(1); check("bravo - echo to the server" in events("ScriptMessage"), "a whole server can be addressed")
    type_(a, "probe server alpha misuse"); run(1); type_(a, "probe server alpha probe"); run(1); check("alpha - echo to the server" in events("ScriptMessage") and t.me(ALPHA, a.qport) is not None, "a script error does not break the server")

    type_(b, "say hello everyone"); type_(b, "say_team hello team"); run(1); chat = events("PlayerChat"); check("Tool1 team=False hello everyone" in chat and "Tool1 team=True hello team" in chat, f"plugins see chat {chat}")

    port = b.sock.s.getsockname()[1]; row = next((l for l in rcon(("127.0.0.1", ALPHA[0]), "status").split("\n") if "Tool1" in l), ""); check(f"127.0.0.1:{port}" in row, f"a server's own status shows where a player really is: {row.strip()}")
    text = rcon(VIEW, "status"); rows = [l for l in text.split("\n") if "Tool" in l]; check(len(rows) == 2 and f"127.0.0.1:{port}" in text and "democlient" not in text, "the network's status shows both, and only people")
    pattern = r"^ *([0-9]+) +-?([0-9]+) +((?:[A-Z]+|[0-9]+)) +((?:[a-z]|[0-9]){8,32}|(?:[a-z]|[0-9]){8,32}|bot[0-9]+|(?:[0-9]+)) *(.{0,32}) +([0-9]+) +(\d+\.\d+\.\d+.\d+\:-*\d{1,5}|0+.0+:-*\d{1,5}|loopback|unknown|bot) +(-*[0-9]+) +([0-9]+) *$"
    check(all(re.match(pattern, r) for r in rows), "in the form IW4MAdmin reads"); check("Black Ops Test Network" in rcon(VIEW, "sv_hostname"), "settings can be asked for"); check("Invalid password" in rcon(VIEW, "status", "wrong"), "not without the password"); time.sleep(5.5)
    log = lambda: subprocess.run(["sudo", "cat", "admin/games_mp.log"], capture_output=True).stdout.decode("latin-1")
    slot = {r.split()[4].removesuffix("^7"): r.split()[0] for r in rows}
    check(re.search(rf"say;\d+;{slot['Tool1']};Tool1;.?hello everyone", log()), "chat reaches the network's log, with the network's slot")

    run(12); admin_tool()
    check(re.search(rf"\bJ;\d+;{slot['Tool0']};Tool0", log()), "so does joining"); before = log().count("\n")
    for p in crowd: type_(p, "server bravo")
    check(settle(BRAVO), "both moved to bravo"); after = [l for l in log().split("\n")[before:] if re.search(r" [JQ];", l)]; check(not after, f"moving is not logged as leaving or joining {after}")
    rcon(VIEW, f"clientkick {slot['Tool1']} \"testing\""); crowd.remove(b); run(3); check(t.me(BRAVO, b.qport) is None or t.me(BRAVO, b.qport)["state"] == "1", "kicking works wherever they are"); check(t.me(BRAVO, a.qport)["state"] == "5", "and only them"); run(4); check(re.search(r"Q;\d+;\d+;Tool1", log()), "and is logged as leaving")
    for p in (a, b):
        for s in (ALPHA, BRAVO): ask(s[1], "release", str(p.qport))
    print("PASS" if not failures else f"FAIL {len(failures)}")


main()
