"""Is a server's proxy for a while, and logs somebody in from there: as_proxy.py iw4x|boiii GAME_ADDRESS AGENT_ADDRESS|- [KEEP]
With - it is only somebody at the same place. PLULOCITY_KEYS has the key. KEEP stays connected for so many seconds after that."""
import sys, time
import link, own_key

kind, game, agent = sys.argv[1:4]; at = lambda text: (text.rsplit(":", 1)[0], int(text.rsplit(":", 1)[1]))
if agent != "-": host, port = at(agent); lane = link.AsProxy(port, host); time.sleep(1)
print(repr(getattr(own_key, kind)(at(game), "Setup", own_key.Key())[0]), flush=True)
if len(sys.argv) > 4: time.sleep(float(sys.argv[4]))
