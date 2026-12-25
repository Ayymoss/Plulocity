"""An emulated Black Ops II player. On the wire it is Black Ops' own; what an agent carries has other sizes."""
import re, socket, struct, sys, os
sys.path.insert(1, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "t5"))
import importlib.util
from fake_player import ask
_spec = importlib.util.spec_from_file_location("t5_player", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "t5", "player.py")); _t5 = importlib.util.module_from_spec(_spec); _spec.loader.exec_module(_t5)
Player, me, ident = _t5.Player, _t5.me, _t5.ident
ZOMBIES = os.environ.get("ZOMBIES") == "1"; O = 200 * ZOMBIES  # which of the two stacks
ALPHA, BRAVO = (O + 29861, O + 29871), (O + 29862, O + 29872); GATEWAY = f"172.16.{249 + 2 * ZOMBIES}.1"
USERINFO, ENTITY, NAME, LOGIN, STATS, SIZE = 0x730, 0x558C, 0x5590, 0x55E0, 0x40298, 0x4E180


def blob(qport, server_id, name, out=500, inc=900, emulated=True):
    connection = bytearray(ENTITY - USERINFO); info = rf"\name\{name}\rate\25000\snaps\20\protocol\2091\qport\{qport}\xuid\{10_000_000 + qport:x}".encode(); connection[:len(info)] = info
    identity = bytearray(LOGIN - NAME); identity[:len(name)] = name.encode(); struct.pack_into("<Q", identity, 0x55C0 - NAME, 10_000_000 + qport)
    stats = bytearray(SIZE - STATS); struct.pack_into("<iI", stats, 0x4E050 - STATS, -1, 0x1FF)  # all arrived
    for at in (0x4E070, 0x4E118): struct.pack_into("<Q", stats, at - STATS, 10_000_000 + qport)
    body = struct.pack("<7i", out, inc, 0, qport, server_id, 10_000_000 + qport, 0) + struct.pack("<4sHxxiii", socket.inet_aton(GATEWAY), 9, 4, 4, 0) + bytes(connection) + bytes(identity) + bytes(stats)
    body += bytes(-len(body) % 4); return struct.pack("<3i24s", 0x31433654, len(body) + 36, emulated, b"" if emulated else b"127.0.0.1:1") + body
