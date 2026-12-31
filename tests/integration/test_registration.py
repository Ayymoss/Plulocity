"""The proxy putting networks into server lists by itself, with simulated servers and lists: test_registration.py [FOLDER_OF_THE_PROXY]

What real servers send was recorded from them, with keys that do not exist. No list hears of any of this.
"""
import hashlib, http.server, json, os, socket, struct, sys, threading, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *

P = 32700; got, masters = [], []
# A CoD4x server's answer to Steam's query, and what follows the asker's text. And all of what it registers with.
INFO, REST = b"\xff\xff\xff\xffI\x15Play CoD4 crash\0mp_crash\0main\0Call of Duty 4 - Modern Warfare\0\x04\x1f\x03\x10\x02dl\0\0" + b"1.8\0\x80\x20\x71", b"\0war\0\0\1\0\0\0"
TOKEN, CHALLENGE = "0123456789ABCDEFfedcba9876543210", "C0FFEE" * 10 + "ABCD"


class Plutonium(http.server.BaseHTTPRequestHandler):
    def do_POST(s): got.append((time.time(), s.path, dict(s.headers), json.loads(s.rfile.read(int(s.headers["Content-Length"]))))); s.send_response(401 if len(got) < 3 else 200); s.send_header("Content-Length", "0"); s.end_headers()
    def log_message(s, *a): pass


def cod4x_list(door):
    """Asks for the token first, then takes whatever comes."""
    while True:
        s, _ = door.accept(); s.settimeout(2); data = b""
        while not data.endswith(struct.pack("<ii", 4, 0)): data += more(s)
        first = not masters; masters.append(data); part = lambda x: struct.pack("<i", len(x)) + x
        s.sendall(OOB + b"masterHeartbeatResponse\0" + struct.pack("<i", 0) + part(struct.pack("<ii", 1, 3) + CHALLENGE.encode() + b"\0" if first else struct.pack("<ii", 1, 1)) + part(struct.pack("<i", 0))); s.close()


class CoD4x(Server):
    # So that the proxy has an answer for the list before it knows the network's total, and still has it when it first tells the list.
    def takes(self, p): return .3 if p.startswith(OOB + b"getstatus") else .2
    def answer_query(self, p):
        if p.startswith(OOB + b"TSource Engine Query "): return INFO + p.split(b" ")[-1] + REST


