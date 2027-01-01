"""Whether a game still works after an update, in a minute or two: test_quick.py. Each thing that the agent does once, with one emulated player.

scripts/try-update runs it on two servers of its own. It needs the same as test_console.py, but neither ApiProbe nor the script.
"""
import random, re, time
import link, test_console
from link import Tool, ask, pack
from test_console import check, failed


def until(condition, seconds):
    end = time.time() + seconds
    while time.time() < end:
        try:
            if done := condition(): return done
        except (OSError, ValueError): pass  # it is starting
        time.sleep(1)


def main():
    Game = test_console.which(); agents = Game.agents(); first, second = agents
    check(until(lambda: all(re.match(r"\w+ \w+ server_id=", ask(p, "status", patience=0)[1]) for p in agents.values()), 60), "both servers run a map")
    if "login.expect" in str(link.AsProxy(agents[first]).hello[5]):  # Plutonium's games, where the proxy has an agent ask who somebody is
        made_up = "".join(random.choices("0123456789abcdef", k=512)).encode()
        for name, port in agents.items(): ok, text, said = ask(port, "login.check", payload=pack((1, made_up))); f = link.unpack(said); check(ok and not link.one(f, 1) and link.text(f, 2), f"{name} refuses a made-up ticket: {text or link.text(f, 2)!r}")
    game = Game(); tool = Tool(game.view, "main")
    try: play(game, tool, agents, first, second)
    finally:
        try: game.leave()
        except OSError: pass
    tool.leave(); print("PASS" if not failed else f"FAIL {len(failed)}")


def play(game, tool, agents, first, second):
    def on(name): m = re.search(rf"\| slot=\d+ state=(\d) qport={game.q} .*?reliable=(\d+)/", ask(agents[name], "status")[1]); return m and (int(m[1]), int(m[2]))
    def is_on(name, seconds=12): game.run(seconds, lambda: (w := tool.who("Tool0")) and w[0] == name); return (tool.who("Tool0") or "nobody")[0] == name
    check(game.settle(), f"a player joins {first}"); check(is_on(first), "as the proxy knows"); game.run(2)
    said = tool.exec(first, "status"); row = next((l.strip() for l in said[2].decode("latin-1").splitlines() if "Tool0" in l), said[1]); check(f"127.0.0.1:{game.port()}" in row, f"a console command answers, and status shows where they really are: {row!r}")
    check(tool.exec(first, "set plulocity_quick 5")[0] == 0 and tool.command(first, "dvar.get", pack((1, "plulocity_quick")))[2] == b"5", "another one does what it says")
    person = tool.who("Tool0")[1]["connection"]; before = on(first); said = [tool.command(first, "tell", pack((1, person), (2, f"word {i}")))[:2] for i in range(5)]; game.run(1); now = on(first)
    check(all(s[0] == 0 for s in said) and before and now and now[1] >= before[1] + 5, f"they can be told something {said[0]} {before} {now}")

    for to, left in (second, first), (first, second), (second, first): game.go(to); check(is_on(to) and game.arrives(to), f"/server {to} moves them"); check(not (m := on(left)) or m[0] < 2, f"and {left} has let go")
    game.run(2); game.go(None); tool.command(second, "exec", pack((1, "quit")), 3); check(is_on(first) and game.arrives(first), f"{second} is told to quit, and they are moved to {first}")
    check(link.one(tool.of("player.joined", first)[-1].fields, 6) == 2, "as somebody who was rescued")

    for _ in range(5):  # not while a game starts over, as in zombies
        person = tool.who("Tool0"); said = person and tool.command(first, "kick", pack((1, person[1]["connection"]), (2, "testing"))); game.run(3, lambda: not (m := on(first)) or m[0] < 2)
        if not (m := on(first)) or m[0] < 2: break
    check(not m or m[0] < 2, f"a kick removes them {said}")


if __name__ == "__main__": main()
