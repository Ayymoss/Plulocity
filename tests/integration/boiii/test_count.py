"""What server browsers are told about both servers: run.py test_count"""
import re
from test_proxy import *


def number(server, name): return int(re.search(rb"\\" + name + rb"\\(\d+)", query(b"getinfo x", server, .3))[1])


def main():
    slots = sum(number(t.game_address(s), b"sv_maxclients") for s in (ALPHA, BRAVO)); crowd = Crowd()
    says = lambda: (number(PROXY, b"clients"), number(PROXY, b"bots"), number(PROXY, b"sv_maxclients")); check(says() == (0, 0, slots), f"empty: {says()}")
    for server, n in (BRAVO, 1), (ALPHA, 2):
        new = [crowd.join(f"P{len(crowd)}", server) for _ in range(n)]; check(crowd.settle(server, new), f"{n} on"); crowd.run(2.5)
        check(says() == (len(crowd), 0, slots), f"{len(crowd)} on both together: {says()}")
        for p in new: p.where = server
    for p in crowd: ask(p.where[1], "release", str(p.qport))
    print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
