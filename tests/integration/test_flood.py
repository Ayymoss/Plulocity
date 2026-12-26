"""Floods the proxy from addresses it does not know, and checks that players stay and new ones still get in: test_flood.py SOURCE_IP queries|logins|address|repeated"""
from stack import AGENT, FIRST, PROXY
import multiprocessing, random, socket, sys, time
from bot_player import Bot, Crowd, ask, blob, slots

OOB = b"\xff" * 4
A, PORT = AGENT[FIRST], PROXY[1]
base = random.randrange(1000, 30000); crowd = Crowd(); failures = 0


def check(name, ok, detail=""):
    global failures
    failures += not ok; print("PASS" if ok else "FAIL", name, detail, flush=True)


def flood(packets, addresses, seconds, sent, times=1):
    """Each packet from a port of its own. Every 127.x.y.z is this machine, so nothing is forged and nothing leaves it."""
    end = time.time() + seconds; n = 0
    while time.time() < end:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.bind((f"127.{random.randrange(1, 250)}.{random.randrange(256)}.{random.randrange(1, 255)}" if addresses == "many" else "127.9.9.9", 0))
            for _ in range(times): s.sendto(random.choice(packets), ("127.0.0.1", PORT))
        n += times
        if n % 10 == 0: time.sleep(0.001)
    sent.value += n


class Newcomer:
    """Asks what someone about to join asks, with a pause as long as a distant connection's between the steps."""
    def __init__(self, n):
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); self.sock.bind((f"127.200.0.{n}", 0)); self.sock.connect(("127.0.0.1", PORT)); self.sock.settimeout(1)

    def ask(self, text, answer, tries=3):
        for _ in range(tries):
            self.sock.send(OOB + text)
            try:
                while not (reply := self.sock.recv(65535))[4:].lower().startswith(answer): pass
                return reply
            except TimeoutError: pass

    def log_in(self): return self.ask(b"getchallenge 0", b"error", 5)  # what a server says to anything but the real game


def during(name, packets, addresses, seconds=9, times=1):
    sent = multiprocessing.Value("i", 0); attack = multiprocessing.Process(target=flood, args=(packets, addresses, seconds, sent, times))
    for b in crowd.bots: b.longest_gap = 0
    attack.start(); crowd.run(3)
    results = multiprocessing.Queue(); joiner = multiprocessing.Process(target=newcomers, args=(results,)); joiner.start()
    crowd.run(seconds - 3); crowd.run(40, lambda: not joiner.is_alive()); attack.join()
    info, first, kept = results.get(timeout=1); crowd.run(1)
    on = slots(A); playing = [b for b in crowd.bots if on.get(b.qport) == 4 and not b.dead]
    rate = f"{sent.value // seconds}/s"
    check(f"{name}: players play on", len(playing) == len(crowd.bots) and max(b.longest_gap for b in crowd.bots) < 1, f"{len(playing)}/{len(crowd.bots)}, silent for {max(b.longest_gap for b in crowd.bots):.2f}s, {rate}")
    check(f"{name}: server browsers get an answer", info == 4, f"{info}/4")
    # Whoever asks twice from every forged address looks just like many people arriving. The servers are spared then, not the newcomers.
    if times > 1: print("INFO", f"{name}: new players who got in", f"{first}/4"); return
    check(f"{name}: new players can log in", first == 4, f"{first}/4")
    check(f"{name}: and keep the same server connection while they do", kept == 4, f"{kept}/4")


def session(newcomer):
    """The proxy's number for their connection to a server. A server would not know them under a new one."""
    try:
        with socket.create_connection(("127.0.0.1", PORT + 1), 3) as s:
            s.sendall(b"main sessions\n"); s.shutdown(socket.SHUT_WR); listed = b"".join(iter(lambda: s.recv(65535), b"")).decode()
    except OSError: return None
    return next((line.split()[0] for line in listed.splitlines() if "{}:{} ".format(*newcomer.sock.getsockname()) in line), None)


def newcomers(results):
    info = first = kept = 0
    for n in range(1, 5):
        info += Newcomer(n + 20).ask(b"getinfo abc", b"inforesponse", 2) is not None
        one = Newcomer(n); ok = one.log_in(); first += ok is not None; known = {session(one)}
        for _ in range(3): time.sleep(0.15); ok = ok and one.log_in(); known.add(session(one))
        kept += ok is not None and len(known) == 1 and None not in known
    results.put((info, first, kept))


def main():
    for i in range(6):
        ok, text, _ = ask(A, "import", payload=blob(base + i, 7, sys.argv[1], name=f"Bot{i}"))
        if not ok: sys.exit(f"import: {text}")
        crowd.add(Bot(f"Bot{i}", base + i, PROXY, server_id=7)); crowd.run(0.02)
    crowd.run(8, lambda: all(b.feed is not None for b in crowd.bots)); crowd.run(1)
    try:
        info = Newcomer(9).ask(b"getinfo abc", b"inforesponse")
        check("a query's own text comes back with the answer", info is not None and b"\\challenge\\abc" in info, info and info[:60])
        during("no flood", [b""], "one"); crowd.run(3)
        login = [OOB + b"getchallenge 0"]
        match sys.argv[2]:
            case "queries": during("queries from everywhere", [OOB + b"getinfo x", OOB + b"getstatus x"], "many")
            case "logins": during("logins from everywhere", login, "many")
            case "address": during("logins from one address", login, "one")
            case "repeated": during("logins from everywhere, each twice", login, "many", times=2)
    finally:
        for b in crowd.bots: ask(A, "release", b.qport)
    print("PASS" if not failures else f"FAIL {failures}"); sys.exit(failures > 0)


if __name__ == "__main__": main()
