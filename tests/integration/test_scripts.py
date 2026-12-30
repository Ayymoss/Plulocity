"""Messages between plugins and game scripts. Needs ApiProbe, both the plugin and api_probe.gsc: test_scripts.py"""
import random, re, subprocess, sys, time
from stack import AGENT, FIRST, GATEWAY, PREFIX, PROXY, SECOND
from bot_player import Bot, Crowd, ask, blob, slots

base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0; began = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
def heard():
    r = subprocess.run(["docker", "logs", "--since", began, f"{PREFIX}-proxy"], capture_output=True, text=True); return re.findall(r"EVENT ScriptMessage (.*)", r.stdout + r.stderr)
def probe(bot, text, seconds=8):
    mark = bot.reliable; bot.say_command("probe " + text); found = lambda: [c.decode("latin-1") for n, c in bot.commands.items() if n > mark and b"probe " in c]
    crowd.run(seconds, found); return (found() or ["no answer"])[-1]
def enter(i):
    ask(AGENT[FIRST], "import", payload=blob(base + i, 7, GATEWAY, name=f"Script{i}")); b = Bot(f"Script{i}", base + i, PROXY, server_id=7); crowd.add(b); return b

try:
    a, b = enter(0), enter(1); crowd.run(9, lambda: a.feed is not None and b.feed is not None); crowd.run(5)
    h = heard(); check("a script can speak as soon as a player is in", all(f"{FIRST} Script{i} hello Script{i}" in h for i in (0, 1)), h)
    r = probe(a, "echo"); check("odd and long text survives both ways", "same=True" in r and "long=True" in r, r)
    r = probe(a, "asks"); check("many questions at once each get their own answer, a server can be asked, and nobody waits for ever", "asks=True server=all nobody=none" in r, r)
    probe(a, "burst"); crowd.run(3); got = [int(x) for x in re.findall(r"Script0 echo burst(\d+)", "\n".join(heard()))]; check("many at once all arrive, in order", got == list(range(20)), got)
    r = probe(a, "flood"); check("messages nobody reads are refused in the end", "accepted=64" in r, r)
    r = probe(a, f"server {SECOND} probe"); crowd.run(2); check("a whole server can be addressed", "delivered=True" in r and f"{SECOND} - echo to the server" in heard(), r)
    probe(a, f"server {FIRST} misuse"); crowd.run(2); probe(a, f"server {FIRST} probe"); crowd.run(2); check("a script error does not break the server", f"{FIRST} - echo to the server" in heard() and not a.dead)

    probe(b, "carry on"); probe(b, "add"); crowd.run(0.5); probe(b, "add"); crowd.run(0.5); r = probe(b, "points"); check("points on the first server", "points=10" in r, r)
    b.say_command(f"server {SECOND}"); crowd.run(7); r = probe(b, "points"); check("points carried by a plugin to the next", b.map != a.map and "points=10" in r, f"{b.map} {r}")
    r = probe(a, "points"); check("and nobody else's changed", "points=0" in r, r)
    probe(b, "carry off"); check("nobody was dropped", not a.dead and not b.dead)
finally:
    for x in (a, b):
        for p in AGENT.values(): ask(p, "release", str(x.qport))
sys.exit(bool(failed))
