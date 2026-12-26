"""Several Black Ops players at once: moving together, a full server, a game ending, and a server dying. Run like test_proxy.

Kills the second server, and starts it again afterwards.
"""
import random, subprocess, sys, time
from fake_player import ask
import player as t
from place import *
from test_proxy import ListedServer, check, drive, failures, gone, join, say, settle

numbers = {}


def move(crowd, name):
    for p in crowd: p.log.clear(); numbers[p.qport] = numbers.get(p.qport, 0) + 1; say(p, numbers[p.qport], f"server {name}")


def people(server):
    """id -> (player id, name), as the server knows them. Nobody if it is down."""
    try: lines = ask(server[1], "roster")[2].decode("latin-1").splitlines()
    except OSError: return {}
    return {int(f[2]): (int(f[0]), f[7]) for f in (l.split(" ", 7) for l in lines)}


def there(crowd, server):
    """Playing on that server and no other, as who they were."""
    known, other = people(server), people(BRAVO if server is ALPHA else ALPHA)
    return all(known.get(p.qport) == (10_000_000 + p.qport, p.name) and p.qport not in other and (m := t.me(server, p.qport)) and m["state"] == t.ACTIVE for p in crowd)


def arrive(crowd, server):
    """In zombies, a server that people left starts its game over 20 seconds later, which newcomers then see."""
    return any(settle(crowd, server) and there(crowd, server) for _ in range(3 if t.ZOMBIES else 1))


def silence(crowd, seconds, until=lambda: False):
    """Runs, and says how long anyone went without hearing anything."""
    worst, heard, end = 0, {p: (p.packets, time.time()) for p in crowd}, time.time() + seconds
    while time.time() < end and not until():
        drive(crowd, .05)
        for p in crowd:
            if p.packets != heard[p][0]: heard[p] = p.packets, time.time()
            worst = max(worst, time.time() - heard[p][1])
    return worst


def main():
    ListedServer(); time.sleep(2.5); q = random.randrange(1000, 30000); crowd = []
    try:
        join(crowd, ALPHA, [f"Survivor{i}" for i in range(4)], q); check(arrive(crowd, ALPHA), f"four players on {FIRST}")
        move(crowd[:1], SECOND); check(settle(crowd[:1], BRAVO) and there(crowd[:1], BRAVO), "one moves on"); drive(crowd, 1); check(there(crowd[1:], ALPHA), "the others play on")
        move(crowd[1:], SECOND); check(settle(crowd[1:], BRAVO), "the rest follow at once"); drive(crowd, 1); check(there(crowd, BRAVO), "all four are there, as who they were")

        if t.ZOMBIES:
            extra = join([], ALPHA, ["Fifth"], q + 10); check(settle(extra, ALPHA), "a fifth player starts elsewhere"); move(extra, SECOND); drive(crowd + extra, 3)
            check(there(extra, ALPHA) and not any(b"loadingnewmap" in x for x in extra[0].log), "a full server turns them away, and they stay"); check(there(crowd, BRAVO), "the four are undisturbed"); gone(extra[0])

        for p in crowd: p.log.clear()
        began = time.time(); subprocess.run(["docker", "kill", f"{PREFIX}-{SECOND}"], check=True, capture_output=True)
        quiet = silence(crowd, 20, lambda: all(any(b"loadingnewmap" in x for x in p.log) for p in crowd)); took = time.time() - began
        check(arrive(crowd, ALPHA), f"{SECOND} dies and everyone goes on on {FIRST}, as who they were: sent on after {took:.1f}s, silent for {quiet:.1f}s")

        if t.ZOMBIES:
            # Whoever is there when a game starts plays, and later arrivals spectate. It ends once only they are left.
            for p in crowd: gone(p)
            crowd.clear(); time.sleep(26); [first] = join(crowd, ALPHA, ["First"], q + 20); arrive(crowd, ALPHA); drive(crowd, 3)
            join(crowd, ALPHA, ["Second"], q + 21); second = crowd[1]; first.seen = 0; arrive(crowd, ALPHA); gone(first); crowd.remove(first)
            began = time.time(); drive(crowd, 40, lambda: second.states > second.seen); check(second.states > second.seen, f"the game ends for a spectator left alone, and a new one starts after {time.time() - began:.0f}s")
            check(arrive(crowd, ALPHA), "and they are in it")
    finally:
        for p in crowd: gone(p)
        subprocess.run(["./start-server", SECOND], capture_output=True)
    print("PASS" if not failures else f"FAIL {len(failures)}"); sys.exit(bool(failures))


main()
