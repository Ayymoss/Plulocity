"""What the listed server puts into its server list request, read back from its memory.

Starts plut5t-online without a valid key and takes away its way out before giving it any players, so nothing
made up can reach Plutonium. Run in ~/plulocity/t5test like test_proxy, but not at the same time.
"""
import glob, os, subprocess, time
from fake_player import ask

AGENT, NAME, failures = 29773, "plut5t-online", []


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
        print(ask(AGENT, "listing", "18", b"\n\n")[1])
        names = {101: ("Someone", 20), 102: ("A name longer than fifteen", 35), 103: ("^1Colour", 50)}
        listing = "\n\n" + "".join(f"{i} {ping} {name}\n" for i, (name, ping) in names.items()); path = None; end = time.time() + 75; text = ""
        while time.time() < end and not all(str(i) in text for i in names):
            ok, reports, _ = ask(AGENT, "listing", "18", listing.encode("latin-1")); time.sleep(3)
            path = path or sh("docker", "exec", NAME, "find", "/home/plutainer/app", "-name", "heartbeat.txt").stdout.strip().split("\n")[0]
            text = sh("docker", "exec", NAME, "cat", path).stdout if path else ""
        print("  ", reports); print("  ", sorted(set(text.split("\n")))[:24])
        check(ok and "maxplayers = 18" in text, "it reports the network's slots")
        check(all(f"id = {i}" in text and f"ping = {p}" in text and f'username = "{n}"' in text for i, (n, p) in names.items()), "and the players it was given, long names included")
        check("democlient" not in text, "and not the one that records matches")
    finally: sh("docker", "rm", "-f", NAME)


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
