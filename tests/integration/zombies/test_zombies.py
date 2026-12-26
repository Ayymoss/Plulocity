"""World at War zombies through the proxy, on the deploy/test/t4zm stack: test_zombies.py [move] [full] [chat] [restart] [over] [starting] [crash]

"chat" needs ApiProbe in the proxy. "crash" kills the nacht container and starts it again afterwards.
"""
import os, random, re, subprocess, sys, threading, time
from rcon import rcon
from stack import AGENT, GAME, GATEWAY, PREFIX, PROXY
from bot_player import Bot, Crowd, ask, blob, slots

MAP = {"derriese": "nazi_zombie_factory", "nacht": "nazi_zombie_prototype", "verruckt": "nazi_zombie_asylum", "shinonuma": "nazi_zombie_sumpf"}
base = random.randrange(1000, 30000); crowd = Crowd(); failed = 0

def check(name, ok, **facts):
    global failed; failed += not ok; print("PASS" if ok else "FAIL", name, facts, flush=True)

def people(server):
    """id -> (player id, name), as the server knows them."""
    ok, _, lines = ask(AGENT[server], "roster")
    return {int(f[2]): (int(f[0]), f[7]) for f in (l.split(" ", 7) for l in lines.decode("latin-1").splitlines())} if ok else {}

def server_of(b): return next((s for s in AGENT if slots(AGENT[s]).get(b.qport, 0) > 1), None)

def said(b): return [c[2:].decode('latin-1').strip('"\x15 ') for c in b.commands.values() if c[:2] == b"h " and len(c) > 4]

def join(n):
    bots = []
    for _ in range(n):
        q = base + len(crowd.bots); name = f"Survivor{len(crowd.bots)}"
        ok, text, _ = ask(AGENT["derriese"], "import", payload=blob(q, 7, GATEWAY, name=name))
        if not ok: sys.exit(f"import: {text}")
        bots.append(Bot(name, q, PROXY, server_id=7)); crowd.add(bots[-1]); crowd.run(0.05)
    crowd.run(10, lambda: all(b.feed is not None for b in bots)); crowd.run(2)
    return bots

def playing(bots, server):
    """Those in the round there, with the player id and name they came with."""
    states, known = slots(AGENT[server]), people(server)
    return [b for b in bots if not b.dead and states.get(b.qport) == 4 and b.map == MAP[server] and known.get(b.qport) == (10_000_000 + b.qport, b.name) and time.time() - b.last_packet < 1]

def move(bots, server):
    for b in bots: b.before = b.maps; b.longest_gap = 0; b.say_command(f"server {server}")
    took = crowd.run(10, lambda: all(b.maps > b.before and b.feed is not None for b in bots)); crowd.run(2)
    return took and round(took, 1)

def report(name, bots, server, others=(), **facts):
    crowd.run(8, lambda: len(playing(bots, server)) == len(bots))  # the game may just be starting over
    here, elsewhere = playing(bots, server), [b.name for b in bots for s in AGENT if s != server and slots(AGENT[s]).get(b.qport, 0) > 1]
    check(name, len(here) == len(bots) and not elsewhere, playing=f"{len(here)}/{len(bots)}", on_both=elsewhere, silence=round(max(b.longest_gap for b in bots), 2),
          errors=sorted({e for b in bots for e in b.errors}), dead=[b.dead for b in bots if b.dead], told=sorted({t for b in bots if b not in here for t in said(b)}), **facts)

def leave():
    for b in crowd.bots:
        for a in AGENT.values():
            try: ask(a, "release", str(b.qport))
            except OSError: pass

