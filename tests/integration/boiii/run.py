"""Runs a test of t6 with Black Ops III (Ezz BOIII) players instead: run.py test_proxy"""
import os, runpy, sys, time
sys.path.insert(1, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "t6"))
import player as t

# With nobody choosing a team, servers start their game over every two minutes, so begin just after both have.
def game(server):
    try: return t.ident(server)
    except (OSError, ValueError, TypeError): return None  # the last test may have stopped it


for server in (t.ALPHA, t.BRAVO):
    was, end = game(server), time.time() + 125
    while (now := game(server)) in (None, was) and time.time() < end: time.sleep(1)
time.sleep(5)
runpy.run_module(sys.argv[1], run_name="__main__")
