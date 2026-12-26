"""A client says nothing while it loads a map, for 7 seconds and more. If its server crashes or closes just then, it has to be moved all the same.

Run in the stack's folder like test_proxy, but not at the same time.
"""
import socket, threading, time
import test_proxy as p
from test_proxy import ALPHA, BRAVO, MAPS, STACK, check, docker


def admin(command):
    with socket.create_connection(("127.0.0.1", p.t.O + 29851)) as s: s.sendall(command.encode() + b"\n"); return s.makefile().readline().strip()


def leave_for_bravo(crowd, silent):
    for c in crowd: c.log.clear(); crowd.type(c, "server bravo", times=1)
    crowd.freeze(silent); check(crowd.told(MAPS["bravo"])(), f"on their way to bravo, and silent for {silent} seconds")


def main():
    end = time.time() + 60
    while time.time() < end and not (up(ALPHA) and up(BRAVO)): time.sleep(1)  # the last test may have restarted one
    crowd = p.Crowd(); crowd.join("Slow0"); crowd.run(.2); crowd.join("Slow1"); check(crowd.settle(ALPHA), "both in the game on alpha"); crowd.run(4)
    leave_for_bravo(crowd, 6.5)
    for c in crowd: c.log.clear()
    docker("kill", f"{STACK}-bravo"); time.sleep(p.t.NOTICED_WITHIN)
    # Not only once they speak again: the server could be back by then, and not know them.
    check(all(p.t.me(ALPHA, c.qport) for c in crowd), "bravo dies meanwhile: alpha takes them over while they are still silent")
    crowd.run(8, crowd.told(MAPS["alpha"])); check(crowd.told(MAPS["alpha"])(), "they are told to load alpha"); check(crowd.settle(ALPHA), "and in the game there")
    docker("start", f"{STACK}-bravo"); end = time.time() + 60
    while time.time() < end and not up(BRAVO): crowd.run(1)
    crowd.run(6); crowd.playing(ALPHA) or crowd.settle(ALPHA)  # in zombies, the game may be over meanwhile

    leave_for_bravo(crowd, 4); said = []
    closing = threading.Thread(target=lambda: said.append(admin("main drain bravo"))); closing.start(); time.sleep(2)
    check(not said, "bravo closes while they load: whoever closes it is not told that it is empty")
    crowd.settle(BRAVO)  # they may be moved on as soon as they are in
    crowd.run(20, crowd.told(MAPS["alpha"]))
    for c in crowd:
        if c.states > 0 and p.t.me(ALPHA, c.qport): c.server_id = p.t.ident(ALPHA)  # they may have loaded it already
    crowd.run(1); check(crowd.playing(ALPHA) or crowd.settle(ALPHA), "once they have loaded, they are moved to alpha"); closing.join(40); check(said == ["ok"], f"and only then is it empty: {said}")
    admin("main resume bravo")

    # Engines ignore commands that come too soon after each other, by a time that is on the server's own clock. Bravo's is a minute behind.
    leave_for_bravo(crowd, 1); crowd.settle(BRAVO); crowd.run(1)
    for c in crowd: c.log.clear(); crowd.type(c, "server alpha", times=1)
    crowd.run(6, crowd.told(MAPS["alpha"])); check(crowd.told(MAPS["alpha"])(), "they can still type commands on a server that has not run for as long"); crowd.settle(ALPHA)
    for c in crowd:
        for server in (ALPHA, BRAVO): p.ask(server[1], "release", str(c.qport))
    print("PASS" if not p.failures else f"FAIL {len(p.failures)}")


def up(server):
    try: return p.ask(server[1], "status")[0]
    except (OSError, ValueError): return False


main()
