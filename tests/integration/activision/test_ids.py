"""Whom the oldest games' makers are asked about, and that nobody gets the id of somebody else: run.py test_ids
Not for CoD2x, which makes its ids itself. With .env loaded, the proxy of that stack stopped, and the servers' names for the makers leading to STACK_GATEWAY, where this stands in for them."""
import random, re, socket, struct, threading, time
import player as t
from packing import pack

PORT = {"cod1": 20500, "coduo": 20600, "cod2": 20700, "cod2x": 20700}[t.GAME]; OOB = t.OOB; failed, asked, ids = [], [], {}
def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)
makers = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); makers.bind((t.GATEWAY, PORT))
def answer():
    while True:
        data, server = makers.recvfrom(4096); m = re.match(rb"\xff{4}getIpAuthorize (-?\d+) (\S+)", data)
        if m: asked.append(m[2].decode()); id = ids.get(m[2].decode()); id and makers.sendto(OOB + b"ipAuthorize " + m[1] + b" accept KEY_IS_GOOD %d %032x" % (id, id), server)
threading.Thread(target=answer, daemon=True).start(); server = t.game_address(t.ALPHA)
class Game:
    """At a port of the proxy's, which is this test here."""
    def __init__(s, port): s.s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1); s.s.bind((t.GATEWAY, port)); s.s.settimeout(.5); s.port = port
    def wait(s, start, seconds):
        end = time.time() + seconds
        while time.time() < end:
            try: data = s.s.recv(9999)
            except OSError: continue
            if data[4:].startswith(start): return data[4:]
    def challenge(s, ip, seconds=9):
        end = time.time() + seconds
        while time.time() < end:
            s.s.sendto(OOB + f'getchallenge {ip}:{3000} "{"0" * 32}"'.encode(), server)
            if r := s.wait(b"challengeResponse", 1): return int(r.split()[1])
    def connect(s, challenge, name, number):
        text = rf'"\protocol\{118 if t.SECOND else 22 if t.GAME == "coduo" else 6}\challenge\{challenge}\qport\{number}\name\{name}\rate\25000\snaps\20{chr(92)}cl_punkbuster\0"'.encode()
        s.s.sendto(OOB + b"connect " + (text if t.SECOND else pack(text)), server); return s.wait(b"connectResponse", 3)
def on(): return {l.split(" ", 7)[7]: l.split(" ")[0] for l in t.ask(t.ALPHA[1], "roster")[2].decode("latin-1").splitlines()}


t.ask(t.ALPHA[1], "status")  # this is the proxy, from here on
first = random.randrange(20000, 30000); ids["203.0.113.7"] = 111111
ann = Game(first); check(ann.connect(ann.challenge("203.0.113.7"), "Ann", 5001) and on().get("Ann") == "111111" and set(asked) == {"203.0.113.7"}, f"the makers are asked about the player's own address, and say who that is ({on()}, {set(asked)})")
# Vouched for, but never comes in. Later somebody else gets the same port of the proxy, and the makers do not answer.
gone = Game(first + 1); gone.challenge("203.0.113.7"); gone.s.close(); time.sleep(7); asked.clear(); began = time.time(); mal = Game(first + 1); number = mal.challenge("203.0.113.8", 12)
got = number and mal.connect(number, "Mal", 5002); who = on(); check(who.get("Mal") != "111111", f"nobody gets the id of who had the proxy's port before ({who}, after {time.time() - began:.0f} s)"); check("203.0.113.8" in asked, f"the makers are asked about them as well ({set(asked)})")
ids["203.0.113.8"] = 222222; bea = Game(first + 2); bea.connect(bea.challenge("203.0.113.8"), "Bea", 5003); time.sleep(1.5); check(on().get("Bea") == "222222", f"and whoever they vouch for has their own ({on()})")
# After a change of map the engine asks again. What a player has typed last must not say about whom.
import subprocess
def enter(q, name, ip):
    t.ask(t.ALPHA[1], "import", "-", t.blob(q, 7, name)); p = t.Player(q, t.ALPHA[0], 7); p.run(20, lambda: p.states); p.server_id = t.ident(t.ALPHA); p.run(2); t.ask(t.ALPHA[1], "address", f"{q},{ip}:3000"); return p
quick, slow = enter(5004, "Quick", "203.0.113.50"), enter(5005, "Slow", "203.0.113.51"); asked.clear(); states = quick.states, slow.states
subprocess.run(["docker", "exec", f"{t.STACK}-alpha", "rcon-cli", "map " + t.MAPS["bravo"].split()[0]], capture_output=True); quick.run(15, lambda: quick.states > states[0]); quick.server_id = t.ident(t.ALPHA); quick.run(1); quick_asked = set(asked); asked.clear(); end = time.time() + 12
while time.time() < end:  # one types all the time while the other is asked about
    quick.sent[max(quick.sent) + 1] = b"getchallenge 203.0.113.99:5"; quick.tick(); time.sleep(.01); slow.tick(); time.sleep(.04); quick.read(); slow.read()
print("  asked after the change:", quick_asked, set(asked), "map states", quick.states - states[0], slow.states - states[1]); check("203.0.113.99" not in asked, "nobody can choose about whom the makers are asked"); [t.ask(t.ALPHA[1], "release", str(q)) for q in (5004, 5005)]; print("PASS" if not failed else f"FAIL {len(failed)}")
