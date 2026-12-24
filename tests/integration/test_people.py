"""Chat, permissions, bots and choosing where rescued players go. Needs ApiProbe: test_people.py"""
import random, re, subprocess, sys, time
from stack import GATEWAY, O, PREFIX
from bot_player import Bot, Crowd, ask, blob, slots
from rcon import rcon

AGENT = {"alpha": O + 28971, "bravo": O + 28972, "charlie": O + 28975}
base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0; began = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
def events(kind):
    r = subprocess.run(["docker", "logs", "--since", began, f"{PREFIX}-proxy"], capture_output=True, text=True); return re.findall(rf"EVENT {kind} (.*)", r.stdout + r.stderr)
def said(b, mark): return [c.decode("latin-1") for n, c in b.commands.items() if n > mark]
def do(b, text, seconds=8):
    mark = b.reliable; b.say_command(text); found = lambda: [c for c in said(b, mark) if "probe " in c or "not allowed" in c]
    crowd.run(seconds, found); return (found() or ["no answer"])[-1]
def enter(server, i, name):
    ask(AGENT[server], "import", payload=blob(base + i, 7, GATEWAY, name=name)); b = Bot(name, base + i, ("127.0.0.1", O + 28950), server_id=7); crowd.add(b); return b

try:
    a, b = enter("alpha", 0, "Ann"), enter("bravo", 1, "Bob"); crowd.run(9, lambda: a.feed is not None and b.feed is not None); crowd.run(4)

    mark = a.reliable; a.say_command('say "hello ; there  %s"'); a.say_command('say_team "just us"'); b.say_command("say several plain words"); crowd.run(2); chat = events("PlayerChat")
    check("chat reaches plugins, from every server", any(c.startswith("Ann team=False hello ; there  %s") for c in chat) and any(c.startswith("Bob team=False several plain words") for c in chat), chat)
    check("in order", [c.split()[0] for c in chat].count("Ann") == 2 and "just us" in [c for c in chat if c.startswith("Ann")][1], chat)
    check("and still appears in the game", any("hello" in c for c in said(a, mark)), said(a, mark)[:3])

    r = do(a, "secret"); check("a command without permission is refused", "not allowed to use /secret" in r, r)
    mark = a.reliable; a.say_command("commands"); crowd.run(2); check("and not listed", not any("/secret" in c for c in said(a, mark)) and any("/server" in c for c in said(a, mark)))
    do(a, "probe allow Ann"); r = do(a, "secret"), do(b, "secret"); check("a plugin can allow it for one player", "secret ran" in r[0] and "not allowed" in r[1], r)
    mark = a.reliable; a.say_command("commands"); crowd.run(2); check("who then sees it listed", any("/secret" in c for c in said(a, mark)))
    do(a, "probe allow crash"); r = do(a, "secret"); check("a plugin that fails to answer means no", "not allowed" in r, r); do(a, "probe allow nobody")
    r = do(a, "probe may something.else"); check("unknown permissions take the caller's default", "may=False otherwise=True" in r, r)

    before = do(a, "probe bots charlie"); do(a, "probe server charlie bot_add"); crowd.run(3); r = do(a, "probe bots charlie")
    check("bots are counted, take a slot, and are not players", "bots=0 free=32 players=0" in before and "bots=1 free=31 players=0" in r, (before, r))
    do(a, "probe server charlie bot_kick"); crowd.run(4); r = do(a, "probe bots charlie"); check("and stop counting when they go", "bots=0 free=32" in r, r)

    do(a, "probe rescue charlie"); crowd.run(4); subprocess.run(["docker", "kill", f"{PREFIX}-bravo"], check=True, capture_output=True); crowd.run(12, lambda: b.map == "mp_makin")
    check("a plugin chooses where a rescued player goes", b.map == "mp_makin" and not b.dead, b.map); do(a, "probe rescue none")
    check("nobody was dropped", not a.dead and not b.dead)
finally:
    do(a, "probe rescue none", 3)
    for q in (base, base + 1):
        for p in ("alpha", "charlie"): ask(AGENT[p], "release", str(q))
sys.exit(bool(failed))
