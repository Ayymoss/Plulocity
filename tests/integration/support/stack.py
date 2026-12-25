"""Which stack the tests act on. Set in the stack's .env, so tests cannot reach the live one by accident."""
import os, sys
if "STACK_OFFSET" not in os.environ: sys.exit("not a test stack: run this through ./test in the plulocity-test folder")
O = int(os.environ["STACK_OFFSET"])                # added to every port
PREFIX = os.environ["STACK_PREFIX"]                # container names
GATEWAY = os.environ["STACK_GATEWAY"]              # where the servers see everyone coming from
NAMES = os.environ.get("STACK_SERVERS", "alpha bravo charlie").split()  # the first is where players start
FIRST, SECOND, LAST = NAMES[0], NAMES[1], NAMES[-1]
GAME = dict(zip(NAMES, (O + 28961, O + 28962, O + 28963, O + 28964)))
AGENT = dict(zip(NAMES, (O + 28971, O + 28972, O + 28975, O + 28974)))
PROXY = (os.environ.get("STACK_PROXY", "127.0.0.1"), O + 28950)
