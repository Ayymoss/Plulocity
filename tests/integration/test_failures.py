"""Switching when things go wrong: test_failures.py full|hang|kill|crash|freeze SOURCE_IP. Acts on the plulocity-bravo container."""
from stack import GATEWAY, O, PREFIX
import random, subprocess, sys, time
from bot_player import Bot, Crowd, ask, blob, slots

case, source = sys.argv[1], sys.argv[2]
A, B, C = (O + 28971), (O + 28972), (O + 28975)
base = random.randrange(1000, 30000); crowd = Crowd(); filler = []
docker = lambda *a: subprocess.run(["docker", *a, f"{PREFIX}-bravo"], check=True, capture_output=True)
def said(b, text): return any(text in c for c in b.commands.values())
def join(n):
    for i in range(n):
        ok, text, _ = ask(A, "import", payload=blob(base + i, 7, source, name=f"Bot{i}"))
        if not ok: sys.exit(f"import: {text}")
        crowd.add(Bot(f"Bot{i}", base + i, ("127.0.0.1", (O + 28950)), server_id=7)); crowd.run(0.02)
    crowd.run(8, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(1)
    for b in crowd.bots: b.longest_gap = 0
def report(ok, **facts): print("PASS" if ok else "FAIL", case, facts); return ok
def move(bots, to):
    for b in bots: b.say_command(f"server {to}")
good = False
try:
    if case == "full":
        join(6)
        for i in range(31): filler.append(base + 100 + i); ask(B, "import", payload=blob(filler[-1], 7, source))
        move(crowd.bots, "bravo"); crowd.run(6)
        a, b = slots(A), slots(B)
        moved = [x for x in crowd.bots if b.get(x.qport) == 4 and x.map == "mp_airfield"]
        stayed = [x for x in crowd.bots if a.get(x.qport) == 4 and x.map == "mp_castle"]
        good = report(len(moved) == 1 and len(stayed) == 5 and all(said(x, b"server is full") for x in stayed) and not any(x.dead for x in crowd.bots),
                      moved=len(moved), stayed=len(stayed), told=sum(said(x, b"server is full") for x in stayed), silence=round(max(x.longest_gap for x in crowd.bots), 2))
    elif case == "hang":
        join(8); docker("pause"); move(crowd.bots, "bravo"); crowd.run(7); docker("unpause")
        a = slots(A); stayed = [x for x in crowd.bots if a.get(x.qport) == 4 and not x.dead]
        gap = max(x.longest_gap for x in crowd.bots); crowd.run(4)
        ghosts = {q: s for q, s in slots(B).items() if base <= q < base + 8 and s > 1}
        move(crowd.bots, "bravo"); crowd.run(6); b = slots(B)
        later = [x for x in crowd.bots if b.get(x.qport) == 4 and x.map == "mp_airfield"]
        good = report(len(stayed) == 8 and gap < 2.5 and not ghosts and len(later) == 8, stayed=len(stayed), silence=round(gap, 2), ghosts=ghosts, moved_after_recovery=len(later))
    elif case == "kill":
        join(12); move(crowd.bots, "bravo"); crowd.run(0.18); docker("kill"); crowd.run(10)
        a = slots(A) | slots(C); stayed = [x for x in crowd.bots if a.get(x.qport) == 4 and not x.dead and time.time() - x.last_packet < 1]
        lost = [x for x in crowd.bots if x not in stayed]
        stranded = [x for x in lost if a.get(x.qport, 0) > 1]
        good = report(len(stayed) == 12, saved=len(stayed), lost=len(lost), stranded=len(stranded), map=sorted({x.map for x in crowd.bots}))
    elif case in ("crash", "freeze"):
        # Everyone is playing on bravo when it dies, or stops responding for a while.
        join(12); move(crowd.bots, "bravo"); crowd.run(7)
        before = sum(s == 4 for q, s in slots(B).items() if base <= q < base + 12)
        for x in crowd.bots: x.longest_gap = 0
        docker("kill" if case == "crash" else "pause"); start = time.time()
        took = crowd.run(18, lambda: all(x.map in ("mp_castle", "mp_makin") and x.feed is not None or x.dead for x in crowd.bots))
        crowd.run(3); saved = lambda: slots(A) | slots(C)  # all have the same game mode, so they spread out
        a = saved(); ok = [x for x in crowd.bots if a.get(x.qport) == 4 and not x.dead and time.time() - x.last_packet < 1]
        told = sum(said(x, b"went down") for x in ok); ghosts = {}
        if case == "freeze":
            docker("unpause"); crowd.run(5)
            ghosts = {q: s for q, s in slots(B).items() if base <= q < base + 12 and s > 1}
            a = saved(); ok = [x for x in ok if not x.dead and a.get(x.qport) == 4]
        errors = sorted({e for x in crowd.bots for e in x.errors})
        good = report(before == 12 and len(ok) == 12 and told == 12 and not ghosts, playing_before=before, rescued=len(ok), told=told,
                      back_in_game_after=took and round(took, 1), silence=round(max(x.longest_gap for x in crowd.bots), 1), ghosts=ghosts, errors=errors)
finally:
    if case in ("hang", "freeze"): subprocess.run(["docker", "unpause", f"{PREFIX}-bravo"], capture_output=True)
    for q in [b.qport for b in crowd.bots] + filler:
        for p in (A, B, C):
            try: ask(p, "release", str(q))
            except OSError: pass
sys.exit(not good)
