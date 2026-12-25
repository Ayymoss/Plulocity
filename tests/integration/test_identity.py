"""Strangers acting as a player, from another address and without logging in: test_identity.py

Servers tell players apart by connection id alone, because everyone reaches them from the
proxy. A login with an id in use is refused by the engine itself (EXE_ERR_QPORT); the rest
is up to the proxy.
"""
import os, random, socket, struct, sys, time
from stack import AGENT, FIRST, GAME, GATEWAY, PROXY, SECOND
from bot_player import Bot, Crowd, ask, blob, slots

ALPHA, OOB = AGENT[FIRST], b"\xff" * 4
base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0
def check(name, ok, detail=""):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, detail)

class Listener(Bot):
    """Also counts voice packets."""
    voice = 0
    def out_of_band(self, p):
        self.voice += p[:2] == b"v\0"; super().out_of_band(p)

def stranger(data, seconds=0.7, to=PROXY):
    """Sends one packet from 127.0.0.2, which is not the players' address. Returns the replies."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.bind(("127.0.0.2", 0)); s.connect(to); s.setblocking(False); s.send(OOB + data); crowd.run(seconds); got = []
        try:
            while True: got.append(s.recv(65535)[4:].split(b"\0")[0].decode("latin-1").strip())
        except BlockingIOError: return got

def enter(name, qport):
    ask(ALPHA, "import", payload=blob(qport, 7, GATEWAY, name=name)); b = Listener(name, qport, PROXY, server_id=7); crowd.add(b); return b

try:
    victim, other = enter("Victim", base), enter("Other", base + 1)
    crowd.run(9, lambda: victim.feed is not None and other.feed is not None); crowd.run(3)
    check("set up", slots(ALPHA).get(base) == 4 and slots(ALPHA).get(base + 1) == 4)
    before = victim.maps; victim.longest_gap = 0

    stats = struct.pack("<HB", base, 0) + b"\x55" * 1240
    got = stranger(b"stats\0" + stats, to=("127.0.0.1", GAME[FIRST])); check("a server believes statistics from anyone", any("statResponse" in g for g in got), got)
    for how, start in (("plainly", b"stats\0"), ("other case", b"STATS\0"), ("leading space", b" stats\0"), ("newline", b"stats\n"), ("extra word", b"stats x\0"), ("quoted", b'"stats"\0'), ("comment", b"/**/stats\0")):
        got = stranger(start + stats); check(f"stats as the player are not accepted, {how}", not any("statResponse" in g for g in got), got)

    voice = struct.pack("<HB", base, 1) + bytes([20]) + b"\x11" * 20
    victim.send(OOB + b"v\0" + voice); crowd.run(1); own = other.voice
    other.voice = 0; stranger(b"v\0" + voice); 
    if own: check("voice as the player is not passed on", not other.voice)
    else: print("SKIP voice: these servers do not pass on even the player's own")

    # Their packets are refused, and must not get in the way of the player's own commands either.
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as claimant:
        claimant.bind(("127.0.0.2", 0)); claimant.connect(PROXY)
        for n in range(5): claimant.send(struct.pack("<IHBii", victim.sequence + 1000 + n, base & 0xFFFF, victim.server_id, victim.acknowledge, victim.reliable) + b"\0" * 20); crowd.run(0.05)
        mark = victim.reliable; victim.say_command("server list"); crowd.run(2); check("commands work while someone claims to be the player", any(n > mark and SECOND.encode() in c for n, c in victim.commands.items()))

    password = os.environ["RCON_PASSWORD"].encode()
    for how, start in (("plainly", b"rcon "), ("other case", b"RCON "), ("leading space", b" rcon "), ("quoted", b'"rcon" ')):
        got = stranger(start + password + b" status"); check(f"remote control is closed to the public, {how}", not any("map:" in g for g in got), f"{len(got)} replies")

    check("queries still work", any("Response" in g for g in stranger(b"getstatus x")))
    check("player unharmed", not victim.dead and victim.maps == before and slots(ALPHA).get(base) == 4 and victim.longest_gap < 0.5, f"longest gap {victim.longest_gap:.2f}s")
finally:
    for q in (base, base + 1): ask(ALPHA, "release", str(q))
sys.exit(bool(failed))
