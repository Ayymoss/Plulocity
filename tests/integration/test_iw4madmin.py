"""IW4MAdmin watching the network through its proxy alone: test_iw4madmin.py SOURCE_IP. It has to run already, with IW4MADMIN set to where, in a container called <stack>-iw4m."""
from stack import AGENT, FIRST, GAME, PREFIX, PROXY, SECOND
import http.cookiejar, json, os, random, sys, urllib.error, urllib.request
from bot_player import Bot, Crowd, ask, blob
from iw4madmin import make_owner

source, web = sys.argv[1], os.environ["IW4MADMIN"]; base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0; password = f"Test-{random.randrange(10**8)}"
browser = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
def api(path, body=None):
    request = urllib.request.Request(web + path, data=None if body is None else json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    try:
        with browser.open(request, timeout=15) as r: d = r.read(); return json.loads(d) if d[:1] in b"[{" and d else d.decode("utf-8", "replace")
    except urllib.error.HTTPError as e: return f"HTTP {e.code} {e.read()[:120]}"
def on(): s = {s["id"].rsplit(":", 1)[1]: sorted(p["name"] for p in s["players"]) for s in api("/api/server")}; return [s.get(str(GAME[n])) for n in (FIRST, SECOND)]
def back():
    """Whether it has started again, and lists them."""
    try: return on() == [["Anna", "Bert"], []]
    except (OSError, TypeError, AttributeError): return False
def console(command, server=FIRST): return json.dumps(api("/api/console/execute", {"serverId": str(next(s["id"] for s in api("/api/server") if s["id"].endswith(str(GAME[server])))), "command": command}))
try:
    for i, name in enumerate(("Anna", "Bert")): ask(AGENT[FIRST], "import", payload=blob(base + i, 7, source, name=name)); crowd.add(Bot(name, base + i, PROXY, server_id=7))
    a, b = crowd.bots; crowd.run(8, lambda: all(x.feed is not None for x in crowd.bots)); crowd.run(3)
    check("both are listed, on one server", on() == [["Anna", "Bert"], []], on())
    heard = lambda: any(b"latency" in c for c in a.commands.values()); a.say_command("say !ping"); crowd.run(8, heard); check("chat commands work", heard())
    anna = make_owner(f"{PREFIX}-iw4m", "Anna", password); crowd.run(60, back); crowd.run(3); print("    ", api(f"/api/client/{anna}/login", {"password": password}))
    check("the web console works after a login", "Anna" in console("!list")); check("the console answers", "Bert" in console("!rcon status"))
    mark = b.reliable; console("!pm Bert just for you"); crowd.run(1.5); check("a private message arrives", any(b"just for you" in c for n, c in b.commands.items() if n > mark))
    a.say_command(f"server {SECOND}"); crowd.run(8); check("a move is followed", on() == [["Bert"], ["Anna"]], on())
    console("!kick Bert testing"); crowd.run(5); check("a kick works", on()[0] == [] and bool(b.dead), (on(), b.dead))
finally:
    for i in range(2):
        for port in AGENT.values(): ask(port, "release", str(base + i))
crowd.run(4) if crowd.bots else None; check("and nobody is left", on() == [[], []], on()); sys.exit(bool(failed))
