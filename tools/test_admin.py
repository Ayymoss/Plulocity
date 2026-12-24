"""What an admin tool sees: test_admin.py SOURCE_IP. Joins two emulated players through the proxy."""
from stack import GATEWAY, O, PREFIX
import random, sys
from bot_player import Bot, Crowd, ask, blob
from test_admin_common import LINE, rcon

source = sys.argv[1]; base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
try:
    for i in range(2):
        ask((O + 28971), "import", payload=blob(base + i, 7, source, name=f"Admin{i}")); crowd.add(Bot(f"Admin{i}", base + i, ("127.0.0.1", (O + 28950)), server_id=7))
    crowd.run(8, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(3)
    def addresses(port): return {m[5].strip().removesuffix("^7"): m[7] for m in map(LINE.match, rcon(port, "status").splitlines()) if m}
    want = {b.name: "127.0.0.1:%d" % b.sock.getsockname()[1] for b in crowd.bots}
    got = addresses((O + 28961)); check("status shows real addresses", all(got.get(k) == v for k, v in want.items()), got)
    pings = [int(l.split(" ")[1]) for l in ask((O + 28971), "roster")[2].decode("latin-1").splitlines()]; check("pings are measured", all(0 < p < 400 for p in pings), pings)
    crowd.bots[0].say_command("server bravo"); crowd.run(6); got = addresses((O + 28962))
    check("and still after a switch", got.get("Admin0") == want["Admin0"], got)
    crowd.bots[1].say_command("play"); crowd.run(6); check("/play joins the other player", crowd.bots[1].map == "mp_airfield", crowd.bots[1].map)
    crowd.bots[1].say_command("server list"); crowd.run(1); check("/server list", any(b"bravo 2/32 (you are here)" in c for c in crowd.bots[1].commands.values()), [c for c in crowd.bots[1].commands.values() if b"Servers" in c][-1:])
    check("public port ignores rcon", rcon((O + 28950), "status") == "")
finally:
    for b in crowd.bots:
        for a in ((O + 28971), (O + 28972), (O + 28975)): ask(a, "release", str(b.qport))
sys.exit(bool(failed))
