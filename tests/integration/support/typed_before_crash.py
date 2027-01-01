"""What a client sends again after its server died must not run on the next one, as it may be what the server died of.

Straight to a running server, without a proxy. The same line comes with the first message after a move, where it has to
run, and after a rescue, where it must not. Run it as typed_in_chat.py, or for World at War with STACK_GAME and STACK_OFFSET.
"""
import os, random, struct, sys, threading, time
from fake_player import ask
from link import ADMIN, ALIVE, AsProxy, message, one, pack
OLD_GAME = os.environ.get("STACK_GAME", "").startswith("t4")
if OLD_GAME:
    from bot_player import Bot, Crowd, blob, slots
    from stack import AGENT, FIRST, GAME, GATEWAY
    agent = AGENT[FIRST]
else:
    from player import *
    import player
    if os.path.basename(os.path.dirname(player.__file__)) == "t5": import place; ALPHA = player.ALPHA = place.ALPHA; player.GATEWAY = place.GATEWAY  # its stacks have moved since its player was written
    agent = ALPHA[1]
failed = 0
def check(ok, what): global failed; failed += not ok; print("PASS" if ok else "FAIL", what, flush=True)
hosts = {**globals().get("AGENTS", {}), **globals().get("SERVERS", {})}; lane = AsProxy(28970, hosts[agent], ADMIN, (0, 0)) if agent in hosts else AsProxy(agent, lane=ADMIN, since=(0, 0))  # some have addresses of their own
typed = []
def listen():
    lane.stream.settimeout(None)
    while True:
        m = lane.read()
        if m.type.startswith("proxy."): typed.append(one(m.fields, 2, b"") + b"\n")
def stay():  # an agent hangs up on a proxy that says nothing
    while True: lane.send(message(ALIVE, pack((1, 5)))); time.sleep(3)
for work in listen, stay: threading.Thread(target=work, daemon=True).start()
def events():  # what players typed that the proxy has yet to hear of, or nothing after a while
    time.sleep(.6); out = b"".join(typed); typed.clear(); return out


class Old:
    def __init__(s, q, progress, text):
        print("import", ask(agent, "import", progress, blob(q, 7, GATEWAY, name="Repeats"))[:2])
        s.bot, s.crowd = Bot("Repeats", q, ("127.0.0.1", GAME[FIRST]), server_id=7), Crowd(); s.crowd.add(s.bot); s.type(text)
        s.crowd.run(15, lambda: s.bot.feed is not None); s.run(3)
    def type(s, text): s.bot.say_command(text)
    def run(s, seconds): s.crowd.run(seconds)
    def is_in(s): return slots(agent).get(s.bot.qport) in (4, 5)


class New:
    def __init__(s, q, progress, text):
        print("import", ask(agent, "import", progress, blob(q, 7, "Repeats"))[:2]); s.p = p = Player(q, ALPHA[0], 7); s.q, s.number = q, 0
        if not hasattr(p, "sent"):  # says nothing again by itself
            confirmed = getattr(p, "confirmed", lambda: p.reliable)
            def tick():
                line = b"\0\x1a" + struct.pack("<i", s.number) + s.text + b"\0" if s.number else b"\0\3"
                p.sock.send(struct.pack("<IHBii", p.sequence, q & 0xFFFF, p.server_id & 255, p.ack, confirmed()) + line); p.sequence += 1
            p.tick = tick
        s.type(text); p.run(15, lambda: p.states > 0); p.server_id = ident(ALPHA)
        if not hasattr(p, "sent"): m = me(ALPHA, q); p.reliable = int(m["rel"]) if m else 0
        p.run(1); p.server_id ^= 8; p.run(.5); p.server_id ^= 8; p.run(2)
    def type(s, text):
        if hasattr(s.p, "sent"): s.p.sent[max(s.p.sent) + 1] = text.encode()
        else: s.number += 1; s.text = text.encode()
    def run(s, seconds): s.p.run(seconds)
    def is_in(s): m = me(ALPHA, s.q); return bool(m) and m["state"] in "45"


rescued = {"boiii": "901,0,1", "cod4x": "901,0,0,0"}.get(os.environ.get("GAME_ID"), "901,0")
print("register", ask(agent, "register", "server")[:2])
for how, progress in ("moved", "-"), ("rescued", rescued):
    q = random.randrange(1000, 30000); events()
    p = (Old if OLD_GAME else New)(q, progress, "say /server repeated"); check(p.is_in(), f"{how}: in the game")
    heard = b"repeated" in events(); check(heard == (how == "moved"), f"{how}: what came with the first message {'ran' if heard else 'did not run'}")
    p.type("say /server afterwards"); p.run(1.5); got = events(); check(b"afterwards" in got and b"repeated" not in got, f"{how}: the next line runs {got}")
    print("release", ask(agent, "release", str(q))[:2]); time.sleep(1)
print("PASS" if not failed else f"FAIL {failed}"); sys.exit(bool(failed))
