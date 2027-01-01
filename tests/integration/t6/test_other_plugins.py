"""IW4MAdmin's own plugins that depend on the game, over the link: Mute and LiveRadar. Run as test_iw4madmin.py, for games that have them."""
import sys
from test_iw4madmin import *


def main():
    a, b = crowd.join("Anna", emulated=False), crowd.join("Bert", emulated=False); check(crowd.settle(ALPHA) and until(crowd, 10, lambda: on() == [["Anna", "Bert"], []]), f"two players on alpha {on()}")
    anna = make_owner(f"{STACK}-iw4m", "Anna", PASSWORD_HERE); until(crowd, 60, lambda: on() == [["Anna", "Bert"], []]); crowd.run(3); api(f"/api/client/{anna}/login", {"password": PASSWORD_HERE})
    ids = {n: x["id"] for n, x in servers().items()}; console = lambda command: json.dumps(api("/api/console/execute", {"serverId": str(ids["alpha"]), "command": command}))
    def hears(text):
        """How many of three lines of Bert's reach Anna: by what she reads, or for players who cannot, by the last commands in a copy of her."""
        def has(line): return any(line in (c if isinstance(c, bytes) else str(c).encode("latin-1", "replace")) for c in a.commands.values()) if getattr(a, "commands", None) else line in (ask(ALPHA[1], "export", str(a.qport))[2] or b"")
        heard = 0
        for n in range(3): crowd.type(b, f"say {text} {n}", 1); came = until(crowd, 2, lambda: has(f"{text} {n}".encode())); crowd.run(0 if not came else .8); heard += came
        return heard
    n = hears("before"); check(n == 3, f"Anna hears Bert {n}"); r = console("!mute Bert being a test"); crowd.run(2); n = hears("while muted"); check(n == 0, f"but not once he is muted {n} {r[:200]}"); r = console("!unmute Bert it was one"); crowd.run(2); n = hears("after that"); check(n == 3, f"and again after that {n} {r[:200]}")

    guid = tool.who("Bert")[1]["id"]
    hold = float(sys.argv[2]) if len(sys.argv) > 2 else 2  # seconds, to look at /radar
    for i in range(int(hold * 2)): written("alpha", f"LiveRadar;{guid};({100 + 40 * (i % 30)}.5, -20.25, 64);(0, 90, 0);axis;3;1;300;m4_mp;100;1;77"); crowd.run(.5)
    wrong = [l[:260] for l in log() if "ERR]" in l and "Connection lost" not in l]; check(not wrong, f"positions are understood {wrong[:3]}")
    for p in (a, b): ask(ALPHA[1], "release", str(p.qport))
    crowd.run(3); print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
