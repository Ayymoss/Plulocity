"""Does api_probe.gsc answer on this game? Straight to a running server that has it, as test_muting.py: asks_script.py"""
import os, sys, threading, time
import link; from link import ADMIN, AsProxy, one
HOST, AGENT = os.environ["HOST"], int(os.environ["AGENT"]); lane = AsProxy(AGENT, HOST, lane=ADMIN, since=(0, 0)); said = link.ask(AGENT, "script", "-,ask,7,5000", b"two  words", host=HOST); end = time.time() + 5; found = None
while time.time() < end and not found:
    m = lane.read()
    if m.type == "proxy.answer" and one(m.fields, 1) == 7: found = one(m.fields, 2)
print("PASS" if found == b"two  words" else "FAIL", "a script answers", said, found); sys.exit(found != b"two  words")
