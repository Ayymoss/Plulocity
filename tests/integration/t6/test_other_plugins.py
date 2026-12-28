"""IW4MAdmin's own plugins that depend on the game, over the link: Mute and LiveRadar. Run as test_iw4madmin.py, for games that have them."""
import sys
from test_iw4madmin import *


def main():
    a, b = crowd.join("Anna", emulated=False), crowd.join("Bert", emulated=False); check(crowd.settle(ALPHA) and until(crowd, 10, lambda: on() == [["Anna", "Bert"], []]), f"two players on alpha {on()}")
    crowd.type(a, "say !owner"); crowd.run(2); crowd.type(a, f"say !setpassword {PASSWORD_HERE}"); crowd.run(3); anna = next(i for i, in database("select c.ClientId from EFClients c join EFAlias a on a.AliasId = c.CurrentAliasId where a.Name = 'Anna'")); api(f"/api/client/{anna}/login", {"password": PASSWORD_HERE})
    ids = {n: x["id"] for n, x in servers().items()}; console = lambda command: json.dumps(api("/api/console/execute", {"serverId": str(ids["alpha"]), "command": command}))
    rel = lambda p: int(t.me(ALPHA, p.qport)["rel"])
    def hears(text):  # three times, as the game has things to say as well
        crowd.run(1); before = rel(a)
        for n in range(3): crowd.type(b, f"say {text} {n}"); crowd.run(1.2)
        return rel(a) - before
    check(hears("before") >= 3, "Anna hears Bert"); r = console("!mute Bert being a test"); crowd.run(2); n = hears("while muted"); check(n < 3, f"but not once he is muted {n} {r[:200]}"); r = console("!unmute Bert it was one"); crowd.run(2); n = hears("after that"); check(n >= 3, f"and again after that {n} {r[:200]}")

    guid = tool.who("Bert")[1]["id"]
    hold = float(sys.argv[2]) if len(sys.argv) > 2 else 2  # seconds, to look at /radar
    for i in range(int(hold * 2)): written("alpha", f"LiveRadar;{guid};({100 + 40 * (i % 30)}.5, -20.25, 64);(0, 90, 0);axis;3;1;300;m4_mp;100;1;77"); crowd.run(.5)
    wrong = [l[:260] for l in log() if "ERR]" in l and "Connection lost" not in l]; check(not wrong, f"positions are understood {wrong[:3]}")
    for p in (a, b): ask(ALPHA[1], "release", str(p.qport))
    crowd.run(3); print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
