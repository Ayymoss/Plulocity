"""Who a -lan server of ours takes: test_announced.py AGENT_PORT GAME_PORT GAME [direct ADDRESS]. Its proxy has to be stopped.

In every game of Plutonium's: what a server wants to be told in a login besides that is in its answer to getinfo, and in what
Modern Warfare 3 says to a wrong one. This plays the proxy. Not with the bots of test_bots.py on, which
fill a zombies server. With "direct" it is only someone who comes to the server itself, from another address.
"""
import os, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
import link
from logins import Logins, new
AGENT, GAME_PORT, GAME = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3]; direct = "direct" in sys.argv; failed = []
logins = Logins(GAME, GAME_PORT, None if direct else AGENT, sys.argv[5] if direct else "127.0.0.1", os.environ.get("PROTOCOL")); join, expect = logins.join, logins.expect
def check(ok, what): print("PASS" if ok else "FAIL", what, "" if ok else logins.last[:90], flush=True); ok or failed.append(what)


if direct: r = join(new()); print("LET IN" if r.startswith(b"connectResponse") else "REFUSED", r[:80]); sys.exit()
def on(): return link.ask(AGENT, "roster")[2].decode("latin-1").count(" Made")
def leave():
    for l in link.ask(AGENT, "roster")[2].decode("latin-1").splitlines(): link.ask(AGENT, "release", l.split()[2])
    time.sleep(4)  # for as long as their slot is closing, it counts as taken, and they are not answered


let_in = lambda r: r.startswith(b"connectResponse"); key = "0123456789abcdef0123456789abcdef"
check(not let_in(join(new())), "nobody announced: refused"); expect(key); check(not let_in(join(new())), "announced with a key, and without it in the login: refused"); check(not let_in(join(new(), rf"\plulocity\{key}", account="1a2c")), "with it, but another account: refused")
one = new(); check(let_in(join(one, rf"\plulocity\{key}")), "with it: let in"); time.sleep(.5); n = on(); check(n == 1, f"one is on ({n})"); check(not let_in(join(new(), rf"\plulocity\{key}")), "with the same key again, from elsewhere: refused"); time.sleep(.5); n = on()
# Black Ops II lets go of whoever is on with the same account before it asks anyone. Another reason why nobody but the proxy may reach a server.
check(n == (GAME[:2] != "t6"), f"the first is {'still on' if n else 'out, as that game does by itself'}"); leave()
r = link.ask(AGENT, "login.expect", payload=link.pack((2, 0x1a2b), (3, b"Made"), (4, "1.2.3.4:5"), (5, 15))); check(not r[0] and not let_in(join(new())), f"nobody is announced without a key ({r[1]})"); expect(key); check(let_in(join(new(), rf"\plulocity\{key}")), "with it again: let in"); leave()
print("PASS" if not failed else f"FAIL {len(failed)}"); sys.exit(bool(failed))
