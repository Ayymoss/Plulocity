"""Where the tests act: the copy of deploy/test/t5, or the zombies stack of deploy/test/t5zm if STACK_GAME says so."""
import os
if os.environ.get("STACK_GAME") == "t5sp":
    from stack import AGENT, FIRST, GAME, GATEWAY, O, PREFIX, PROXY, SECOND
    SLOTS, LEVEL = 4, b"zombie_pentagon\nzom"  # what one server has and the network is listed with, and the second server's map
    NETWORK, IW4MADMIN = "Black Ops Zombies Test Network", os.environ["IW4MADMIN"]
    CROWD = 4, 2  # on each server, more than are listed
    VIEW, DOOR, DOOR_AGENT = (GATEWAY, O + 28952), ("127.0.0.1", O + 28950), O + 28973
else:
    FIRST, SECOND, PREFIX, GATEWAY, PROXY = "alpha", "bravo", "plut5t", "172.16.248.1", ("127.0.0.1", 29755)
    GAME, AGENT = {"alpha": 29761, "bravo": 29762}, {"alpha": 29771, "bravo": 29772}
    SLOTS, LEVEL, NETWORK, IW4MADMIN = 18, b"mp_array\ndm", "Black Ops Test Network", "http://127.0.0.1:1627"
    CROWD = 20, 0
    VIEW, DOOR, DOOR_AGENT = (GATEWAY, 29758), ("127.0.0.1", 29756), 29773
ALPHA, BRAVO = ((GAME[n], AGENT[n]) for n in (FIRST, SECOND))
