"""A server whose agent turns away strangers still takes the bots its own scripts add: test_bots.py AGENT_PORT [HOST]

Put support/add_bots.gsc into storage/<game>/raw/scripts/mp of Plutonium (sp or zm for zombies, neither for iw5), and start the server.
"""
import os, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
import link
PORT, HOST = int(sys.argv[1]), sys.argv[2] if len(sys.argv) > 2 else "127.0.0.1"
end, bots = time.time() + 45, 0
while time.time() < end and bots < 3:
    try: bots = int(link.ask(PORT, "roster", host=HOST)[1].split()[7])
    except (OSError, EOFError): pass
    time.sleep(1)
print("PASS" if bots == 3 else "FAIL", f"{bots} of 3 bots are on"); sys.exit(bots != 3)