cases = sys.argv[1:] or ["move", "full", "chat", "restart", "over", "starting", "crash"]
try:
    if "move" in cases:
        first, second, third = everyone = join(3)
        report("three players in one game", everyone, "derriese")
        took = move([first], "nacht")
        report("one moves on in the middle of a round", [first], "nacht", took=took)
        report("the others play on", [second, third], "derriese")
        took = move([second, third], "nacht"); report("friends follow into a game under way", everyone, "nacht", took=took)
        took = move(everyone, "derriese"); report("everyone back at once", everyone, "derriese", took=took)
        for i in range(6): last = "nacht" if i % 2 == 0 else "derriese"; move(everyone, last)
        crowd.run(3)  # a game may have started over under them, and nobody is let go while loading that
        if late := [b for b in everyone if server_of(b) != last]: move(late, last)
        report("six more moves", everyone, last)
        crowd.run(20)  # so that no game starts over during this
        first.say_command("server nacht"); crowd.run(5, lambda: first.feed is None); first.longest_gap = 0
        crowd.selector.unregister(first.sock); crowd.bots.remove(first); crowd.run(9)  # a real client says nothing while loading
        crowd.add(first); crowd.run(3); report("one takes 9 seconds to load", [first], "nacht")
        leave(); crowd.bots.clear(); base += 100; time.sleep(3)
    if "full" in cases:
        there = join(4); move(there, "nacht"); extra = join(1)
        extra[0].say_command("server nacht"); extra[0].longest_gap = 0; crowd.run(4)
        report("a fifth player is told it is full and stays", extra, "derriese", refused=any(b"server is full" in c for c in extra[0].commands.values()))
        for b in there: b.longest_gap = 0
        crowd.run(2); report("the four are undisturbed", there, "nacht")
        leave(); crowd.bots.clear(); base += 100; time.sleep(3)
    if "chat" in cases:
        since = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()); [one, two] = join(2); move([two], "nacht")
        one.say_command('say "hello ; there  %s"'); two.say_command("say several plain words"); crowd.run(2)
        log = subprocess.run(["docker", "logs", "--since", since, f"{PREFIX}-proxy"], capture_output=True, text=True); chat = re.findall("EVENT PlayerChat (.*)", log.stdout + log.stderr)
        check("plugins see chat on both servers", sorted(c.split(" ", 2)[2] for c in chat) == ["hello ; there  %s", "several plain words"], chat=chat)
        check("and so do players", any(b"hello" in c for c in one.commands.values()), told=list(one.commands.values())[-3:])
        leave(); crowd.bots.clear(); base += 100; time.sleep(3)
    if "restart" in cases:
        time.sleep(20)  # a server that people left starts over, which would look like the restart's doing
        everyone = join(3); move(everyone[2:], "nacht")
        for what, commands in ("restarted", [["restart", "-t", "10"]]), ("killed", [["kill"], ["start"]]):
            for b in everyone: b.before = b.maps; b.longest_gap = 0
            job = threading.Thread(target=lambda: [subprocess.run(["docker", *c, f"{PREFIX}-proxy"], check=True, capture_output=True) for c in commands]); job.start()
            while job.is_alive(): crowd.run(.1)
            crowd.run(6); report(f"the proxy is {what}: still playing on derriese", everyone[:2], "derriese", loaded=sum(b.maps - b.before for b in everyone)); report("and on nacht", everyone[2:], "nacht")
        took = move(everyone[:1], "nacht"); report("moving works afterwards", everyone[:1], "nacht", took=took)
        leave(); crowd.bots.clear(); base += 100; time.sleep(3)
    if "over" in cases:
        # The game ends once only spectators are left, and the server then loads the map again.
        # Whoever is there when a game starts plays, and later arrivals spectate.
        time.sleep(20)  # so that it is this game that ends, not one that others left
        [first] = join(1); crowd.run(4); [second] = join(1); move([first], "nacht")
        for b in (first, second): b.before = b.maps; b.longest_gap = 0
        took = crowd.run(40, lambda: second.maps > second.before and second.feed is not None); crowd.run(3)
        check("the game ends for a spectator left alone, and a new one starts", took, after=took and round(took, 1))
        report("they are in it", [second], "derriese")
        report("the one who left is unaffected", [first], "nacht")
        leave(); crowd.bots.clear(); base += 100; time.sleep(3)
    if "starting" in cases:
        # A new game can start at any point of someone's way in: before they have any of the old one, part of it, or all.
        for late in map(int, os.environ.get("LATE_MS", "0 10 30 60 100 200 400 800").split()):
            [one] = join(1); one.surprises, one.before, one.longest_gap = 0, one.maps, 0; one.say_command("server nacht")
            crowd.run(5, lambda: slots(AGENT["nacht"]).get(one.qport, 0) > 1); crowd.run(late / 1000)
            job = threading.Thread(target=lambda: rcon(GAME["nacht"], "map_rotate")); job.start()
            crowd.run(7); job.join()
            report(f"a new game starts {late} ms after they arrive", [one], "nacht", maps=one.maps - one.before, unexpected=one.surprises)
            check("and they were told of every map", not one.surprises)
            leave(); crowd.bots.clear(); base += 100; time.sleep(1)
    if "crash" in cases:
        everyone = join(4); move(everyone, "nacht"); report("four players on nacht", everyone, "nacht")
        for b in everyone: b.before = b.maps; b.longest_gap = 0
        subprocess.run(["docker", "kill", f"{PREFIX}-nacht"], check=True, capture_output=True)
        took = crowd.run(20, lambda: all(b.maps > b.before and b.feed is not None for b in everyone)); crowd.run(3)
        told = sum(any(b"went down" in c for c in b.commands.values()) for b in everyone)
        here = [b for name in AGENT if name != "nacht" for b in playing(everyone, name)]  # all have the same game mode, so they spread out
        check("rescued when the server dies", len(here) == 4 and told == 4, rescued=len(here), told=told, back_after=took and round(took, 1), silence=round(max(b.longest_gap for b in everyone), 1),
              errors=sorted({e for b in everyone for e in b.errors}), dead=[b.dead for b in everyone if b.dead],
              seen=[(round(time.time() - b.last_packet, 1), b.map) for b in everyone if b not in here])
finally:
    leave()
    if "crash" in cases: subprocess.run(["./start-server", "nacht"], capture_output=True)
sys.exit(bool(failed))
