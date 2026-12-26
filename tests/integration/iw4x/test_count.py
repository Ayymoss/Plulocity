"""What server browsers are told, with more people on than IW4x's takes for one server: run.py test_count

The game itself leaves out who is loading or has no team.
"""
import re
from test_proxy import *

SLOTS = 18  # of each server, and the most the game's browser takes


def says(question):
    text = query(question + b" x", wait=.3).decode("latin-1"); slots = int(re.search(r"\\sv_maxclients\\(\d+)", text)[1])
    return (int(re.search(r"\\clients\\(\d+)", text)[1]) if question == b"getinfo" else len([l for l in text.split("\n")[2:] if l])), slots


def real(): return sum(len([l for l in query(b"getstatus x", t.game_address(s), .02).split(b"\n")[2:] if l]) for s in (ALPHA, BRAVO))


def main():
    for server in ALPHA, BRAVO: rcon(t.game_address(server), "set probe_teams 1")
    crowd = Crowd(); check(says(b"getinfo") == says(b"getstatus") == (0, SLOTS), f"empty: {says(b'getinfo')}")
    # Each step adds to who is on alpha and on bravo.
    for alpha, bravo, listed, what in (1, 2, 3, "those on both servers count"), (9, 8, 17, "as full as shows"), (15, 14, 17, "more than it shows, but not full, so that people can still join"), (18, 18, 18, "full"):
        for server, wanted in (ALPHA, alpha), (BRAVO, bravo):
            new = [crowd.join(f"P{len(crowd)}", server) for _ in range(wanted - sum(p.where is server for p in crowd if hasattr(p, "where")))]
            for p in new: p.where = server
            check(crowd.settle(server, new), f"{len(new)} more on")
        crowd.run(8, lambda: real() == alpha + bravo); crowd.run(1.5)
        check(real() == alpha + bravo and says(b"getinfo") == says(b"getstatus") == (listed, SLOTS), f"{what}: {real()} of {alpha + bravo} on, says {says(b'getinfo')} and {says(b'getstatus')}")
    for p in crowd: ask(p.where[1], "release", str(p.qport))
    time.sleep(3.5); check(says(b"getinfo")[0] == 0, "empty again")
    for server in ALPHA, BRAVO: rcon(t.game_address(server), "set probe_teams 0")
    print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
