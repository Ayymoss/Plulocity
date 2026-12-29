"""What an admin tool sees: test_admin.py SOURCE_IP. Joins two emulated players through the proxy."""
from stack import AGENT, FIRST, GAME, PROXY, SECOND
import random, re, sys
from bot_player import Bot, Crowd, ask, blob
from link import ADMIN, AsProxy
from rcon import LINE, rcon

source = sys.argv[1]; base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
try:
    for i in range(2):
        ask(AGENT[FIRST], "import", payload=blob(base + i, 7, source, name=f"Admin{i}")); crowd.add(Bot(f"Admin{i}", base + i, PROXY, server_id=7))
    crowd.run(8, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(3)
    def addresses(port): return {m[5].strip().removesuffix("^7"): m[7] for m in map(LINE.match, rcon(port, "status").splitlines()) if m}
    want = {b.name: "%s:%d" % b.sock.getsockname() for b in crowd.bots}
    got = addresses(GAME[FIRST]); check("status shows real addresses", all(got.get(k) == v for k, v in want.items()), got)
    def measured(): return [int(l.split(" ")[1]) for l in ask(AGENT[FIRST], "roster")[2].decode("latin-1").splitlines()]
    crowd.run(5, lambda: all(p < 400 for p in measured())); pings = measured(); check("pings are measured", all(0 < p < 400 for p in pings), pings)
    crowd.bots[0].say_command(f"server {SECOND}"); crowd.run(6); got = addresses(GAME[SECOND])
    check("and still after a switch", got.get("Admin0") == want["Admin0"], got)
    crowd.bots[1].say_command("play"); crowd.run(6); check("/play joins the other player", crowd.bots[1].map == crowd.bots[0].map, crowd.bots[1].map)
    second = AsProxy(AGENT[SECOND], lane=ADMIN, since=(0, 0)); crowd.run(.5); second.close(); crowd.run(.5)  # as a second proxy with the same key, started by mistake
    crowd.bots[1].say_command("server list"); crowd.run(1); check("/server list, also after another proxy came and went", any(re.search(rf"{SECOND} 2/\d+ \(you are here\)", c.decode("latin-1")) for c in crowd.bots[1].commands.values()), [c for c in crowd.bots[1].commands.values() if b"Servers" in c][-1:])
    check("public port ignores rcon", rcon(PROXY, "status") == "")
finally:
    for b in crowd.bots:
        for a in AGENT.values(): ask(a, "release", str(b.qport))
sys.exit(bool(failed))
