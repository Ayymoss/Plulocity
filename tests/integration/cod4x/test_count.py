"""What server browsers are told about both servers, by each of the questions they ask: run.py test_count"""
import re
from test_proxy import *

SLOTS = 32  # of both together


def says():
    info = query(b"getinfo x", wait=.3); status = query(b"getstatus x", wait=.3); steam = query(b"TSource Engine Query xyz", wait=.3)
    counts = steam[6:].split(b"\0", 4)[4]; assert b"xyz\0" in steam
    number = lambda text, name: int(re.search(rb"\\" + name + rb"\\(\d+)", text)[1])
    return (number(info, b"clients"), number(info, b"sv_maxclients")), (len([l for l in status.split(b"\n")[2:] if l]), number(status, b"sv_maxclients")), (counts[2] + counts[4], counts[3])


def main():
    crowd = Crowd(); check(says() == ((0, SLOTS),) * 3, f"empty: {says()}")
    for server, n in (ALPHA, 2), (BRAVO, 1):
        new = [crowd.join(f"P{len(crowd)}", server) for _ in range(n)]; check(crowd.settle(server, new), f"{n} on"); crowd.run(2.5)
        check(says() == ((len(crowd), SLOTS),) * 3, f"{len(crowd)} on both together: {says()}")
        for p in new: p.where = server
    for p in crowd: ask(p.where[1], "release", str(p.qport))
    print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
