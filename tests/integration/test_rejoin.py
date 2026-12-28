"""Leaving and coming straight back, from the same address with a new connection id: test_rejoin.py SOURCE_IP"""
from stack import GATEWAY, O, PREFIX
import random, socket, sys, time
from bot_player import Bot, Crowd, ask, blob
from link import Tool, one

source = sys.argv[1]; base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)
def commands(b):
    mark = b.reliable; b.say_command("commands"); crowd.run(2)
    return [c.decode() for n, c in b.commands.items() if n > mark and b" - " in c]
def enter(qport, old=None):
    if old:  # a real client forgets its old connection
        try:
            while True: old.sock.recv(65535)
        except BlockingIOError: pass
    ask((O + 28971), "import", payload=blob(qport, 7, source, name="Rejoin"))
    b = Bot("Rejoin", qport, ("127.0.0.1", (O + 28950)), server_id=7)
    if old:  # same address and port, as the game always uses
        b.sock.close(); b.sock = old.sock; crowd.selector.unregister(old.sock); crowd.bots.remove(old)
        # what a real client says first; the server turns this one away, which is fine here
        b.sock.send(b"\xff" * 4 + b"getchallenge 0")
    crowd.add(b); crowd.run(8, lambda: b.feed is not None); crowd.run(2.5); return b
try:
    first = enter(base); check("commands work at first", len(commands(first)) >= 3)
    # A frozen game is not someone leaving.
    written = Tool((GATEWAY, O + 28952), "main"); written.wait(lambda: written.who("Rejoin")); mine = written.who("Rejoin")[1]["connection"]; end = time.time() + 9
    while time.time() < end: time.sleep(0.1)
    crowd.run(1.5); left = [m.fields for m in written.of("player.left") if one(m.fields, 1) == mine]
    check("freezing for 9 seconds is not leaving", not left and len(commands(first)) >= 3, left)
    ask((O + 28971), "release", str(base)); end = time.time() + 4
    while time.time() < end: time.sleep(0.1)
    second = enter(base + 1, first); check("coming back is another visit", (written.who("Rejoin") or [0, {}])[1].get("connection", mine) != mine and any(one(m.fields, 1) == mine for m in written.of("player.left"))); got = commands(second); check("and after coming back", len(got) >= 3, got)
    # Someone else, already in the game, whose router gives them the port of a player who just left.
    ask(O + 28971, "import", payload=blob(base + 2, 7, source, name="Heir")); second.sock.setblocking(False); port = second.sock.getsockname()
    crowd.selector.unregister(second.sock); crowd.bots.remove(second); second.sock.close(); time.sleep(1.5)
    heir = Bot("Heir", base + 2, ("127.0.0.1", O + 28950), server_id=7); heir.sock.close(); heir.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); heir.sock.bind(port); heir.sock.connect(("127.0.0.1", O + 28950)); heir.sock.setblocking(False)
    crowd.add(heir); crowd.run(8, lambda: heir.feed is not None); crowd.run(2); check("a port taken over from someone who left", len(commands(heir)) >= 3); second = heir
    second.say_command("server bravo"); crowd.run(6); check("so does /server", second.map == "mp_airfield", second.map)
finally:
    for q in (base, base + 1, base + 2):
        for a in ((O + 28971), (O + 28972), (O + 28975)): ask(a, "release", str(q))
sys.exit(bool(failed))
