"""Who may use the control port: test_control.py [FOLDER_OF_THE_PROXY]. Simulated, so it runs anywhere with .NET."""
import os, shutil, socket, stat, subprocess, sys, time
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, os.path.join(HERE, "support"))
import control_port
from simulation import *

P = 33480; proxy = Proxy(sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy", P); path = proxy.path("state/control-token"); tokens = []
def say(text): return control_port.say(P, text)
def refused(said): return said.startswith("not let in") and said.count("\n") == 1 and "demo" not in said and "plulocity://" not in said
def connect(): return socket.create_connection(("127.0.0.1", P), 10)
def ends(s):
    """What is said until they hang up, and how long that takes."""
    began, said = time.time(), b""
    while part := s.recv(65536): said += part
    return said.decode(), time.time() - began
def run(script, *arguments, **environment): r = subprocess.run([bash, script, *arguments], capture_output=True, text=True, env={**os.environ, **environment}); return r.returncode, r.stdout + r.stderr


try:
    os.makedirs(os.path.dirname(path))
    for left in (path, path + ".new"): open(left, "w").close()  # as left behind by somebody, for everyone to read
    if os.name != "nt": [os.chmod(left, 0o666) for left in (path, path + ".new")]
    proxy.network("demo", P + 1, {"a": Server(P + 10, 1)}, tools=f"127.0.0.1:{P + 2}"); proxy.start(); check("demo" in proxy.control("networks"), "with the token, commands are taken")
    token = control_port.token(proxy.config); tokens.append(token.strip()); check(re.fullmatch(r"[0-9a-f]{64}\n", token), "the token is a line of 64 digits"); check(not os.path.exists(path + ".new"), "and nothing of it is left elsewhere")
    if os.name == "nt":
        rights = subprocess.run(["icacls", path], capture_output=True, text=True).stdout; who = subprocess.run(["whoami"], capture_output=True, text=True).stdout.strip().lower()
        check(rights.count(":(") == 1 and who + ":(f)" in rights.lower(), "only this user has any rights to the file")
    else: check(stat.S_IMODE(os.stat(path).st_mode) == 0o600 and os.stat(path).st_uid == os.getuid(), "only this user can read the file")

    check("plulocity://" in say(token + "demo tools\n") and say(token.strip() + "\r\nnetworks\r\n").startswith("demo "), "also with line ends as on Windows")
    said = say(token + "networks\ndemo servers\n"); check(said.startswith("demo ") and said.count("\n") >= 2 and "not let in" not in said, "several commands in one connection need it once")
    check(refused(say("demo tools\n")), "without it, nothing is"); check(refused(say("0" * 64 + "\ndemo tools\n")), "nor with a wrong one"); check(refused(say("\n" + token + "demo tools\n")), "nor with the right one too late")
    check(all(refused(say(t + "\ndemo tools\n")) for t in (token[:63], token.strip() + "0", token.upper().strip() if token.upper() != token else "x", " " + token.strip(), "\xff" * 20)), "nor with nearly the right one")
    check(refused(say("")) and refused(say(token.strip())), "nor with none, or half a line"); check(refused(say("x" * 50000 + "\n" + token + "demo tools\n")), "a long line is not read to its end, and still gets the answer")
    with connect() as s: s.sendall(b"abc"); said, took = ends(s); check(refused(said) and 4 < took < 7, f"who does not finish the line is let go of ({took:.1f} s)")
    quiet = [connect() for _ in range(100)]; check(proxy.control("networks").startswith("demo "), "many who say nothing keep nobody out")
    said, took = ends(quiet[0]); check(refused(said) and took < 1, f"the first of them made room ({took:.1f} s)"); [q.close() for q in quiet]
    with connect() as s: s.sendall(token.encode()); time.sleep(6); s.sendall(b"networks\n"); check(s.recv(999).startswith(b"demo "), "with the token, one can stay as long as one likes")

    # What people and Docker use.
    bash = next((b for b in (r"C:\Program Files\Git\bin\bash.exe", shutil.which("bash")) if b and os.path.exists(b)), None); config = proxy.path("proxy.json").replace("\\", "/"); tool, health = (os.path.join(proxy.folder, n).replace("\\", "/") for n in ("control", "healthcheck"))
    if bash and os.path.exists(tool):
        code, said = run(tool, "demo", "tools", PLULOCITY_CONFIG=config); check(code == 0 and "plulocity://" in said and tokens[0] not in said, "the command control finds the token by itself")
        code, said = run(health, config); check(code == 0 and said.startswith("demo "), "and so does the check of the image")
        good = open(path).read(); os.replace(path, path + ".kept"); code, said = run(tool, "networks", PLULOCITY_CONFIG=config); check(code == 1 and "there is no" in said, f"control says so if there is none: {said.strip()}"); check(run(health, config)[0] == 1, "which is not healthy")
        open(path, "w").write("0" * 64 + "\n"); code, said = run(tool, "networks", PLULOCITY_CONFIG=config); check(code == 1 and refused(said), "and if it is a wrong one"); check(run(health, config)[0] == 1, "which is not healthy either"); os.replace(path + ".kept", path)
    else: print("INFO no bash or no scripts beside the proxy, so those are not tested")

    second = subprocess.run(["dotnet", os.path.join(proxy.folder, "Plulocity.Proxy.dll"), proxy.path("proxy.json")], capture_output=True, text=True, timeout=30); check(second.returncode != 0 and control_port.token(proxy.config) == token and proxy.control("networks"), "a second proxy with the same files, started by mistake, leaves the token alone")
    proxy.stop(); proxy.start(); proxy.control("networks"); tokens.append(control_port.token(proxy.config).strip()); check(tokens[1] != tokens[0] and refused(say(token + "networks\n")), "after a restart there is a new one, and the last one is no good")
    proxy.stop(); shutil.rmtree(proxy.path("state")); open(proxy.path("state"), "w").close(); proxy.start(); check(proxy.wait("takes no commands yet"), "where it cannot be written, the log says so"); check(proxy.process.poll() is None, "and the proxy runs all the same")
    os.remove(proxy.path("state")); check(until(lambda: os.path.exists(path), 8) and proxy.control("networks").startswith("demo "), "until it can be"); tokens.append(control_port.token(proxy.config).strip())
    check(not any(t in proxy.said + second.stdout + second.stderr for t in tokens), "the token is never in the log")
except Exception: print(proxy.said[-4000:]); raise
finally: proxy.close()
finish()
