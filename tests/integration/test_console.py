"""What plugins can do with a server of any game: run its commands, change its map and ask its scripts. With one emulated player.

Run in the stack's folder with its .env loaded: test_console.py MAP_COMMAND. Needs ApiProbe in the proxy and api_probe.gsc on the servers. On PYTHONPATH:
tests/integration/support, then the game's folder, then t6 for a game that uses its test_proxy. World at War needs just the first.
"""
import importlib.util, os, random, re, socket, sys, time
from link import COMMAND, Tool, message, one, text as words

change = " ".join(sys.argv[1:]) or "map_rotate"; failed = []
NAME = f"Tool{random.randrange(100, 1000)}"  # not that of the last run: for a minute after its server went down, the proxy still has that player, and plugins would ask them


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)


class T4:
    is_vague = False
    def __init__(self):
        import stack; from bot_player import Bot, Crowd, ask, blob, slots
        self.first, self.view, self.agent = stack.FIRST, (stack.GATEWAY, stack.O + 28952), stack.AGENT[stack.FIRST]; self.crowd = Crowd(); q = random.randrange(1000, 30000)
        self.slots, self.ask, self.q = slots, ask, q; self.came = ask(self.agent, "import", payload=blob(q, 7, stack.GATEWAY, name=NAME)); self.bot = Bot(NAME, q, stack.PROXY, server_id=7); self.crowd.add(self.bot)
    def run(self, seconds, until=lambda: False): self.crowd.run(seconds, until)
    def settle(self): self.run(15, lambda: self.bot.feed is not None); self.run(3); return self.came[0] and self.slots(self.agent).get(self.q) == 4
    def leave(self): self.ask(self.agent, "release", str(self.q))
    # For test_quick.py
    @staticmethod
    def agents(): import stack; return {n: stack.AGENT[n] for n in (stack.FIRST, stack.SECOND)}
    def port(self): return self.bot.sock.getsockname()[1]
    def go(self, name): self.maps = self.bot.maps; name and self.bot.say_command(f"server {name}")
    def arrives(self, name): self.run(20, lambda: self.bot.maps > self.maps and self.bot.feed is not None); self.run(2); return self.slots(self.agents()[name]).get(self.q) == 4


class T5:
    is_vague = False
    def __init__(self):
        import place, test_proxy as p
        self.p, self.first, self.view, self.server = p, place.FIRST, place.VIEW, p.ALPHA; self.online = p.OnlineServer(); time.sleep(2.5); self.crowd = p.join([], p.ALPHA, [NAME], random.randrange(1000, 30000))
        if p.t.ZOMBIES: self.moves_port, self.hears = self.change_port, lambda: self.crowd[0].packets > self.packets + 8  # in multiplayer, the game's own service has to greet them again
    def run(self, seconds, until=lambda: False): self.p.drive(self.crowd, seconds, until)
    def change_port(self): one = self.crowd[0]; old = one.sock; one.sock = self.p.Wrapped(); one.sock.greet(); old.s.close(); self.packets = one.packets
    def settle(self): return self.p.settle(self.crowd, self.server)
    def leave(self): self.p.ask(self.server[1], "release", str(self.crowd[0].qport))
    typed = 0
    @staticmethod
    def agents(): import place as p; return {p.FIRST: p.ALPHA[1], p.SECOND: p.BRAVO[1]}
    def port(self): return self.crowd[0].sock.s.getsockname()[1]
    @property
    def q(self): return self.crowd[0].qport
    def go(self, name): self.typed += bool(name); name and self.p.say(self.crowd[0], self.typed, f"server {name}")
    def arrives(self, name): return any(self.p.settle(self.crowd, self.p.ALPHA if name == self.first else self.p.BRAVO) for _ in range(3))  # in zombies, the game may be starting over


class T6:
    """And all that came after it, and the oldest."""
    first = "alpha"
    def __init__(self):
        import test_proxy as p
        self.is_vague = "cod4" in p.STACK or os.environ.get("GAME") in ("cod1", "coduo")  # their engines take what they do not have for empty
        self.p, self.view = p, p.VIEW; self.crowd = p.Crowd(); self.player = self.crowd.join(NAME)
    def run(self, seconds, until=lambda: False): self.crowd.run(seconds, until)
    def settle(self): return self.crowd.settle(self.p.ALPHA)
    def moves_port(self): old = self.player.sock; self.player.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); self.player.go(self.p.PROXY[1]); old.close(); self.packets = self.player.packets
    def hears(self): return self.player.packets > self.packets + 8
    def leave(self): self.p.ask(self.p.ALPHA[1], "release", str(self.player.qport))
    @staticmethod
    def agents(): import test_proxy as p; return {"alpha": p.ALPHA[1], "bravo": p.BRAVO[1]}
    def port(self): return self.player.sock.getsockname()[1]
    @property
    def q(self): return self.player.qport
    def go(self, name): name and self.crowd.type(self.player, f"server {name}")
    def arrives(self, name): return self.crowd.settle(self.p.ALPHA if name == "alpha" else self.p.BRAVO)


