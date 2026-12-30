"""Joining a server past the proxy, in Modern Warfare 2 (IW4x) and Black Ops III: test_direct.py iw4x|boiii CONTAINER SERVER PROXY NETWORK
With PLULOCITY_KEYS and that game's folder in PYTHONPATH. For IW4x, set sv_securityLevel to 0 on the servers first, as the key made here has seen no work."""
import os, struct, subprocess, sys, time
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path[:0] = [os.path.join(HERE, "support")]
import own_key

kind, container, server, proxy, network = sys.argv[1:6]; failed = []
def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)
def elsewhere(network, *args, script="own_key.py"): return subprocess.run(["docker", "run", "--rm", "--network", network, "-v", f"{HERE}/support:/s:ro", "python:3-alpine", "python", "-u", f"/s/{script}", *args], capture_output=True, text=True, timeout=60).stdout
def said(out, who): return out.split(who + ": ", 1)[-1].replace("\n", " ")[:120] if who in out else None
def at(text): host, port = text.split(":"); return host, int(port)

past = elsewhere(network, kind, server); check("own address" in past, f"nobody joins past the proxy ({past[:120]!r})")
through = getattr(own_key, kind)(at(proxy), "Through", own_key.Key())[0]; check(through == "connectResponse", f"but through it ({through!r})")
if kind == "iw4x":
    inside = elsewhere(f"container:{container}", kind, "127.0.0.1:" + server.split(":")[1], "110000100001234")
    check(all(said(inside, w) and "connectResponse" not in said(inside, w) for w in ("with a key", "claims only")), f"nor over 127.0.0.1, where the game believes everyone ({inside!r})")
else:  # somebody who knows a player's account sends in their name, but not through the proxy
    import player as t
    t.ask(t.ALPHA[1], "import", "-", t.blob(77, 7, "Moved")); p = t.Player(77, t.ALPHA[0], 7); p.run(20, lambda: p.states); p.server_id = id = t.ident(t.ALPHA); p.run(1); p.server_id ^= 8; p.run(.5); p.server_id ^= 8; p.run(3)
    before = p.packets; stranger = t.Player(77, t.ALPHA[0], id); stranger.sequence = p.sequence + 50
    sender = subprocess.Popen(["docker", "run", "--rm", "--network", network, "python:3-alpine", "python", "-c", f"import socket,time; s=socket.socket(socket.AF_INET,socket.SOCK_DGRAM)\nfor h in {[stranger.packet(stranger.sequence + i, struct.pack("<BiiB", id & 255, p.ack, p.reliable, 0) + bytes([3])).hex() for i in range(100)]!r}: s.sendto(bytes.fromhex(h),{at(server)!r}); time.sleep(.03)"]); time.sleep(1.5); p.read(); from_here = p.packets; time.sleep(1); p.read()
    sender.wait(20)
    try: runs = t.ask(t.ALPHA[1], "release", str(t.account(77)))[0]
    except OSError: runs = False
    check(runs and before > 20 and p.packets > from_here + 5, f"nobody can have the server send a player's game to them ({runs}, {before}, {from_here}, {p.packets})")
print("PASS" if not failed else f"FAIL {len(failed)}")
