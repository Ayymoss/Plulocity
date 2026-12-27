"""What the agents send of a server's log is what the game writes into its file, to the byte: test_log.py

Bots kill each other, scripts write lines too long for the game, in parts and in both forms of the time, and the map changes.
"""
import os, subprocess, sys
from stack import FIRST

here = os.path.dirname(os.path.abspath(__file__)); script = f"{FIRST}/scripts/log_bots.gsc"
def restart(): subprocess.run(["./start-server", FIRST], stdin=subprocess.DEVNULL, capture_output=True)
subprocess.run(["sudo", "install", "-o", "1000", "-g", "1000", f"{here}/support/log_bots.gsc", script], check=True)
try:
    restart()
    act = "from rcon import rcon; from stack import *; import time; r = lambda c: rcon(GAME[FIRST], c); time.sleep(12); r('g_logTimeStampInSeconds 0'); time.sleep(10); r('map_rotate'); time.sleep(12); r('g_logTimeStampInSeconds 1')"
    failed = subprocess.run([sys.executable, "-u", f"{here}/support/compare_logs.py", "50", sys.executable, "-c", act]).returncode
finally:
    subprocess.run(["sudo", "rm", "-f", script]); restart()
sys.exit(failed)
