"""Someone arrives whose last map had the same id as this server's: test_lost_map.py FOLDER_WITH_player.py

Only a command that goes out together with the map then tells whether they have it. So nothing else may come before they
confirm it, a lost map has to come again, and whoever loads for long may not get it twice. Run it in the folder of a stack,
with what the player of that game needs. T4 has test_arrival.py.
"""
import os, random, re, struct, sys, time
sys.path.insert(0, os.path.abspath(sys.argv[1]))
import player
from player import *
if "WHERE" in os.environ:  # another stack than the usual: agent's port, game's port and the address the server sees
    agent_port, game_port, player.GATEWAY = os.environ["WHERE"].split(","); ALPHA = int(game_port), int(agent_port)
    if hasattr(player, "_t5"): player._t5.GATEWAY = player.GATEWAY
failed = []
def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)


class Lossy:
    """A socket that loses the map: whatever comes in pieces, or over a second channel."""
    def __init__(s, sock): s.sock, s.losing, s.lost, s.others = sock, False, 0, 0
    def __getattr__(s, name): return getattr(s.sock, name)
    def recv(s, size):
        while True:
            p = s.sock.recv(size)
            if p[:4] == b"\xff" * 4 or not s.losing: return p
            if struct.unpack_from("<I", p)[0] >> 31: s.lost += 1; s.others = 0; continue
            s.others += 1; return p


def arriving(q): m = re.search(rf"qport={account(q) if "boiii" in player.__file__ else q & 0xFFFF} [^|]*arriving=(\d)", ask(ALPHA[1], "status")[1]); return m and m[1] == "1"
def come(lose):
    q = random.randrange(1000, 30000); now = ident(ALPHA); ok = ask(ALPHA[1], "import", payload=blob(q, now, "Same")); print("  import:", ok[:2])
    p = Player(q, ALPHA[0], now); p.sock = Lossy(p.sock); p.sock.losing = lose; return q, p
def confirm(q, p): p.server_id = ident(ALPHA); p.synchronise(me(ALPHA, q)) if hasattr(p, "synchronise") else setattr(p, "reliable", int(me(ALPHA, q)["rel"]))


print("== lost"); q, p = come(True)
p.run(8, lambda: p.sock.lost); p.run(1); check(p.sock.lost and not p.states and arriving(q), f"the map is lost, and they are not taken for being in it ({p.sock.lost} pieces)")
check(p.sock.others == 0 or hasattr(p, "second"), f"nothing else comes meanwhile ({p.sock.others})")  # CoD4x has the map confirmed in its second channel
p.sock.losing = False; p.run(15, lambda: p.states); check(p.states == 1, "the map comes again"); confirm(q, p); p.run(2); check(not arriving(q) and p.states == 1, f"and once they have it, they are in ({me(ALPHA, q)})")
before = p.packets; p.run(2); check(p.packets > before, f"and hear from the server ({p.packets - before})"); ask(ALPHA[1], "release", str(q))

print("== loading"); q, p = come(False)
p.run(8, lambda: p.states); check(p.states == 1, "gets the map"); time.sleep(8); check(arriving(q), "says nothing while loading, and is waited for")
seen = p.packets; p.read(); check(p.packets > seen, "hears from the server by then"); confirm(q, p); p.run(3); check(not arriving(q) and p.states == 1, f"is in, without getting the map again ({p.states}, {me(ALPHA, q)})")
for _ in range(2): p.server_id ^= 8; p.run(.6)  # as the game goes by a restart of the map to let them play
p.run(3)
for _ in range(5):  # it may just have said something
    now = me(ALPHA, q)
    if now["rel"] == now["ack"]: break
    confirm(q, p); p.run(.3)
check(now["state"] in "45" and now["rel"] == now["ack"], f"and gets all that the server says ({now}, {p.reliable})"); ask(ALPHA[1], "release", str(q))
# Rescued with a copy from before their last map: the one that died had this server's id by then, and they are ahead of what is known of them.
if not hasattr(Player, "second"):  # CoD4x does not need it: see above
    print("== rescued with an old copy"); q = random.randrange(1000, 30000); now = ident(ALPHA); ask(ALPHA[1], "import", "600,1", blob(q, now ^ 0x10, "Rescued")); p = Player(q, ALPHA[0], now); p.sock = Lossy(p.sock); p.sock.losing = True; hasattr(p, "sent") or setattr(p, "reliable", 1)  # which is what the import says they have. Black Ops II does not survive less
    p.run(4, lambda: p.sock.lost); p.run(.5); check(p.sock.lost and arriving(q), "is sent the map, though they name the right one"); p.sock.losing = False; p.run(15, lambda: p.states); check(p.states == 1, "and again if it is lost"); ask(ALPHA[1], "release", str(q))
print("  could not read:", getattr(p, "unreadable", 0), [l for l in p.log if b"cannot" in l][:2])
print("PASS" if not failed else f"FAIL {len(failed)}"); sys.exit(bool(failed))
