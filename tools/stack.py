"""Which stack the tests act on. Set in the stack's .env, so tests cannot reach the live one by accident."""
import os, sys
if "STACK_OFFSET" not in os.environ: sys.exit("not a test stack: run this through ./test in the plulocity-test folder")
O = int(os.environ["STACK_OFFSET"])                # added to every port
PREFIX = os.environ["STACK_PREFIX"]                # container names
GATEWAY = os.environ["STACK_GATEWAY"]              # where the servers see everyone coming from
