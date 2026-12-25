"""Emulated T4 player for test servers.

It skips the login: the agent imports a fabricated connection, as a proxy switch would,
then this speaks enough of the protocol to receive the map state.
Test servers only. Needs PLULOCITY_SECRET.
"""
import os, socket, struct, time

# From each game's engine.h: carried_magic, the size of the connection block, of the identity block, what must be set in it,
# and the end of an address, which in zombies says to send there directly.
LAYOUTS = {"t4mp": (0x34433454, 0x21334 - 0x6EC, 0xBA0B8 - 0xBA05A, {}, 0),
           "t4sp": (0x315A3454, 0x11544 - 0x6F0, 0x58D30 - 0x554D5, {0x2000: 0x7F}, 0x68)}  # all stats have arrived
LAYOUTS |= dict.fromkeys(("t5mp", "t5sp"), LAYOUTS["t4mp"])  # not used: see t5/player.py
BLOB_MAGIC, CONNECTION, IDENTITY, IDENTITY_BYTES, ADDRESS_HANDLE = LAYOUTS[os.environ.get("STACK_GAME", "t4mp")]

def ask(port, command, arg="-", payload=b"", host="127.0.0.1"):
    with socket.create_connection((host, port), 6) as s:
        s.settimeout(6)
        s.sendall(f"{os.environ['PLULOCITY_SECRET']} {command} {arg} {len(payload)}\n".encode() + payload)
        data = b""
        while chunk := s.recv(65536): data += chunk
    head, _, body = data.partition(b"\n")
    ok, _, text = head.decode("latin-1").split(" ", 2)
    return ok == "ok", text, body

def blob(qport, server_id, source_ip, out=500, inc=900, name=None):
    connection, identity = bytearray(CONNECTION), bytearray(IDENTITY)
    for at, value in IDENTITY_BYTES.items(): identity[at] = value
    info = rf"\name\{name or f'Fake{qport}'}\rate\25000\snaps\20\cl_voice\1\protocol\101\qport\{qport}".encode()
    connection[:len(info)] = info
    body = struct.pack("<6i", out, inc, 0, qport, server_id, 10_000_000 + qport) + struct.pack("<4s4sH10xi", b"\x04\0\0\0", socket.inet_aton(source_ip), 9, ADDRESS_HANDLE) + bytes(connection + identity)
    body += bytes(-(len(body) + 36) % 4)
    return struct.pack("<3i24x", BLOB_MAGIC, len(body) + 36, 1) + body

class FakePlayer:
    def __init__(self, target, qport, server_id, out=500, inc=900):
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.connect(target); self.sock.settimeout(0.02)
        self.qport, self.server_id = qport, server_id
        self.sequence, self.acknowledge, self.reliable = inc + 1, out - 1, 0
        self.fragments, self.gamestates, self.log = {}, 0, []

    def send(self):
        self.sock.send(struct.pack("<IHBii", self.sequence, self.qport, self.server_id, self.acknowledge, self.reliable))
        self.sequence += 1

    def send_stats(self):
        for i in range(7):
            self.sock.send(b"\xff" * 4 + b"stats\0" + struct.pack("<HB", self.qport, i) + bytes(752 if i == 6 else 1240))

    def receive(self, drop_gamestate=False):
        """Handles what has arrived. True once a whole map state is in."""
        while True:
            try: p = self.sock.recv(65535)
            except TimeoutError: return False
            if p[:4] == b"\xff" * 4:
                self.log.append(p[4:].split(b"\n")[0].decode("latin-1"))
                if p[4:].startswith(b"requeststats"): self.send_stats()
                continue
            raw, = struct.unpack_from("<I", p)
            sequence = raw & 0x7FFFFFFF
            if not raw >> 31:
                self.acknowledge = sequence
                continue
            start, length = struct.unpack_from("<IH", p, 4)
            parts = self.fragments.setdefault(sequence, {})
            parts[start] = length
            if length < 0x48C:
                complete = sum(parts.values()) == start + length
                self.log.append(f"mapstate {start + length}b" + (" (dropped)" if drop_gamestate else ""))
                if complete and not drop_gamestate:
                    self.acknowledge = sequence
                    self.gamestates += 1
                    return True
                if drop_gamestate: drop_gamestate = False
