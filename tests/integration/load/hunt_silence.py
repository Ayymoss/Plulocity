"""Switches a crowd until someone stops hearing from their server, then records why: hunt_silence.py SOURCE_IP SECONDS"""
from stack import GATEWAY, O, PREFIX
import random, re, socket, subprocess, sys, threading, time
from bot_player import Bot, Crowd, ask, blob, slots
AGENT = {"alpha": (O + 28971), "bravo": (O + 28972), "charlie": (O + 28975)}; GAME = {"alpha": (O + 28961), "bravo": (O + 28962), "charlie": (O + 28963)}
order = list(AGENT); source = sys.argv[1]; end = time.time() + int(sys.argv[2]); base = random.randrange(1000, 30000); crowd = Crowd()

def sessions():
    with socket.create_connection(("127.0.0.1", (O + 28951)), 2) as s:
        s.sendall(b"main sessions\n"); time.sleep(0.2); return s.recv(1 << 20).decode()

def examine(b, server, found):
    port = b.sock.getsockname()[1]
    line = lambda: next((l for l in sessions().splitlines() if f":{port} " in l), "no session")
    found.append(("session", line())); time.sleep(1); found.append(("1s later", line()))
    found.append(("agent", [p for p in ask(AGENT[server], "status")[1].split("|") if f"qport={b.qport} " in p]))
    # who is the server sending to, and does anything arrive at the proxy's side of docker?
    out = subprocess.run(["sudo", "timeout", "2", "tcpdump", "-nqi", "any", "-c", "400", f"udp port {GAME[server]}"], capture_output=True, text=True).stdout
    flows = {}
    for l in out.splitlines():
        m = re.search(r"^\S+ (\S+)\s+(?:In|Out)\s+IP (\S+) > (\S+): ", l)
        if m: flows[m.groups()] = flows.get(m.groups(), 0) + 1
    names = subprocess.run(["sudo", "ss", "-unap"], capture_output=True, text=True).stdout
    found.append(("flows", sorted(flows.items(), key=lambda f: f[0])[:400])); found.append(("proxy sockets", len(re.findall("dotnet", names))))

try:
    for i in range(30):
        ask(AGENT["alpha"], "import", payload=blob(base + i, 7, source, name=f"Bot{i}")); crowd.add(Bot(f"Bot{i}", base + i, ("127.0.0.1", (O + 28950)), server_id=7)); crowd.run(0.02)
    crowd.run(8, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(1)
    at, moves = {b: 0 for b in crowd.bots}, 0
    while time.time() < end:
        for b in crowd.bots: at[b] = (at[b] + 1) % 3; b.before = b.maps; b.say_command("server " + order[at[b]]); moves += 1
        crowd.run(7, lambda: all(b.maps > b.before for b in crowd.bots)); crowd.run(0.4)
        stuck = [b for b in crowd.bots if time.time() - b.last_packet > 2]
        if stuck:
            b = stuck[0]; server = order[at[b]]; found = []; print(f"after {moves} moves: {len(stuck)} silent; {b.name} qport={b.qport} port={b.sock.getsockname()[1]} on {server}")
            t = threading.Thread(target=examine, args=(b, server, found)); t.start()
            while t.is_alive(): crowd.run(0.2)
            for k, v in found:
                if k != "flows": print(k, v)
                else: print("flows"); [print("  ", *f, n) for f, n in v]
            break
    else: print(f"no silence in {moves} moves")
finally:
    for b in crowd.bots:
        for a in AGENT.values(): ask(a, "release", str(b.qport))
