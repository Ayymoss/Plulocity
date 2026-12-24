"""Many players in the game at once: test_scale.py [PLAYERS] [SECONDS] [PACKETS_PER_SECOND]

Compares the same query straight to a server and through the loaded proxy, and counts
packets lost either way, including how many are lost while everyone moves at once.
"""
import multiprocessing, re, socket, statistics, subprocess, sys, time
from stack import GATEWAY, O, PREFIX
from bot_player import Bot, Crowd, ask, blob, slots

AGENT = [("alpha", O + 28971), ("bravo", O + 28972), ("charlie", O + 28975)]; MAP = ["mp_castle", "mp_airfield", "mp_makin"]
players, seconds, rate = (int(a) for a in (sys.argv[1:] + ["90", "30", "100"][len(sys.argv) - 1:]))

class Counting(Bot):
    """Also counts gaps in what the server sends."""
    got = lost = 0; highest = None
    def message(self, seq, message):
        if self.highest is not None and seq > self.highest: self.lost += seq - self.highest - 1
        self.highest = seq; self.got += 1; super().message(seq, message)

def group(index, ready, go, results):
    """One process per server's worth, as one Python process cannot keep up with everyone."""
    crowd = Crowd(rate); mine = range(index, players, 3); base = 20000
    for i in mine:
        ok, text, _ = ask(AGENT[index][1], "import", payload=blob(base + i, 0x07, GATEWAY, name=f"Scale{i}"))
        if not ok: print("import", i, text); continue
        crowd.add(Counting(f"Scale{i}", base + i, ("127.0.0.1", O + 28950), server_id=0x07)); crowd.run(0.02)
    crowd.run(12, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(3); ready.put(1)
    while not go.is_set(): crowd.run(0.1)
    def measure(what, time_, act=None):
        for b in crowd.bots: b.got = b.lost = 0; b.longest_gap = 0; b.first = b.sequence
        before = {}
        if act: act()
        begin = time.time(); crowd.run(time_); took = time.time() - begin
        results.put((what, len(crowd.bots), sum(b.got for b in crowd.bots), sum(b.lost for b in crowd.bots), max(b.longest_gap for b in crowd.bots), sum(b.sequence - b.first for b in crowd.bots) / took, sum(bool(b.dead) for b in crowd.bots)))
    measure("playing", seconds)
    # Rotate a third at a time: every slot may be taken, and nobody can move into a full server.
    movers = crowd.bots[:len(crowd.bots) // 3]
    for b in movers: b.before = b.maps
    measure("switching", 9, lambda: [b.say_command("server " + AGENT[(index + 1) % 3][0]) for b in movers])
    results.put(("moved", len(movers), sum(b.maps > b.before and b.map == MAP[(index + 1) % 3] for b in movers), sum(any(b"full" in c for c in b.commands.values()) for b in movers), 0, 0, 0))
    ready.put(2)
    while go.is_set(): crowd.run(0.1)

def ours(): return [s for _, a in AGENT for q, s in slots(a).items() if 20000 <= q < 20000 + players]

def latency(port, count=200):
    times = []; missed = 0
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.settimeout(0.5); s.connect(("127.0.0.1", port))
        for _ in range(count):
            t = time.perf_counter(); s.send(b"\xff" * 4 + b"pingreq")
            try: s.recv(100); times.append((time.perf_counter() - t) * 1000)
            except TimeoutError: missed += 1
            time.sleep(0.005)
    return statistics.median(times), sorted(times)[int(len(times) * .99)], missed

if __name__ == "__main__":
    ready, results, go = multiprocessing.Queue(), multiprocessing.Queue(), multiprocessing.Event()
    crowds = [multiprocessing.Process(target=group, args=(i, ready, go, results)) for i in range(3)]
    try:
        for c in crowds: c.start()
        for _ in crowds: ready.get(timeout=60)
        states = ours(); print("in the game:", states.count(4), "of", players)
        go.set(); time.sleep(3)
        direct, proxied = latency(O + 28961), latency(O + 28950)
        print("reply time   direct: median %.2f ms, slowest 1%% %.2f ms, %d missed | through proxy: median %.2f ms, slowest 1%% %.2f ms, %d missed" % (*direct, *proxied))
        print(subprocess.run(["docker", "stats", "--no-stream", "--format", "{{.Name}} cpu {{.CPUPerc}} memory {{.MemUsage}}", *[f"{PREFIX}-{n}" for n in ("proxy", "alpha", "bravo", "charlie")]], capture_output=True, text=True).stdout.strip())
        rows = [results.get(timeout=seconds + 60) for _ in range(9)]; total = {}
        for what in ("playing", "switching"):
            r = [x for x in rows if x[0] == what]; got, lost = sum(x[2] for x in r), sum(x[3] for x in r); total[what] = lost / (got + lost)
            print(f"{what}: {sum(x[1] for x in r)} players sending {sum(x[5] for x in r):.0f} packets/s, received {got}, lost {lost} ({total[what]:.3%}), longest silence {max(x[4] for x in r):.2f}s, dropped {sum(x[6] for x in r)}")
        m = [x for x in rows if x[0] == "moved"]; want, moved, full = (sum(x[i] for x in m) for i in (1, 2, 3)); print(f"moved: {moved} of {want}, {full} told the server was full")
        for _ in crowds: ready.get(timeout=30)
        states = ours()
        ok = states.count(4) == players and total["playing"] < 0.001 and moved + full == want and not any(x[6] for x in rows) and proxied[0] - direct[0] < 2
        print("PASS" if ok else "FAIL", f"{states.count(4)} still in the game")
    finally:
        go.clear() if go.is_set() else None
        time.sleep(0.5)
        for c in crowds: c.terminate()
        for i in range(players):
            for _, a in AGENT: ask(a, "release", str(20000 + i))
