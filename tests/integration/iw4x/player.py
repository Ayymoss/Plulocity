"""An emulated Modern Warfare 2 player (IW4x). On the wire it is Modern Warfare 3's, but for a few numbers, and that large messages are compressed like the rest."""
import importlib.util, os, re, socket, struct
from fake_player import ask as _ask
from link import only_for

HERE = os.path.dirname(os.path.abspath(__file__))
_spec = importlib.util.spec_from_file_location("iw5_player", os.path.join(HERE, "..", "iw5", "player.py")); _iw5 = importlib.util.module_from_spec(_spec); _spec.loader.exec_module(_iw5)
_iw5.COMMAND, _iw5.LONG_COMMAND, _iw5.MAP, _iw5.PIECE, _iw5.STATISTICS = 3, None, 1, 1300, 7
_iw5.understood = lambda text: text.removesuffix(b"\n0\0") if text.startswith(b"loadingnewmap") and text.endswith(b"\n0\0") else b"ignored " + text if text.startswith(b"loadingnewmap") else text
Player, OOB, progress = _iw5.Player, _iw5.OOB, _iw5.progress

O, ZOMBIES, STACK, GATEWAY, IW4MADMIN = 500, False, "pluiw4", "172.16.254.1", "172.16.254.110:1624"
AGENTS = {30371: "172.16.254.11", 30372: "172.16.254.12"}  # by the number the tests know them by
if __name__ == "player": only_for("iw4x")
ALPHA, BRAVO = (30361, 30371), (30362, 30372)
_iw5.HOSTS = {30361: ("172.16.254.11", 28960), 30362: ("172.16.254.12", 28960)}
MAPS = {"alpha": "mp_rust\nwar", "bravo": "mp_terminal\nwar"}
SPECTATORS_ARE_A_TEAM = True  # for chat
NAME_AT = 4  # which column of a status
NOTICED_WITHIN = 11  # seconds until the proxy is sure that a server is gone. Here the whole address goes silent, where elsewhere this machine turns connections away
# From engine.h: the blocks that move with a player.
USERINFO, CHALLENGE, ENTITY, NAME, TYPING, LOGIN, SCRIPT_ID, STATS, ARRIVED, ACCOUNT, STATS_END = 0x670, 0x20E84, 0x212B8, 0x212C0, 0x212D0, 0x41AF8, 0x41B0A, 0x41B14, 0x43F16, 0x43F20, 0x43F28


def ask(port, command, arg="-", payload=b""): return _ask(28970, command, arg, payload, host=AGENTS[port])
def game_address(server): return _iw5.HOSTS[server[0]]
_iw5.ask = ask; me, ident = _iw5.me, _iw5.ident


def blob(qport, server_id, name, out=500, inc=900, emulated=True):
    connection = bytearray(ENTITY - USERINFO); info = rf"\name\{name}\rate\90000\snaps\20\xnaddr\0a0a0a0a\password\x\protocol\153\qport\{qport}".encode(); connection[:len(info)] = info
    struct.pack_into("<i", connection, CHALLENGE - USERINFO, qport * 7); account = 0x110000100000000 + 10_000_000 + qport
    stats = bytearray(STATS_END - STATS); stats[ARRIVED - STATS] = 0x7F; stats[5 + 200:5 + 260] = b"\1" * 60; struct.pack_into("<Q", stats, ACCOUNT - STATS, account)
    body = struct.pack("<5i", out, inc, 0, qport, server_id) + struct.pack("<i4sH10x", 4, socket.inet_aton(GATEWAY), 9) + bytes(connection) + name.encode().ljust(TYPING - NAME, b"\0")
    body += f"{account:016x}".encode().ljust(SCRIPT_ID - LOGIN, b"\0") + bytes(stats)
    body += bytes(-len(body) % 4); return struct.pack("<3i24s", 0x31345749, len(body) + 36, emulated, b"" if emulated else b"127.0.0.1:1") + body
