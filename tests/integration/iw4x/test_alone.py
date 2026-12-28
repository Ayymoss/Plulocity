"""A server on its own behind the proxy: it speaks for itself, and takes its players back in after a crash: run.py test_alone"""
import json, re, socket, subprocess, time
from test_proxy import *

FILE = "config/networks/main/network.json"; original = open(FILE).read()


def write(text): subprocess.run(["sudo", "tee", FILE], input=text.encode(), stdout=subprocess.DEVNULL, check=True)
def control(line):
    with socket.create_connection(("127.0.0.1", PROXY[1] + 1), 20) as s: s.sendall(line.encode() + b"\n"); s.shutdown(socket.SHUT_WR); return s.makefile().read().strip()


def main():
    network = json.loads(original); network["servers"] = {"alpha": network["servers"]["alpha"]}; del network["default"], network["name"]; write(json.dumps(network)); crowd = Crowd()
    try:
        end = time.time() + 60
        while time.time() < end and "alpha: agent" in control("main status"): time.sleep(1)  # as after a test that restarted it
        check(control("main restart") == "ok", "the network has one server now, without a default or a name"); time.sleep(2.5)
        text = lambda where: re.sub(rb"\\(challenge|checksum)\\[^\\]*", b"", query(b"getinfo x", where, .3)); own, through = text(t.game_address(ALPHA)), text(PROXY); check(own and own == through, "browsers get the server's own answer" + ("" if own == through else f"\n{own}\n{through}"))
        [crowd.join(f"Tool{i}") for i in range(2)]; check(crowd.settle(ALPHA), "two are on"); crowd.run(4)
        docker("restart", "-t", "10", f"{STACK}-proxy"); crowd.run(6); check(crowd.playing(ALPHA), "they stay on when the proxy restarts"); crowd.run(4)
        for p in crowd: p.log.clear(); p.seen = p.states
        docker("kill", f"{STACK}-alpha"); began = time.time(); crowd.run(2); docker("start", f"{STACK}-alpha")
        crowd.run(60, crowd.told(MAPS["alpha"])); took = time.time() - began; check(crowd.told(MAPS["alpha"])(), f"it crashes and starts again: told to load its map after {took:.0f} s")
        check(crowd.settle(ALPHA), "and in the game there"); crowd.run(8); check(crowd.playing(ALPHA) and all(sum(b"loadingnewmap" in l for l in p.log) == 1 for p in crowd), "once"); check(not any(b"disconnect" in l for p in crowd for l in p.log), "and never told to leave")
    finally:
        write(original); control("main restart")
        for p in crowd:
            try: ask(ALPHA[1], "release", str(p.qport))
            except (OSError, ValueError): pass
    print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
