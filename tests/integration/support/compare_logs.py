"""Whether what an agent sends of its server's log is what the game writes into its file, to the byte: compare_logs.py SECONDS [COMMAND ...]

Runs on a test stack, on all of its servers at once, while the command makes something happen on them. Also cuts the connection now and then.
For other games' stacks, LOGS says which servers: name=address:port=file, with commas in between.
"""
import glob, os, random, socket, subprocess, sys, threading, time
from collections import Counter
SECRET = os.environ["PLULOCITY_SECRET"]
if "LOGS" in os.environ: SERVERS = {n: ((a.split(":")[0], int(a.split(":")[1])), f) for n, a, f in (one.split("=") for one in os.environ["LOGS"].split(","))}
else:
    from stack import AGENT, NAMES
    SERVERS = {n: (("127.0.0.1", AGENT[n]), next(f for f in glob.glob(f"{n}/runtime/plutonium/storage/t4/main/games_*.log") if not os.path.islink(f))) for n in NAMES}


class Follower(threading.Thread):
    def __init__(self, name, port, cut):
        super().__init__(daemon=True); self.name, self.port, self.cut, self.next, self.data, self.missed, self.cuts, self.late = name, port, cut, "-", b"", 0, 0, []; self.over = False; self.start()

    def run(self):
        while not self.over:
            try:
                with socket.create_connection(self.port, 2) as s:
                    s.settimeout(8); s.sendall(f"{SECRET} follow {self.next} 0\n".encode()); f = s.makefile("rb"); head = f.readline()
                    if not head.startswith(b"ok "): print(self.name, "refused:", head); time.sleep(1); continue
                    until = time.time() + (random.uniform(2, 6) if self.cut else 1e9)
                    while not self.over and time.time() < until:
                        next, missed, size = f.readline().decode().split(); text = f.read(int(size))
                        if len(text) < int(size): break
                        self.next, self.data, self.missed = next, self.data + text, self.missed + int(missed)
                self.cuts += 1; time.sleep(random.uniform(0, 1))
            except (OSError, ValueError): time.sleep(.2)


def main():
    servers = {}
    for name, (address, file) in SERVERS.items():
        steady, cut = Follower(name, address, False), Follower(name + " with cuts", address, True)
        end = time.time() + 5
        while "-" in (steady.next, cut.next) and time.time() < end: time.sleep(.01)
        servers[name] = file, os.path.getsize(file), steady, cut
    began = time.time()
    if sys.argv[2:]: r = subprocess.run(sys.argv[2:], capture_output=True, text=True); print(*r.stdout.splitlines()[-3:], sep="\n")
    time.sleep(max(0, float(sys.argv[1]) - (time.time() - began))); time.sleep(3); bad = 0
    for name, (file, start, steady, cut) in servers.items():
        with open(file, "rb") as f: f.seek(start); real = f.read().replace(b"\r\n", b"\n")  # Windows makes these in files
        kinds = Counter(l.split(b";")[0].split()[-1][:14].decode("latin-1") if b";" in l else l.split()[1][:14].decode("latin-1") for l in real.splitlines() if len(l.split()) > 1)
        for who in (steady, cut):
            # those who begin while a line is being written may have one more or less at the start
            if who.data != real and who.data.endswith(real) and who.data[:-len(real) or None].count(b"\n") == 1: who.data = real  # written between the connection and the look at the file
            same = who.data == real; tail = min(len(who.data), len(real)); at = next((i for i in range(tail) if who.data[i] != real[i]), tail)
            bad += not same or who.missed; print("PASS" if same and not who.missed else "FAIL", f"{who.name}: {real.count(b'\n')} lines, {len(real)} bytes, {who.cuts} cuts, {who.missed} missed", "" if same else f"\n  differs at {at} of {len(real)} (sent {len(who.data)}):\n  file {real[max(0, at-60):at+80]!r}\n  sent {who.data[max(0, at-60):at+80]!r}")
        print("    ", dict(kinds.most_common(10)))
        steady.over = cut.over = True
    raise SystemExit(bool(bad))


if __name__ == "__main__": main()
