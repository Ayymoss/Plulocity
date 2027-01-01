"""The server that is logged in, which a network's default server is: it reports the whole network, and people play on it.

Starts plut5t-online without a valid key and takes away its way out before giving it any players, so nothing
made up can reach Plutonium. Run in ~/call-of-duty/plulocity/stacks/t5test like test_proxy, but not at the same time.
"""
import glob, os, socket, subprocess, time
from fake_player import ask
import player as t
from place import ALPHA, GATEWAY

AGENT, NAME, ADDRESS, failures = 29773, "plut5t-online", "172.16.248.100", []
ONLINE = AGENT, AGENT; t.GATEWAY = GATEWAY


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what)
def sh(*command, **options): return subprocess.run(command, capture_output=True, text=True, **options)


def main():
    sh("docker", "compose", "--env-file", ".env", "--profile", "online", "up", "-d", "--force-recreate", "online", env={**os.environ, "LISTING_DEBUG_FILE": "heartbeat.txt", "PLUTONIUM_T5_MP": "plulocity-placeholder"})
    pid = sh("docker", "inspect", "-f", "{{.State.Pid}}", NAME).stdout.strip(); inside = ["sudo", "nsenter", "-t", pid, "-n"]
    try:
        # Without a key it is never sent the file its first map waits for. The copy on disk does.
        wad = next(iter(glob.glob("online/runtime/plutonium/storage/demonware/18301/pub/online_tu14_mp_english.wad")), None); end = time.time() + 60
        while time.time() < end and not ask_quietly("status"):
            if wad and time.time() > end - 50: give_file(pid, wad)
            time.sleep(1)
        check(ask_quietly("status"), "the server is up")
        sh(*inside, "ip", "route", "del", "default"); check("default" not in sh(*inside, "ip", "route").stdout and sh(*inside, "ping", "-c1", "-W1", "1.1.1.1").returncode != 0, "it has no way out")
        if failures: return
        sh("docker", "exec", NAME, "find", "/home/plutainer/app", "-name", "heartbeat.txt", "-delete")  # the last run's
        print(ask(AGENT, "listing", "18", b"\n\n")[1])
        names = {101: ("Someone", 20), 102: ("A name longer than fifteen", 35), 103: ("^1Colour", 50)}
        listing = "A map of our own\nOur mode\n" + "".join(f"{i} {ping} {name}\n" for i, (name, ping) in names.items()); path = None; end = time.time() + 75; text = reports = ""
        while time.time() < end and (not all(w in text for w in (*(f"id = {i}" for i in names), "map = ", "gametype = ")) or "reported 0 " in reports):
            ok, reports, _ = ask(AGENT, "listing", "18", listing.encode("latin-1")); time.sleep(3)
            path = path or sh("docker", "exec", NAME, "find", "/home/plutainer/app", "-name", "heartbeat.txt").stdout.strip().split("\n")[0]
            text = sh("docker", "exec", NAME, "cat", path).stdout if path else ""
        print("  ", reports); print("  ", sorted(set(text.split("\n")))[:24])
        check(ok and "reported 0 " not in reports and "maxplayers = 18" in text, "it reports the network's slots")
        check(all(f"id = {i}" in text and f"ping = {p}" in text and f'username = "{n}"' in text for i, (n, p) in names.items()), "and the players it was given, long names included")
        people = [l for l in text.split("\n") if l.startswith("username = ")]; check(set(people) == {f'username = "{n}"' for n, _ in names.values()}, f"nobody else {sorted(set(people))}")
        check('map = "A map of our own"' in text and 'gametype = "Our mode"' in text, "and the map and mode")
        check("democlient" not in text, "and not the one that records matches"); play()
    finally: sh("docker", "rm", "-f", NAME)


def goes(p, address, port, server):
    """Has a player go on at another address, and says if they get into the game there."""
    p.sock.close(); p.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); p.sock.connect((address, port)); p.sock.setblocking(False)
    before = p.states; p.run(12, lambda: p.states > before); p.server_id = t.ident(server); m = t.me(server, p.qport); p.reliable = int(m["rel"]) if m else 0
    p.run(1); p.server_id ^= 8; p.run(.5); p.server_id ^= 8; p.run(2); m = t.me(server, p.qport); return p.states > before and bool(m) and m["state"] == t.ACTIVE


def play():
    """The way in that the agent has for the proxy. Emulated, and the server still has no way out."""
    q = 21234; check(ask(AGENT, "import", payload=t.blob(q, 7, "Sidney"))[0], "a player is taken in"); p = t.Player(q, AGENT, 7); check(goes(p, ADDRESS, AGENT, ONLINE), "and plays on it, through the agent's own way in")
    heard = p.packets; p.run(3); check(p.packets - heard > 40, f"and hears from it all the time ({p.packets - heard} packets in 3 s)")
    for source, server, address, port, what in (ONLINE, ALPHA, "127.0.0.1", ALPHA[0], "from there to a server with -lan"), (ALPHA, ONLINE, ADDRESS, AGENT, "and back"):
        ok, _, took = ask(source[1], "export", str(q)); check(ok and ask(server[1], "import", payload=took)[0], what); ask(source[1], "release", str(q)); check(goes(p, address, port, server), "  in the game")
    ask(AGENT, "release", str(q))


def ask_quietly(command):
    try: return ask(AGENT, command)[0]
    except OSError: return False


def give_file(pid, wad):
    ns = os.readlink(f"/proc/{pid}/ns/pid") if os.access(f"/proc/{pid}/ns/pid", os.R_OK) else sh("sudo", "readlink", f"/proc/{pid}/ns/pid").stdout.strip()
    code = """import glob, os, sys
data = open(sys.argv[2], 'rb').read()
for p in glob.glob('/proc/[0-9]*'):
    try:
        if os.readlink(p + '/ns/pid') != sys.argv[1]: continue
        m = open(p + '/mem', 'r+b', buffering=0); m.seek(0xA2BBA4)
        if m.read(9) != b'Early out': continue
        m.seek(0x43A7CD8)
        if m.read(1) == b'\\0': m.seek(0x4397BD8); m.write(data[:0x10000]); m.seek(0x43A7CD8); m.write(b'\\1')
    except OSError: pass
"""
    sh("sudo", "python3", "-c", code, ns, wad)


main()
print("PASS" if not failures else f"FAIL {len(failures)}")