def main():
    web = http.server.ThreadingHTTPServer(("127.0.0.1", P), Plutonium); threading.Thread(target=web.serve_forever, daemon=True).start()
    door = socket.create_server(("127.0.0.1", P + 1)); threading.Thread(target=cod4x_list, args=(door,), daemon=True).start()
    proxy = Proxy(sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy", P + 2); proxy.environment = {"PLULOCITY_TEST_PLUTONIUM": f"http://127.0.0.1:{P}", "PLULOCITY_TEST_COD4X": f"127.0.0.1:{P + 1}", "PLULOCITY_LISTING_KEY_WAW": "made-up", "PLULOCITY_LISTING_KEY_COD_4": TOKEN, "PLULOCITY_LISTING_KEY_BIG": "another"}
    s = [Server(P + 10 + 2 * i, i, slots=n) for i, n in enumerate((30, 40, 8))]; c = [CoD4x(P + 20 + 2 * i, i, slots=16, map="mp_crash", mode="war") for i in range(2)]
    proxy.network("waw", P + 3, {"one": s[0], "two": s[1]}, default="one", announce=True); proxy.network("keyless", P + 4, {"it": s[2]}, announce=True); proxy.network("cod-4", P + 5, {"one": c[0], "two": c[1]}, game="cod4x", default="one", announce=True, name="Two of them")
    b = [Server(P + 40 + 2 * i, i, slots=40) for i in range(2)]; proxy.network("big", P + 6, {"one": b[0], "two": b[1]}, default="two", announce=True); crowd = [Player(f"P{i}", 100 + i, b[i % 2], P + 6) for i in range(80)]; beats = lambda: [len(g[3]["players"]) for g in got if g[2]["Authorization"].endswith("another")]
    proxy.write("plugins/Seventh.cs", plugin("Seventh", "context.Network.Listing.Round = 7;")); proxy.write("networks/big/plugins/Seventh.json", "{}")
    ann, bob = Player("Ann", 5, s[0], P + 3), Player("Bob^1", 6, s[1], P + 3); s[1].players[9] = {"id": "77", "name": "Emulated", "address": "-", "emulated": 1}
    try:
        mine = lambda: [g for g in got if g[2]["Authorization"].endswith("made-up")]; proxy.start(); check(until(lambda: mine(), 20), "Plutonium is told"); at, path, head, body = mine()[0]
        check(path == "/api/servers" and head["Authorization"] == "ServerKey made-up" and head["Content-Type"].startswith("application/json") and head.get("X-Plutonium-Revision") == "5417", f"as a server tells it, with the version it runs, or no game shows it {path}")
        check(set(body) == {"bots", "codInfo", "description", "gametype", "hardcore", "map", "maxplayers", "password", "players", "port", "voice"} and body["port"] == P + 3 and body["maxplayers"] == 64 and body["map"] == "mp_castle" and body["gametype"] == "dm" and body["bots"] == 0 and body["codInfo"] == "\\rounds\\0\\aimassist\\1", f"what it is told {body}")
        check(proxy.wait("waw .*not in the game's server list: Plutonium does not accept its server key"), "a key that is no good is named as the reason"); check(proxy.wait("keyless .*takes a server key.*PLULOCITY_LISTING_KEY_KEYLESS"), "and so is one that is missing"); check("made-up" not in proxy.said and TOKEN not in proxy.said, "keys are not in the log")
        check(until(lambda: len(mine()) > 1, 34) and 25 < mine()[1][0] - at < 35, f"again after half a minute"); check(proxy.wait("waw .*the network is in the game's server list"), "which it then says"); check(sorted((p["id"], p["username"]) for p in mine()[1][3]["players"]) == [(1005, "Ann"), (1006, "Bob^1")], f"with the players of all servers, and only people {mine()[1][3]['players']}")

        check(until(lambda: len(masters) > 1, 20), f"CoD4x's list is told, too {len(masters)}"); first, second = masters[:2]; info = INFO.replace(b"Play CoD4 crash", b"Two of them").replace(b"\x04\x1f\x03\x10\x02", b"\x04\x1f\x00\x20\x00")[:-2] + struct.pack("<H", P + 5) + REST
        def message(number, token, tail): body = struct.pack("<i", 1) + info + tail; return OOB + b"heartbeat COD-4\0" + struct.pack("<Hi", P + 5, number) + token + struct.pack("<i", len(body)) + body + struct.pack("<ii", 4, 0)
        tail = first[-8 - 71:-8]; check(first == message(0, b"", tail) and tail[4:8] == struct.pack("<i", 1154) and len(tail) == 71 and tail[-1] == 0, f"exactly as a server does it {first}")
        proof = hashlib.sha256(f"{TOKEN}.{CHALLENGE}".encode()).hexdigest().upper().encode(); check(second == message(1, struct.pack("<ii", 77, 2) + b"01234567" + proof + b"\0", tail) and TOKEN.encode() not in second, "then with proof of the token, but not the token"); check(proxy.wait("cod-4 .*the network is in the game's server list"), "and says so")
        check(until(lambda: any("another" in g[2]["Authorization"] and g[3]["codInfo"] == "\\rounds\\7\\aimassist\\1" for g in got), 5), "the round is what a plugin says")
        # All were on before the proxy, as whoever comes later has to log in.
        check(until(lambda: 64 in beats(), 34), f"80 on 80 slots are told as full {beats()}")
        for i, x in enumerate(crowd[72:]): x.leave(); b[i % 2].players.pop(x.number)
        for x in s: x.stop()
        seen = len(mine()); check(until(lambda: "0 of 2" in proxy.control("networks"), 12) and proxy.wait("waw .*none of its servers is up", 32), "with no server up it is not listed"); check(len(mine()) <= seen + 1, "nor told"); check(until(lambda: beats() and beats()[-1] == 63, 34), f"and 72 as 63 of 64, so that people can still join {beats()}")
    finally: [x.leave() for x in crowd]; ann.leave(); bob.leave(); proxy.close()


main(); finish()
