"""What the listed server puts into its server list request, read back from its memory.

Starts alpha of either stack (ZOMBIES=1 for zombies) without a valid key and takes away its way out before giving it any players, so nothing
made up can reach Plutonium. Run in the stack's folder like test_proxy, but not at the same time.
"""
import os, subprocess, time
from fake_player import ask

ZOMBIES = os.environ.get("ZOMBIES") == "1"; AGENT, NAME, failures = 29871 + 200 * ZOMBIES, "plut6zm-alpha" if ZOMBIES else "plut6-alpha", []


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what)
def sh(*command, **options): return subprocess.run(command, capture_output=True, text=True, **options)


def main():
    sh("docker", "compose", "--env-file", ".env", "up", "-d", "--force-recreate", "alpha", env={**os.environ, "LISTING": "1", "LISTING_DEBUG_FILE": "heartbeat.txt"})
    pid = sh("docker", "inspect", "-f", "{{.State.Pid}}", NAME).stdout.strip(); inside = ["sudo", "nsenter", "-t", pid, "-n"]
    try:
        end = time.time() + 90
        while time.time() < end and not ask_quietly("status"): time.sleep(1)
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


main()
print("PASS" if not failures else f"FAIL {len(failures)}")
