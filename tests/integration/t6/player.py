"""An emulated Black Ops II player. On the wire it is Black Ops' own; what an agent carries has other sizes."""
import re, socket, struct, sys, os, time
sys.path.insert(1, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "t5"))
import importlib.util
from fake_player import ask
from link import only_for
_spec = importlib.util.spec_from_file_location("t5_player", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "t5", "player.py")); _t5 = importlib.util.module_from_spec(_spec); _spec.loader.exec_module(_t5)
me, ident = _t5.me, _t5.ident
ZOMBIES = os.environ.get("ZOMBIES") == "1"; O = 200 * ZOMBIES  # which of the two stacks
if __name__ == "player": only_for("t6zm" if ZOMBIES else "t6")
ALPHA, BRAVO = (O + 29861, O + 29871), (O + 29862, O + 29872); GATEWAY = f"172.16.{249 + 2 * ZOMBIES}.1"; STACK = "plut6zm" if ZOMBIES else "plut6"
if "THROWAWAY" in os.environ: GATEWAY, STACK = "127.0.0.1", os.environ["THROWAWAY"]
IW4MADMIN = f"127.0.0.1:{1643 if ZOMBIES else 1628}"
# As the game itself says it when it changes maps. Zombies adds the kind of game and the part of the map.
MAPS = {"alpha": "zm_nuked\nzstandard\n1\nnuked", "bravo": "zm_transit\nzstandard\n1\ntown"} if ZOMBIES else {"alpha": "mp_nuketown_2020\ntdm", "bravo": "mp_hijacked\ntdm"}
USERINFO, ENTITY, NAME, TYPING, STATS, SIZE = 0x730, 0x558C, 0x5590, 0x55D8, 0x40298, 0x4E180


class Player(_t5.Player):
    typed = 0
    def header(s, ahead): return struct.pack("<IHBii", s.sequence + ahead, s.qport & 0xFFFF, s.server_id & 255, s.ack, s.reliable)
    def type(s, text, times):
        s.typed += 1
        for _ in range(times): s.sock.send(struct.pack("<IHBii", s.sequence, s.qport & 0xFFFF, s.server_id & 255, s.ack, s.reliable) + b"\0\x1a" + struct.pack("<i", s.typed) + text.encode() + b"\0"); s.sequence += 1; time.sleep(.02)
    def synchronise(s, engine): s.reliable = int(engine["rel"]) if engine else 0  # rather than reading what the server says


def account(number): return number  # as the agent reports whose it is
SPECTATORS_ARE_A_TEAM = True  # for chat
NAME_AT = 5  # which column of a status
NOTICED_WITHIN = 4  # seconds until the proxy is sure that a server is gone
def game_address(server): return "127.0.0.1", server[0]


def blob(qport, server_id, name, out=500, inc=900, emulated=True):
    connection = bytearray(ENTITY - USERINFO); info = rf"\name\{name}\rate\25000\snaps\20\xnaddr\0a0a0a0a\password\x\protocol\2091\qport\{qport}\xuid\{10_000_000 + qport:x}".encode(); connection[:len(info)] = info
    identity = bytearray(TYPING - NAME); identity[:len(name)] = name.encode(); struct.pack_into("<Q", identity, 0x55C0 - NAME, 10_000_000 + qport)
    stats = bytearray(SIZE - STATS); struct.pack_into("<iI", stats, 0x4E050 - STATS, -1, 0x1FF)  # all arrived
    for at in (0x4E070, 0x4E118): struct.pack_into("<Q", stats, at - STATS, 10_000_000 + qport)
    body = struct.pack("<5i", out, inc, 0, qport, server_id) + struct.pack("<4sHxxiii", socket.inet_aton(GATEWAY), 9, 4, 4, 0) + bytes(connection) + bytes(identity) + bytes(stats)
    body += bytes(-len(body) % 4); return struct.pack("<3i24s", 0x33433654, len(body) + 36, emulated, b"" if emulated else b"127.0.0.1:1") + body