def which():
    """The class above that fits what is on PYTHONPATH."""
    return T4 if not (found := importlib.util.find_spec("test_proxy")) else T5 if os.path.basename(os.path.dirname(found.origin)) == "t5" else T6


def main():
    game = which()()
    try: play(game)
    finally: game.leave()
    print("PASS" if not failed else f"FAIL {len(failed)}")


def play(game):
    first = game.first; tool = Tool(game.view, "main")
    def probe(text, seconds=20, who="-"):
        """Asks while the player keeps playing."""
        with tool.news: tool.asked += 1; mine = tool.asked
        tool.send(message(COMMAND, f"{who} {text}".encode("latin-1"), "x.probe", "", request=mine)); done = lambda: (r := tool.results.get(mine)) and not one(r[-1], 4) and r
        game.run(seconds, done); r = done()
        return "no answer" if not r else b"".join(one(x, 3, b"") for x in r).decode() if one(r[-1], 1) == 0 else f"refused: {words(r[-1], 2)}"
    check(game.settle(), f"a player is in the game on {first}"); game.run(2); there = tool.wait(lambda: tool.who(NAME)); check(there and there[0] == first, f"as the proxy knows {there and there[0]}")

    said = probe(f"run {first} status"); check(said.startswith("run=ran ") and NAME in said, f"a command answers with what it prints {said[:160]!r}")
    said = probe(f"run {first} set plulocity_console 5"); check(re.fullmatch(r"run=ran False\s*", said), f"and one that prints nothing with nothing {said!r}")
    said = probe(f"dvar {first} plulocity_console"); check(said == "dvar=5", f"but it did what it should {said!r}")
    said = probe(f"set {first} plulocity_console 6"); check(said == "set=True" and probe(f"dvar {first} plulocity_console") == "dvar=6", f"a setting can be changed {said!r}")
    said = probe(f"dvar {first} plulocity_nobody_has_this"); check(said == ("dvar=" if game.is_vague else "dvar=none"), f"one that is not there is told of as that {said!r}")

    said = probe("asks", who=NAME); check(said == "asks=True server=all nobody=none", f"scripts answer 20 questions at once about a player, and one about the server {said!r}")
    said = probe("echo", who=NAME); check(said == "same=True long=True", f"odd and long text comes back as it was {said!r}")

    said = probe("slow", who=NAME); check(said == "slow=none two three", f"an answer that comes too late, twice or from the wrong one is no other question's {said!r}")
    game.run(1); told = [one(m.fields, 3, b"").decode() for m in tool.of("script", first) if words(m.fields, 2) == "slow"]; check(told == ["one 0 0 0", "two 0 1 0", "three 0 1 0"], f"and the script is told so {told}")

    probe(f"leave-open {first}"); game.run(1); said = probe(f"ask-open {first}"); check(said == "open=none", f"while a question is open, the next one there waits {said!r}")
    before = tool.states[first]["map"]; started = time.time(); said = probe(f"change {first} {change}", 100); took = time.time() - started
    early, _, said = said.partition(" change="); said = "change=" + said; check(said.startswith("change=ran started=True"), f"{change!r}: a new match started after {took:.1f} s, {said!r}, before {before!r}")
    check(early == "early=in time", f"what the scripts were asked before, they answer though they had it before the first frame {early!r}")
    if change.startswith("map "): check(said.endswith(f"map={change.split()[1]}"), "on the map that was asked for")
    game.run(5); said = probe(f"ask-server {first}"); check(said == "server=all of it", f"the scripts of the new match answer {said!r}")
    said = probe(f"ask-open {first}"); check(said == "open=answer", f"and nothing is left open from the one before {said!r}")
    if hasattr(game, "moves_port"):  # as when their router forgets them
        before = tool.who(NAME); game.moves_port(); game.run(5); after = tool.who(NAME); check(before and after and before[1]["connection"] == after[1]["connection"] and game.hears(), f"with another port in the middle of the game, they play on {before and (before[1]['connection'], before[1]['address'])} {after and (after[1]['connection'], after[1]['address'])}, heard {game.hears()}")
    said = probe(f"run {first} status"); check(said.startswith("run=ran ") and len(said) > 30, f"and so does its console {said[:120]!r}")
    tool.leave()


if __name__ == "__main__": main()
