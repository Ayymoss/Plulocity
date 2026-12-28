"""Scripts, chat and admin tools with Black Ops. Like test_proxy, but needs ApiProbe in the proxy and api_probe.gsc in scripts/mp or sp of both servers."""
import json, random, re, struct, subprocess, time, urllib.request
from fake_player import ask
import player as t
from place import *
from link import Tool, one, pack
from test_proxy import OOB, OnlineServer, Wrapped, check, drive, failures, join, say, settle

began = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()); numbers = {}


def events(kind):
    r = subprocess.run(["docker", "logs", "--since", began, f"{PREFIX}-proxy"], capture_output=True); return re.findall(rf"EVENT {kind} (.*)", (r.stdout + r.stderr).decode("utf-8", "replace"))


def admin_tool():
    """What a real IW4MAdmin makes of it, if one is running."""
    try: servers = json.load(urllib.request.urlopen(IW4MADMIN + "/api/server", timeout=5))
    except OSError: return print("SKIP no IW4MAdmin")
    seen = {s["id"]: (s["clientCount"], sorted(p["name"] for p in s["players"])) for s in servers}; print("  ", seen)
    check(sorted(seen.values()) == [(0, []), (2, ["Tool0", "Tool1"])], "IW4MAdmin shows them on their server, and nobody else")


def main():
    online = OnlineServer(); time.sleep(2.5); crowd = []
    run = lambda seconds: drive(crowd, seconds)
    def type_(p, text): numbers[p.qport] = numbers.get(p.qport, 0) + 1; say(p, numbers[p.qport], text); run(.6)
    tool = Tool(VIEW, "main"); tool.wait(lambda: len(tool.states) == 2); join(crowd, ALPHA, ["Tool0", "Tool1"], random.randrange(1000, 30000))
    a, b = crowd; check(settle(crowd, ALPHA), f"both in the game on {FIRST}"); run(2)

    heard = events("ScriptMessage"); check(all(f"{FIRST} Tool{i} hello Tool{i}" in heard for i in range(2)), f"scripts can speak to plugins {heard[:3]}")
    type_(a, "probe burst"); run(2); got = [int(x) for x in re.findall(rf"{FIRST} Tool0 echo burst(\d+)", "\n".join(events("ScriptMessage")))]; check(got == list(range(20)), f"and plugins to scripts, in order {got}")
    type_(a, "probe echo"); run(2); check(any(e == FIRST + ' Tool0 echo {"a": "b\\c", "n": [1, 2]}  two  spaces ; %s ^1\u00e9' for e in events("ScriptMessage")) and f"{FIRST} Tool0 echo " + "x" * 1000 in events("ScriptMessage"), "odd and long text survives both ways")
    type_(a, f"probe server {SECOND} probe"); run(1); check(f"{SECOND} - echo to the server" in events("ScriptMessage"), "a whole server can be addressed")
    type_(a, f"probe server {FIRST} misuse"); run(1); type_(a, f"probe server {FIRST} probe"); run(1); check(f"{FIRST} - echo to the server" in events("ScriptMessage") and t.me(ALPHA, a.qport) is not None, "a script error does not break the server")

    type_(b, "say hello everyone"); type_(b, "say_team hello team"); run(1); chat = events("PlayerChat"); check("Tool1 team=False hello everyone" in chat and ("Tool1 team=True hello team" in chat) != t.ZOMBIES, f"plugins see chat {chat}")

    run(2); type_(b, "say /server list"); run(2); type_(b, "say /nothing"); run(1); typed = subprocess.run(["docker", "logs", "--since", began, f"{PREFIX}-proxy"], capture_output=True); chat = events("PlayerChat")
    check("typed /server list" in (typed.stdout + typed.stderr).decode("utf-8", "replace") and not any("/server" in c for c in chat) and any("/nothing" in c for c in chat), f"a command can be typed in the chat, and what is none stays chat {chat}")

    voice = OOB + b"v\0" + struct.pack("<HBB", b.qport, 1, 20) + b"\x11" * 20; heard = lambda: any(x[:2] == b"v\0" for x in a.log)
    a.log.clear(); b.sock.send(voice); run(1); own = heard(); thief = Wrapped(); thief.greet(); a.log.clear(); thief.send(voice); run(1)
    if own: check(not heard(), "a player's own voice is heard, and a stranger's in their name is not")
    else: print("SKIP voice: this server does not pass on even the player's own")

    port = b.sock.s.getsockname()[1]; who = lambda name: tool.who(name) or ("", {}); check(f"{PROXY[0]}:{port}" == who("Tool1")[1].get("address"), f"the server knows where a player really is {who('Tool1')}")
    outcome, _, out = tool.exec(FIRST, "status"); rows = [l for l in out.decode("latin-1").split("\n") if "Tool" in l]; check(outcome == 0 and len(rows) == 2 and any(f"{PROXY[0]}:{port}" in l for l in rows), f"and its own status says so {rows}")
    check(sorted(p["name"] for p in tool.states[FIRST]["players"] if not p["bot"]) == ["Tool0", "Tool1"], f"a tool sees both, and only people {tool.states[FIRST]['players']}"); check([tool.command(FIRST, "dvar.get", pack((1, n)))[2] for n in ("mapname", "sv_running")] == [tool.states[FIRST]["map"].encode(), b"1"], "settings can be asked for")
    check(any(re.search(r"say;\d+;\d+;Tool1;.?hello everyone", l) for l in tool.lines(FIRST)), "chat reaches the log"); joined = [m for m in tool.of("player.joined", FIRST) if one(m.fields, 3) == b"Tool0"][-1]; line = next(m for m in tool.events if m.type == "log" and re.search(rb"\bJ;\d+;\d+;Tool0", one(m.fields, 1, b""))); check(joined.sequence < line.sequence, "who joins is told before the log's first line of them")

    if IW4MADMIN: run(12); admin_tool()
    for p in crowd: type_(p, f"server {SECOND}")
    check(settle(crowd, BRAVO), f"both moved to {SECOND}"); came = [m.fields for m in tool.of("player.joined", SECOND) if b"Tool" in one(m.fields, 3)]; check(len(came) == 2 and all(one(f, 6) == 1 and one(f, 7) == FIRST.encode() for f in came), "which tells where they came from")
    tool.command(SECOND, "kick", pack((1, who("Tool1")[1]["connection"]), (2, "testing"))); crowd.remove(b); run(3); check(t.me(BRAVO, b.qport) is None or t.me(BRAVO, b.qport)["state"] == "1", "kicking works wherever they are"); check(t.me(BRAVO, a.qport)["state"] == t.ACTIVE, "and only them"); run(4); check(not who("Tool1")[0] and any(one(m.fields, 4) == 2 for m in tool.of("player.left", SECOND)), "and is told as such")
    for p in (a, b):
        for s in (ALPHA, BRAVO): ask(s[1], "release", str(p.qport))
    print("PASS" if not failures else f"FAIL {len(failures)}")


main()
