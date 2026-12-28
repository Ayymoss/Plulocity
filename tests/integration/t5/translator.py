"""Throwaway: can a real Black Ops client play on a -lan server behind a listed one?

The listed server only does the opening handshake. After that this unwraps what the client sends and passes it
on, plain, to a -lan server, and wraps the replies.

A wrapped packet: type 6, version 2, receiver's id (2), sequence (2), tag (8, the same for the whole connection),
length (2), then the body XORed with the listed server's 8-byte session id and padded to 8. Anything past the
padded part is plain.

    python3 translator.py LISTEN_IP:PORT LISTED_IP:PORT LAN_IP:PORT SESSION_ID_HEX|container:NAME [CONTROL_PORT]

With a control port, "move CONNECTION_ID FROM_AGENT_PORT TO_AGENT_PORT TO_IP:PORT" sent there, from this machine,
moves a player mid-game. That needs the proxy's key, see support/link.py, and tests/integration/support on PYTHONPATH.

Never prints packet contents, since a connect holds login data.
"""
import collections, re, select, socket, struct, subprocess, sys, time

OOB = b"\xff" * 4
TO_LISTED = (b"getinfo", b"getstatus", b"ping")


def xor(data, key):
    return bytes(b ^ key[i & 7] for i, b in enumerate(data))


def unwrap(packet, key):
    if len(packet) < 16 or packet[:2] != b"\x06\x02": return None
    length, = struct.unpack_from("<H", packet, 14); padded = (length + 7) & ~7
    if 16 + padded > len(packet): return None
    return xor(packet[16:16 + padded], key)[:length] + packet[16 + padded:]


def wrap(payload, key, receiver, sequence, tag):
    body = payload + b"\1" * (-len(payload) % 8)
    return struct.pack("<BBHH", 6, 2, receiver, sequence & 0xFFFF) + tag + struct.pack("<H", len(payload)) + xor(body, key)


def word(payload):
    return re.split(rb"[^a-z_]", payload[4:28].lower().lstrip(b"\0 \t\r\n\"'"))[0]


def is_refused(payload):
    return b"rcon" in payload[4:24].lower() or payload[4:7].lower() == b"pb_"


def session_id(source):
    if not source.startswith("container:"): return bytes.fromhex(source)
    log = subprocess.run(["docker", "logs", source[10:]], capture_output=True); text = log.stdout + log.stderr
    return bytes.fromhex(re.findall(rb"listening for secid ([0-9a-f]{8} [0-9a-f]{8})", text)[-1].decode())


class Client:
    def __init__(self, address, key):
        self.address, self.key, self.tag, self.receiver, self.sequence, self.seen = address, key, None, None, 0, time.time()
        self.connection = self.server = None
        self.listed, self.game = (socket.socket(socket.AF_INET, socket.SOCK_DGRAM) for _ in range(2)); self.counts = collections.Counter()

    def send(self, public, payload):
        public.sendto(wrap(payload, self.key, self.receiver, self.sequence, self.tag), self.address); self.sequence += 1


def move(clients, public, words):
    """The same steps as the proxy. Nothing is passed on meanwhile, because there is only one thread."""
    from fake_player import ask
    connection, source, target = map(int, words[1:4]); host, port = words[4].rsplit(":", 1)
    c = next((c for c in clients.values() if c.connection == connection), None)
    if c is None: return "nobody has that connection id"
    ok, text, state = ask(source, "export", str(connection))
    if not ok: return f"export: {text}"
    ok, level, _ = ask(target, "import", payload=state)
    if not ok: return f"import: {level}"
    c.server = (host, int(port)); c.counts.clear()
    c.send(public, OOB + b"loadingnewmap\n" + level.replace(" ", "\n").encode())
    return f"moved to {level}, release: {ask(source, 'release', str(connection))[:2]}"


def main():
    at = lambda s: (s.rsplit(":", 1)[0], int(s.rsplit(":", 1)[1]))
    listen, listed, game = map(at, sys.argv[1:4]); clients = {}; owner = {}
    public = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); public.bind(listen); control = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); report = time.time(); numbers = {}
    control.bind(("127.0.0.1", int(sys.argv[5]) if len(sys.argv) > 5 else 0))
    while True:
        for s in select.select([public, control, *owner], [], [], 1)[0]:
            try: data, sender = s.recvfrom(4096)
            except ConnectionError: continue
            if s is control:
                try: answer = move(clients, public, data.decode().split())
                except (OSError, ValueError, IndexError) as e: answer = f"failed: {e!r}"
                print(time.strftime("%H:%M:%S"), answer, flush=True); control.sendto(answer.encode(), sender)
            elif s is public:
                c = clients.get(sender)
                if c is None:
                    if len(clients) >= 200: continue
                    c = clients[sender] = Client(sender, session_id(sys.argv[4])); c.server = game; owner[c.listed] = owner[c.game] = c; numbers[sender] = len(numbers) + 1
                c.seen = time.time()
                if data[:2] == b"\x06\x02":
                    payload = unwrap(data, c.key)
                    if payload is None: c.counts["bad"] += 1; continue
                    c.tag = data[6:14]
                    if payload[:4] == OOB:
                        if is_refused(payload): c.counts["refused " + word(payload).decode()] += 1; continue
                        c.counts["> " + word(payload).decode()] += 1
                    elif len(payload) <= 15: c.counts["refused short"] += 1; continue
                    else: c.counts["> in game"] += 1; c.connection, = struct.unpack_from("<h", payload, 4)
                    c.game.sendto(payload, c.server)
                elif data[:4] != OOB or word(data) in TO_LISTED:
                    # A new handshake is someone starting over, often from the same port.
                    if data[0] == 1 and c.tag: c.tag = c.receiver = c.connection = None; c.sequence = 0; c.server = game; c.key = session_id(sys.argv[4]); c.counts.clear()
                    c.counts[f"handshake {data[0]}" if data[:4] != OOB else "query"] += 1; c.listed.sendto(data, listed)
            elif (c := owner.get(s)) is None: continue
            elif s is c.listed:
                if data[:4] != OOB and len(data) >= 4:
                    if data[0] in (5, 6) and c.tag: c.counts[f"listed server sent {data[0]}"] += 1; continue
                    if data[0] in (2, 4): c.receiver, = struct.unpack_from("<H", data, 2)
                    c.counts[f"handshake reply {data[0]}"] += 1
                public.sendto(data, c.address)
            elif sender == c.server and c.tag and c.receiver is not None:
                c.counts["< " + (word(data).decode() if data[:4] == OOB else "in game")] += 1
                c.send(public, data)
        now = time.time()
        if now - report > 5:
            report = now
            for a, c in list(clients.items()):
                if c.tag or any(k.startswith("handshake") for k in c.counts): print(time.strftime("%H:%M:%S"), "client", numbers[a], dict(c.counts), flush=True)
                if now - c.seen > 40:
                    del clients[a], owner[c.listed], owner[c.game]; c.listed.close(); c.game.close()


if __name__ == "__main__": main()
