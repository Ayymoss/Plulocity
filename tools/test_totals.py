"""Combined totals: test_totals.py PROXY_PORT SOURCE_IP. Expects backends on (O + 28961)/(O + 28962), agents on (O + 28971)/(O + 28972)."""
from stack import GATEWAY, O, PREFIX
import socket, sys, time
from fake_player import ask, blob

def query(port, command):
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.settimeout(1); s.sendto(b"\xff" * 4 + command, ("127.0.0.1", port)); lines = s.recv(65535)[4:].decode("latin-1").split("\n")
    parts = lines[1].split("\\")
    return dict(zip(parts[1::2], parts[2::2])), [l for l in lines[2:] if l]

proxy, source = int(sys.argv[1]), sys.argv[2]
qports = {(O + 28971): range(6000, 6003), (O + 28972): range(6100, 6102)}
before = sum(len(query(p, b"getstatus")[1]) for p in ((O + 28961), (O + 28962)))
for agent, ids in qports.items():
    for q in ids: print(agent, q, ask(agent, "import", payload=blob(q, 0x70, source))[:2])
time.sleep(2.2)
real = sum(len(query(p, b"getstatus")[1]) for p in ((O + 28961), (O + 28962)))
info, _ = query(proxy, b"getinfo abc"); status, players = query(proxy, b"getstatus abc")
print("direct:", real, "players (", before, "before ) | proxy info:", info.get("clients"), "/", info["sv_maxclients"], "| proxy status:", len(players), "/", status["sv_maxclients"], "| challenge", info["challenge"], status["challenge"])
ok = real == before + 5 and int(info["clients"]) == len(players) == real and info["sv_maxclients"] == status["sv_maxclients"] == "64" and info["challenge"] == status["challenge"] == "abc"
for agent, ids in qports.items():
    for q in ids: ask(agent, "release", str(q))
time.sleep(2.2)
after = int(query(proxy, b"getinfo x")[0]["clients"])
print("after release:", after)
print("PASS" if ok and after == before else "FAIL")
