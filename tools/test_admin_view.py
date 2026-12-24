"""The network as one server: test_admin_view.py SOURCE_IP. Needs IW4MAdmin (iw4m-network) for the last checks."""
from stack import GATEWAY, O, PREFIX
import json, os, random, re, socket, subprocess, sys, time
from bot_player import Bot, Crowd, ask, blob
from test_admin_common import LINE, rcon

VIEW = (GATEWAY, (O + 28952)); source = sys.argv[1]; base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
def status(): return {m[5].strip().removesuffix("^7"): (int(m[1]), m[7]) for m in map(LINE.match, rcon(VIEW, "status").splitlines()) if m}
def log(): return open("admin/games_mp.log", encoding="latin-1").read().splitlines()
def since(b, mark): return [c for n, c in b.commands.items() if n > mark]
begin = len(log())
try:
    for i in range(3):
        ask((O + 28971), "import", payload=blob(base + i, 7, source, name=f"Net{i}")); crowd.add(Bot(f"Net{i}", base + i, ("127.0.0.1", (O + 28950)), server_id=7))
    crowd.run(8, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(3)
    before = status(); check("everyone has a slot and address", len({s for s, _ in before.values()}) == 3, before)
    crowd.bots[1].say_command("server bravo"); crowd.bots[2].say_command("server charlie"); crowd.run(7)
    check("slots stay after moving", status() == before)
    crowd.bots[1].say_command('say "hello from bravo"'); crowd.run(2)
    chat = [l for l in log()[begin:] if "hello from bravo" in l]; check("chat reaches the log with the network slot", any(f";{before['Net1'][0]};Net1;" in l for l in chat), chat)
    lines = [l.split(" ", 1)[1] for l in log()[begin:]]; own = [l for l in lines if re.match("[JQ];.*Net", l)]
    check("moving is not logged as leaving", sum(l.startswith("J") for l in own) == 3 and not any(l.startswith("Q") for l in own), own)
    mark = crowd.bots[2].reliable; rcon(VIEW, "say network wide"); rcon(VIEW, f"tell {before['Net2'][0]} just you"); crowd.run(1.5)
    got = b" ".join(since(crowd.bots[2], mark)); check("say and tell arrive on charlie", b"network wide" in got and b"just you" in got)
    mark = crowd.bots[0].reliable; crowd.bots[0].say_command("commands"); crowd.run(2)
    listed = [c.decode() for c in since(crowd.bots[0], mark) if b" - " in c]; check("/commands", len(listed) >= 3, listed)
    if url := os.environ.get("IW4MADMIN"):  # an instance watching this view
        crowd.run(9); html = subprocess.run(["curl", "-s", "-m", "5", url], capture_output=True, text=True).stdout
        check("IW4MAdmin shows all three", all(f"Net{i}" in html for i in range(3)))
    rcon(VIEW, f'clientkick {before["Net1"][0]} "testing"'); crowd.run(5)
    check("kick works across servers", bool(crowd.bots[1].dead) and "Net1" not in status(), crowd.bots[1].dead)
    check("and is logged as leaving", any(l.split(" ", 1)[1].startswith("Q") and "Net1" in l for l in log()[begin:]))
    check("wrong password is refused", "Invalid password" in rcon(VIEW, "status", password="wrong"))
finally:
    for b in crowd.bots:
        for a in ((O + 28971), (O + 28972), (O + 28975)): ask(a, "release", str(b.qport))
sys.exit(bool(failed))
