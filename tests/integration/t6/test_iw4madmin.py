"""IW4MAdmin watching both servers through the proxy alone: who is on, commands, moves, kicks, kills, a crash and its own restart.

Emulated players, as in test_proxy.py, whose stack this needs. For other games by their run.py. IW4MAdmin has to be up, with
settings from deploy/iw4madmin/iw4madmin-config and a new database, and run in a container called <stack>-iw4m.
"""
import glob, http.cookiejar, json, os, random, re, sqlite3, subprocess, time, urllib.error, urllib.request
from test_proxy import *
from link import Tool, one, pack
from iw4madmin import make_owner

WEB = f"http://{t.IW4MADMIN}"; PASSWORD_HERE = f"Test-{random.randrange(10**8)}"; browser = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))


def api(path, body=None):
    request = urllib.request.Request(WEB + path, data=None if body is None else json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    try:
        with browser.open(request, timeout=15) as r: d = r.read(); return json.loads(d) if d[:1] in b"[{" and d else d.decode("utf-8", "replace")
    except urllib.error.HTTPError as e: return f"HTTP {e.code} {e.read()[:120]}"


def servers(): return {("alpha" if s["id"].endswith(str(NUMBERS["alpha"])) else "bravo"): s for s in api("/api/server")}
def on(): s = servers(); return [sorted(p["name"] for p in s[n]["players"]) for n in ("alpha", "bravo")]
def log(): r = subprocess.run(["docker", "exec", f"{STACK}-iw4m", "sh", "-c", "cat Log/*"], capture_output=True).stdout.decode("utf-8", "replace"); return [l for l in r.split("\n") if l[1:20] >= BEGAN]
def database(query):
    subprocess.run(["docker", "exec", f"{STACK}-iw4m", "sh", "-c", "rm -rf /tmp/copy; mkdir /tmp/copy; cp Database/Database.db* /tmp/copy/"]); subprocess.run(["rm", "-rf", f"/tmp/{STACK}-db"]); subprocess.run(["docker", "cp", "-q", f"{STACK}-iw4m:/tmp/copy", f"/tmp/{STACK}-db"])
    with sqlite3.connect(f"/tmp/{STACK}-db/Database.db") as c: return c.execute(query).fetchall()
def written(server, line): return tool.command(server, "script.send", pack((2, "probe_log"), (3, line)))[0] == 0
def until(crowd, seconds, what):
    end = time.time() + seconds
    while time.time() < end:
        crowd.run(.5)
        try:
            if what(): return True
        except (OSError, KeyError, ValueError, AttributeError, IndexError, TypeError): pass
    return False


for _ in range(60):
    try: assert len(api("/api/server")) == 2; break
    except (OSError, AssertionError, TypeError): time.sleep(1)
BEGAN = subprocess.run(["docker", "exec", f"{STACK}-iw4m", "date", "+%F %T"], capture_output=True).stdout.decode().strip()
tool = Tool(VIEW, "main", comes_back=True); tool.wait(lambda: len(tool.states) == 2); NUMBERS = {n: s["address"].rsplit(":", 1)[1] for n, s in tool.states.items()}
if NUMBERS["alpha"] == NUMBERS["bravo"]: NUMBERS = {n: s["address"] for n, s in tool.states.items()}
crowd = Crowd()


def main():
    s = servers(); check(len(s) == 2 and all(x["map"] for x in s.values()) and (s["alpha"]["map"] == s["bravo"]["map"]) == (MAPS["alpha"] == MAPS["bravo"]), f"both servers are there with their maps { {n: x['map'] for n, x in s.items()} }")
    a, b = crowd.join("Anna", emulated=False), crowd.join("Bert", emulated=False); check(crowd.settle(ALPHA), "two players on alpha"); check(until(crowd, 10, lambda: on() == [["Anna", "Bert"], []]), f"both are listed, once {on()}")
    crowd.type(a, "say hello everyone"); crowd.run(1); crowd.type(a, "say !ping"); crowd.run(3)
    who = {n: (i, level, ip) for i, n, level, ip in database("select c.ClientId, a.Name, c.Level, a.IPAddress from EFClients c join EFAlias a on a.AliasId = c.CurrentAliasId where a.Name in ('Anna', 'Bert')")}
    check(any("Executing command ping" in l for l in log()), "chat commands work"); check(len(who) == 2 and all(ip for _, _, ip in who.values()), f"with everyone's address {who}")
    anna = make_owner(f"{STACK}-iw4m", "Anna", PASSWORD_HERE); check(until(crowd, 60, lambda: on() == [["Anna", "Bert"], []]), f"both are still there after its restart {on()}"); api(f"/api/client/{anna}/login", {"password": PASSWORD_HERE}); ids = {n: x["id"] for n, x in servers().items()}
    console = lambda command, server="alpha": json.dumps(api("/api/console/execute", {"serverId": str(ids[server]), "command": command}))
    check("Anna" in console("!list"), "the web console works"); r = console("!rcon status"); check("Anna" in r and "Bert" in r, f"and answers what the game prints {r[:160]}")

    rel = lambda p: int(t.me(ALPHA, p.qport)["rel"]); before = rel(a), rel(b); console("!pm Bert hi Bert"); crowd.run(1); now = rel(a), rel(b); check(now[1] > before[1], f"a private message reaches its player {before} {now}"); console("!say hi all"); crowd.run(1); check(rel(a) > now[0], "and one to all everyone")
    ann, bert = (tool.who(p.name)[1]["id"] for p in (a, b))
    for _ in range(6): written("alpha", f"K;{bert};1;axis;Bert;{ann};0;allies;Anna;an94_mp;100;MOD_RIFLE_BULLET;head"); crowd.run(.5)

    a_joined = lambda: len([l for l in log() if "Anna" in l and "Client" in l and "connected" in l.lower()]); crowd.type(a, "server bravo", 1); a.log.clear(); crowd.run(1); check(crowd.settle(BRAVO, [a]), "Anna goes to bravo")
    check(until(crowd, 8, lambda: on() == [["Bert"], ["Anna"]]), f"moved: only on bravo {on()}"); check(any("Anna" in l and "was moved here from alpha" in l for l in log()), "and known to have been moved")
    kills = lambda: database(f"select ClientId, sum(Kills), sum(Deaths) from EFClientStatistics where ClientId in ({anna}, {who['Bert'][0]}) group by ClientId order by ClientId = {anna} desc"); check(until(crowd, 10, lambda: [k[1:] for k in kills()][0] == (6, 0)), f"kills in the log are saved {kills()}")
    r = console("!moveplayer Bert bravo"); check(crowd.settle(BRAVO, [b]) and until(crowd, 8, lambda: on() == [[], ["Anna", "Bert"]]), f"IW4MAdmin can move players {on()} {r[:120]}")
    console("!kick Bert being a test", "bravo"); check(until(crowd, 6, lambda: on() == [[], ["Anna"]]) and (not (m := t.me(BRAVO, b.qport)) or m["state"] == "1"), f"!kick works {on()}"); crowd.remove(b)

    subprocess.run(["docker", "restart", "-t", "20", f"{STACK}-iw4m"], capture_output=True); crowd.type(a, "say said while nobody listened", 1)
    check(until(crowd, 60, lambda: on() == [[], ["Anna"]]), f"IW4MAdmin restarted: Anna is still there {on()}"); crowd.run(3)
    check(database("select count(*) from EFClientMessages where Message like '%said while nobody listened%'")[0][0] == 1, "and what was said meanwhile is not lost, or there twice")
    api(f"/api/client/{anna}/login", {"password": PASSWORD_HERE})

    docker("kill", f"{STACK}-bravo"); began = time.time(); check(crowd.settle(ALPHA), "bravo dies, and Anna is rescued to alpha"); check(until(crowd, 10, lambda: on() == [["Anna"], []]), f"which IW4MAdmin sees {on()} after {time.time() - began:.0f}s"); check(any("Anna" in l and "was moved here from bravo" in l for l in log()), "as a move"); docker("start", f"{STACK}-bravo")
    check(until(crowd, 60, lambda: tool.states["bravo"]["online"]), "bravo is back"); check(until(crowd, 25, lambda: "HTTP" not in console("!list", "bravo")), "and can be controlled again")

    lines = log(); wrong = sorted({re.sub(r"^\[\S+ \S+ +", "", l)[:230] for l in lines if " ERR]" in l or "Unhandled" in l}); check(not [l for l in wrong if "Connection lost" not in l and "127.0.0.1:9" not in l], f"no errors in its log {wrong[:6]}")
    ask(ALPHA[1], "release", str(a.qport)); check(until(crowd, 8, lambda: on() == [[], []]), f"and nobody is left {on()}"); print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
