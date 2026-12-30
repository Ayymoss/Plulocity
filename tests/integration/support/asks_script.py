"""Does api_probe.gsc answer on this game? Straight to a running server that has it, as test_muting.py: asks_script.py"""
import os, sys, threading, time
import link; from link import ADMIN, AsProxy, one, text
HOST, AGENT = os.environ["HOST"], int(os.environ["AGENT"]); lane = AsProxy(AGENT, HOST, lane=ADMIN, since=(0, 0)); said = link.ask(AGENT, "script", "-,ask", b"answer_7 two  words", host=HOST); end = time.time() + 5; found = None
while time.time() < end and not found:
    m = lane.read()
    if m.type == "script" and text(m.fields, 2) == "answer_7": found = one(m.fields, 3)
print("PASS" if found == b"two  words" else "FAIL", "a script answers", said, found); sys.exit(found != b"two  words")
