"""What an admin tool sees of the network and can do there: test_tools.py SOURCE_IP"""
from stack import AGENT, FIRST, GATEWAY, LAST, O, PROXY, SECOND
import random, re, sys
from bot_player import Bot, Crowd, ask, blob
from link import Tool, one, pack

source = sys.argv[1]; base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
def since(b, mark): return b" ".join(c for n, c in b.commands.items() if n > mark)
def who(i): return tool.who(f"Net{i}") or ("", {})
def moves(): return [(m.server, one(m.fields, 3).decode(), one(m.fields, 6), one(m.fields, 7, b"").decode()) for m in tool.of("player.joined") if b"Net" in one(m.fields, 3, b"")]
tool = Tool((GATEWAY, O + 28952), "main", comes_back=True); tool.wait(lambda: len(tool.states) >= 2)
try:
    for i in range(3): ask(AGENT[FIRST], "import", payload=blob(base + i, 7, source, name=f"Net{i}")); crowd.add(Bot(f"Net{i}", base + i, PROXY, server_id=7))
    crowd.run(8, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(3); before = [who(i) for i in range(3)]
    check("everyone is there with an address", all(s == FIRST and ":" in p["address"] and p["connection"] for s, p in before) and len({p["address"] for _, p in before}) == 3, before)
    crowd.bots[1].say_command(f"server {SECOND}"); crowd.bots[2].say_command(f"server {LAST}"); crowd.run(7)
    check("they are followed as they move", [who(i)[0] for i in range(3)] == [FIRST, SECOND, LAST] and sorted(moves()[-2:]) == sorted([(SECOND, "Net1", 1, FIRST), (LAST, "Net2", 1, FIRST)]), moves())
    left = [one(m.fields, 1) for m in tool.of("player.left", FIRST)]; check("and leave where they were", all(before[i][1]["connection"] in left for i in (1, 2)) and before[0][1]["connection"] not in left)
    crowd.bots[1].say_command('say "hello from afar"'); crowd.run(2); check("chat comes from the server they are on", any("Net1" in l and "hello from afar" in l for l in tool.lines(SECOND)) and not any("from afar" in l for l in tool.lines(FIRST)))
    marks = [b.reliable for b in crowd.bots]; tool.command(LAST, "say", pack((1, "to all here"))); tool.command(LAST, "tell", pack((1, who(2)[1]["connection"]), (2, "just you"))); crowd.run(1.5); got = [since(b, m) for b, m in zip(crowd.bots, marks)]
    check("say and tell arrive, on one server", b"to all here" in got[2] and b"just you" in got[2] and not any(b"all here" in g or b"just" in g for g in got[:2]))
    mark = crowd.bots[0].reliable; crowd.bots[0].say_command("commands"); crowd.run(2); check("/commands", since(crowd.bots[0], mark).count(b" - ") >= 3)
    outcome, _, out = tool.exec(SECOND, "status"); check("what a console command prints comes back whole", outcome == 0 and b"map: " in out and b"Net1" in out, out[:80])
    long = tool.exec(SECOND, "cmdlist")[2]; check("also if it is long", len(long) > 2032 and long.rstrip().endswith(b" commands"), len(long)); tool.command(SECOND, "dvar.set", pack((1, "test_words"), (2, "two words"))); check("settings can be set and read", tool.command(SECOND, "dvar.get", pack((1, "test_words")))[2] == b"two words" and tool.command(SECOND, "dvar.get", pack((1, "mapname")))[2].startswith(b"mp_") and tool.states[SECOND]["map"].startswith("mp_"), tool.states[SECOND]["map"])
    check("numbers too", tool.command(SECOND, "dvar.get", pack((1, "sv_maxclients")))[2].isdigit() and tool.command(SECOND, "dvar.get", pack((1, "sv_running")))[2] == b"1")
    kicked = who(1)[1]["connection"]; tool.command(SECOND, "kick", pack((1, kicked), (2, "testing"))); crowd.run(5)
    check("kick works", bool(crowd.bots[1].dead) and not who(1)[0], crowd.bots[1].dead); check("and is told as such", any(one(m.fields, 1) == kicked and one(m.fields, 4) == 2 for m in tool.of("player.left", SECOND))); check("a second one says that they are gone", tool.command(SECOND, "kick", pack((1, kicked), (2, "x")))[0] == 1)
    check("nothing is missing or there twice", not tool.gaps and not tool.repeats, (tool.gaps, tool.repeats))
finally:
    for b in crowd.bots:
        for a in AGENT.values(): ask(a, "release", str(b.qport))
sys.exit(bool(failed))
