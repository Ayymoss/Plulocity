"""Where the tests act: the copy of deploy/test/t5, or the zombies stack of deploy/test/t5zm if STACK_GAME says so."""
import os
if os.environ.get("STACK_GAME") == "t5sp":
    from stack import AGENT, FIRST, GAME, GATEWAY, O, PREFIX, PROXY, SECOND
    LEVEL = b"zombie_pentagon\nzom"  # the second server's map
    NETWORK, IW4MADMIN = "Black Ops Zombies Test Network", os.environ["IW4MADMIN"]
    CROWD = 4, 2  # on each server
    VIEW = GATEWAY, O + 28952
else:
    FIRST, SECOND, PREFIX, GATEWAY, PROXY = "alpha", "bravo", os.environ.get("THROWAWAY", "plut5t"), "127.0.0.1" if "THROWAWAY" in os.environ else "172.16.248.1", ("127.0.0.1", 29755)
    GAME, AGENT = {"alpha": 29761, "bravo": 29764 if "THROWAWAY" in os.environ else 29762}, {"alpha": 29771, "bravo": 29772}
    LEVEL, NETWORK, IW4MADMIN = b"mp_array\ndm", "Black Ops Test Network", "http://127.0.0.1:1627"
    CROWD = 20, 0
    VIEW, ONLINE, ONLINE_AGENT = (GATEWAY, 29758), ("127.0.0.1", 29756), 29773
ALPHA, BRAVO = ((GAME[n], AGENT[n]) for n in (FIRST, SECOND))
