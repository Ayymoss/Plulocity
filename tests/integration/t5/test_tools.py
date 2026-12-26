"""Scripts, chat and admin tools with Black Ops. Like test_proxy, but needs ApiProbe in the proxy and api_probe.gsc in scripts/mp or sp of both servers."""
import json, os, random, re, socket, struct, subprocess, time, urllib.request
from fake_player import ask
import player as t
from place import *
from test_proxy import OOB, ListedServer, Wrapped, check, drive, failures, join, say, settle

PASSWORD = os.environ["RCON_PASSWORD"]
began = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()); numbers = {}


def events(kind):
    r = subprocess.run(["docker", "logs", "--since", began, f"{PREFIX}-proxy"], capture_output=True); return re.findall(rf"EVENT {kind} (.*)", (r.stdout + r.stderr).decode("utf-8", "replace"))


def rcon(address, command, password=PASSWORD):
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.settimeout(1); s.sendto(b"\xff" * 4 + f"rcon {password} {command}".encode(), address); out = b""
        try:
            while True: out += s.recv(4096).removeprefix(b"\xff" * 4 + b"print\n")
        except TimeoutError: return out.decode("latin-1")


def admin_tool():
    """What a real IW4MAdmin makes of it, if one is running."""
    try: servers = json.load(urllib.request.urlopen(IW4MADMIN + "/api/server", timeout=5))
    except OSError: return print("SKIP no IW4MAdmin")
    seen = {s["id"]: (s["clientCount"], sorted(p["name"] for p in s["players"])) for s in servers}; print("  ", seen)
    check(sorted(seen.values()) == [(0, []), (2, ["Tool0", "Tool1"]), (2, ["Tool0", "Tool1"])], "IW4MAdmin shows them on their server and on the network, and nobody else")


def main():
    listed = ListedServer(); time.sleep(2.5); crowd = []
    run = lambda seconds: drive(crowd, seconds)
    def type_(p, text): numbers[p.qport] = numbers.get(p.qport, 0) + 1; say(p, numbers[p.qport], text); run(.6)
    join(crowd, ALPHA, ["Tool0", "Tool1"], random.randrange(1000, 30000))
    a, b = crowd; check(settle(crowd, ALPHA), f"both in the game on {FIRST}"); run(2)

    heard = events("ScriptMessage"); check(all(f"{FIRST} Tool{i} hello Tool{i}" in heard for i in range(2)), f"scripts can speak to plugins {heard[:3]}")
    type_(a, "probe burst"); run(2); got = [int(x) for x in re.findall(rf"{FIRST} Tool0 echo burst(\d+)", "\n".join(events("ScriptMessage")))]; check(got == list(range(20)), f"and plugins to scripts, in order {got}")
    type_(a, "probe echo"); run(2); check(any(e == FIRST + ' Tool0 echo {"a": "b\\c", "n": [1, 2]}  two  spaces ; %s ^1\u00e9' for e in events("ScriptMessage")) and f"{FIRST} Tool0 echo " + "x" * 1000 in events("ScriptMessage"), "odd and long text survives both ways")
    type_(a, f"probe server {SECOND} probe"); run(1); check(f"{SECOND} - echo to the server" in events("ScriptMessage"), "a whole server can be addressed")
    type_(a, f"probe server {FIRST} misuse"); run(1); type_(a, f"probe server {FIRST} probe"); run(1); check(f"{FIRST} - echo to the server" in events("ScriptMessage") and t.me(ALPHA, a.qport) is not None, "a script error does not break the server")

    type_(b, "say hello everyone"); type_(b, "say_team hello team"); run(1); chat = events("PlayerChat"); check("Tool1 team=False hello everyone" in chat and ("Tool1 team=True hello team" in chat) != t.ZOMBIES, f"plugins see chat {chat}")

    type_(b, "say /server list"); type_(b, "say /nothing"); run(1); typed = subprocess.run(["docker", "logs", "--since", began, f"{PREFIX}-proxy"], capture_output=True); chat = events("PlayerChat")
    check("typed /server list" in (typed.stdout + typed.stderr).decode("utf-8", "replace") and not any("/server" in c for c in chat) and any("/nothing" in c for c in chat), "a command can be typed in the chat, and what is none stays chat")

    voice = OOB + b"v\0" + struct.pack("<HBB", b.qport, 1, 20) + b"\x11" * 20; heard = lambda: any(x[:2] == b"v\0" for x in a.log)
    a.log.clear(); b.sock.send(voice); run(1); own = heard(); thief = Wrapped(); thief.greet(); a.log.clear(); thief.send(voice); run(1)
    if own: check(not heard(), "a player's own voice is heard, and a stranger's in their name is not")
    else: print("SKIP voice: this server does not pass on even the player's own")

    port = b.sock.s.getsockname()[1]; row = next((l for l in rcon(("127.0.0.1", ALPHA[0]), "status").split("\n") if "Tool1" in l), ""); check(f"{PROXY[0]}:{port}" in row, f"a server's own status shows where a player really is: {row.strip()}")
    text = rcon(VIEW, "status"); rows = [l for l in text.split("\n") if "Tool" in l]; check(len(rows) == 2 and f"{PROXY[0]}:{port}" in text and "democlient" not in text, "the network's status shows both, and only people")
    pattern = r"^ *([0-9]+) +-?([0-9]+) +((?:[A-Z]+|[0-9]+)) +((?:[a-z]|[0-9]){8,32}|(?:[a-z]|[0-9]){8,32}|bot[0-9]+|(?:[0-9]+)) *(.{0,32}) +([0-9]+) +(\d+\.\d+\.\d+.\d+\:-*\d{1,5}|0+.0+:-*\d{1,5}|loopback|unknown|bot) +(-*[0-9]+) +([0-9]+) *$"
    check(all(re.match(pattern, r) for r in rows), "in the form IW4MAdmin reads"); check(NETWORK in rcon(VIEW, "sv_hostname"), "settings can be asked for"); check("Invalid password" in rcon(VIEW, "status", "wrong"), "not without the password"); time.sleep(5.5)
    log = lambda: subprocess.run(["sudo", "cat", "config/networks/main/admin/games_mp.log"], capture_output=True).stdout.decode("latin-1")
    slot = {r.split()[4].removesuffix("^7"): r.split()[0] for r in rows}
    check(re.search(rf"say;\d+;{slot['Tool1']};Tool1;.?hello everyone", log()), "chat reaches the network's log, with the network's slot")

    run(12); admin_tool()
    check(re.search(rf"\bJ;\d+;{slot['Tool0']};Tool0", log()), "so does joining"); before = log().count("\n")
    for p in crowd: type_(p, f"server {SECOND}")
    check(settle(crowd, BRAVO), f"both moved to {SECOND}"); after = [l for l in log().split("\n")[before:] if re.search(r" [JQ];", l)]; check(not after, f"moving is not logged as leaving or joining {after}")
    rcon(VIEW, f"clientkick {slot['Tool1']} \"testing\""); crowd.remove(b); run(3); check(t.me(BRAVO, b.qport) is None or t.me(BRAVO, b.qport)["state"] == "1", "kicking works wherever they are"); check(t.me(BRAVO, a.qport)["state"] == t.ACTIVE, "and only them"); run(4); check(re.search(r"Q;\d+;\d+;Tool1", log()), "and is logged as leaving")
    for p in (a, b):
        for s in (ALPHA, BRAVO): ask(s[1], "release", str(p.qport))
    print("PASS" if not failures else f"FAIL {len(failures)}")


main()
