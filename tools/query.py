"""Send connectionless queries: query.py host:port[,host:port...] [command...]"""
import socket, sys

def query(address, command):
    host, port = address.rsplit(":", 1)
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.settimeout(1.5)
        s.sendto(b"\xff\xff\xff\xff" + command.encode(), (host, int(port)))
        try:
            return s.recv(65535)[4:]
        except (socket.timeout, ConnectionError) as e:
            return f"<{type(e).__name__}>".encode()

for command in sys.argv[2:] or ["getinfo x", "getstatus", "getchallenge 0"]:
    for address in sys.argv[1].split(","):
        text = query(address, command).decode("latin-1")
        name, _, body = text.partition("\n")
        if name.startswith("challengeResponse"):
            print(address, command, "->", "challengeResponse", len(text), "bytes")
            continue
        line = body.split("\n")[0]
        fields = line.split("\\")[line.startswith("\\"):]  # Plutonium leaves the first one out for Black Ops
        info = dict(zip(fields[::2], fields[1::2]))
        keep = {k: info[k] for k in ("hostname", "sv_hostname", "mapname", "protocol", "clients", "sv_maxclients") if k in info}
        print(address, command, "->", name, len(text), "bytes", keep)
