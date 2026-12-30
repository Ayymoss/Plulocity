"""Asks a Plutonium server's agent about tickets that are not genuine: test_tickets.py AGENT_PORT [HOST]. A genuine one takes a real player."""
import os, random, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
import link
PORT, HOST = int(sys.argv[1]), sys.argv[2] if len(sys.argv) > 2 else "127.0.0.1"
failed = []
def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)
def made_up(n): return "".join(random.choice("0123456789abcdefABCDEF+/=") for _ in range(n)).encode()


def ask(ticket):
    began = time.time(); ok, text, out = link.ask(PORT, "login.check", payload=link.pack((1, ticket)), host=HOST); f = link.unpack(out) if ok else {}
    return ok, bool(link.one(f, 1)), link.text(f, 2) if ok else text, link.one(f, 3), time.time() - began


for what, t in (("nothing", b""), ("offline", b"offline"), ("one character", b"a"), ("15 characters", made_up(15)), ("16 characters", made_up(16)), ("512 made up", made_up(512)), ("4000 made up", made_up(4000)), ("odd bytes", bytes(range(1, 255)))):
    r = ask(t); check(r[0] and not r[1] and r[2] and not r[3], f"{what}: refused, \"{r[2]}\", in {r[4] * 1000:.0f} ms")
lane = link.AsProxy(PORT, HOST); began = time.time(); [lane.send(link.message(link.COMMAND, link.pack((2, link.pack((1, made_up(400)))), (3, 5000)), "agent.login.check", request=i + 1)) for i in range(60)]; got = {}
while len(got) < 60 and time.time() < began + 8:
    if (m := lane.read()).kind == link.RESULT: f = link.unpack(link.one(m.fields, 3, b"")); got[m.request] = not link.one(m.fields, 1) and not link.one(f, 1) and link.text(f, 2)
check(len(got) == 60 and all(got.values()), f"60 at once are all refused, in {time.time() - began:.2f} s"); lane.close()
print("PASS" if not failed else f"FAIL {len(failed)}"); sys.exit(bool(failed))
