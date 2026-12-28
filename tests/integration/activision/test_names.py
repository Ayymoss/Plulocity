"""People who change their name while they play, which these games let them: tools, plugins and the next server have to know.

Run in the stack's folder like test_proxy, but not at the same time: run.py test_names
"""
import random
import player as t
from link import Tool, one
from test_proxy import ALPHA, BRAVO, VIEW, Crowd, check, events, failures


def rename(crowd, p, name): crowd.type(p, f'userinfo "\\name\\{name}\\rate\\25000\\snaps\\20"')


def main():
    crowd = Crowd(); tool = Tool(VIEW, "main"); tool.wait(lambda: {"alpha", "bravo"} <= set(tool.states))
    old, new, last = (f"{word}{random.randrange(1000)}" for word in ("Anna", "Berta", "Clara"))
    p, other = crowd.join(old), crowd.join("Other"); check(crowd.settle(ALPHA), "both in the game"); crowd.run(1)
    said = lambda: [(i, e) for i, e in enumerate(tool.events) if e.type == "player.renamed"]
    check(not said(), "nobody is said to have changed their name by joining")
    rename(crowd, p, old); crowd.run(1); check(not said(), "nor by saying the same one again")
    who = tool.who(old)[1]["connection"]; rename(crowd, p, new); crowd.run(.4); crowd.type(p, "say I am new"); crowd.run(2); got = said()
    check([(one(e.fields, 1), one(e.fields, 2)) for _, e in got] == [(who, new.encode())], f"a tool is told of a new name, once {[e.fields for _, e in got]}")
    lines = [i for i, e in enumerate(tool.events) if e.type == "log" and new.encode() in one(e.fields, 1, b"")]
    check(lines and got and got[0][0] < lines[0], "before the log has it")
    check(tool.wait(lambda: tool.who(new)) and tool.who(new)[1]["connection"] == who and not tool.who(old), "and the server's state has it, for the same visit")
    check(f"{old} is now {new}" in events("PlayerRenamed"), f"plugins are told too {events('PlayerRenamed')[-2:]}")
    crowd.type(p, "server bravo"); crowd.run(.1); crowd.type(other, "server bravo"); check(crowd.settle(BRAVO), "both moved"); crowd.run(1)
    came = [one(e.fields, 3) for e in tool.of("player.joined", "bravo")]; check(new.encode() in came and old.encode() not in came, f"the next server has the new name {came}")
    check(len(said()) == 1, "without it being news there"); rename(crowd, p, last); crowd.run(2); check(f"{new} is now {last}" in events("PlayerRenamed") and len(said()) == 2, "and it can be changed again")
    for x in crowd:
        for s in (ALPHA, BRAVO): t.ask(s[1], "release", str(x.qport))
    print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
