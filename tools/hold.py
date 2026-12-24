"""Keeps emulated players in the game until told to stop: hold.py PLAYERS SECONDS. Stop early by creating a file called stop-holding."""
import multiprocessing, os, sys, time
from stack import GATEWAY, O
from bot_player import Bot, Crowd, ask, blob, slots
AGENT = [("alpha", O + 28971), ("bravo", O + 28972), ("charlie", O + 28975)]; BASE = 20000; STOP = "stop-holding"
players, seconds = int(sys.argv[1]), int(sys.argv[2])

def group(index):
    crowd = Crowd(40); end = time.time() + seconds
    for i in range(index, players, 3):
        ok, text, _ = ask(AGENT[index][1], "import", payload=blob(BASE + i, 0x07, GATEWAY, name=f"Crowd{i}"))
        if not ok: print("import", i, text, flush=True); continue
        crowd.add(Bot(f"Crowd{i}", BASE + i, ("127.0.0.1", O + 28950), server_id=0x07)); crowd.run(0.25)  # arrive gradually, as people do
    while time.time() < end and not os.path.exists(STOP): crowd.run(1)

if __name__ == "__main__":
    if os.path.exists(STOP): os.remove(STOP)
    crowds = [multiprocessing.Process(target=group, args=(i,)) for i in range(3)]
    try:
        for c in crowds: c.start()
        while any(c.is_alive() for c in crowds):
            time.sleep(10); print(time.strftime("%T"), {n: sum(s == 4 for q, s in slots(a).items() if BASE <= q < BASE + players) for n, a in AGENT}, flush=True)
    finally:
        for c in crowds: c.terminate()
        for i in range(players):
            for _, a in AGENT: ask(a, "release", str(BASE + i))
        print("released", flush=True)
