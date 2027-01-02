"""Scripts that plugins and admin tools give to all servers, with simulated servers: test_given_scripts.py [FOLDER_OF_THE_PROXY [plugins|tools]]

What the agent does with them is in test_script_files.py, on a real server.
"""
import os, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *
import link

PARTS = ["plugins", "tools"]


class Scripted(Server):
    """Keeps what it is given. Says how many have changed, and what the test wants it to."""
    given, problems, times, ran_commands, old = {}, b"", 0, (), False
    def start(self): self.given, self.times, self.ran_commands = {}, 0, []; super().start()
    def ran(self, command): self.ran_commands.append(command.decode()); return b""
    def answer(self, command, m):
        if command != "scripts": return super().answer(command, m)
        if self.old: raise LookupError("unknown command")
        sets = [link.unpack(s) for s in link.unpack(link.one(m.fields, 2, b"")).get(1, [])]; now = {link.text(s, 1): {link.text(x, 1): link.one(x, 2, b"") for x in map(link.unpack, s.get(2, []))} for s in sets}
        before = {p: t for s in self.given.values() for p, t in s.items()}; after = {p: t for s in now.values() for p, t in s.items()}; self.given = now; self.times += 1
        return str(sum(before.get(p) != after.get(p) for p in {*before, *after})), self.problems


GIVES = lambda text, more="": plugin("Gives", f'var one = context.Network.AddScript("hello", "{text}"); {more} context.Network.AddCommand("takeback", "test", async (call, ct) => {{ one.Dispose(); await call.ReplyAsync("done", ct); }});')
PLACE = "storage/t4/raw/scripts/mp/plulocity_gives_hello.gsc"


def plugins(proxy, P):
    a, b = Scripted(P + 10, 1), Scripted(P + 12, 2); proxy.network("main", P + 3, {"a": a, "b": b}, default="a"); Player("Ann", 5, a, P + 3); b.old = True
    proxy.write("plugins/Gives.cs", GIVES("init() {}")); proxy.write("shared/plugins/Gives.json", "{}"); proxy.start(); check(until(lambda: a.given == {"plugin.Gives": {PLACE: b"init() {}"}}), f"a server has a plugin's script: {a.given}")
    check(proxy.wait("a has 1 new or changed scripts, which it uses from its next map on"), "the log says so"); time.sleep(.5); check(a.ran_commands == [], "nobody's match is broken off for it"); check(proxy.wait("b cannot be given scripts"), "one with an older agent goes without"); times = a.times; time.sleep(1.5); check(a.times == times, "it is told just once")
    a.stop(); proxy.wait("a is down"); a.start(); check(until(lambda: "plugin.Gives" in a.given, 12), "one that starts anew is told again"); check(until(lambda: a.ran_commands == ["map_restart"]), f"with nobody on, its map begins anew for them: {a.ran_commands}")
    proxy.listen(); had = a.times; proxy.write("plugins/Gives.cs", GIVES("init() { x(); }")); check(until(lambda: a.given == {"plugin.Gives": {PLACE: b"init() { x(); }"}}), "a changed plugin has its changed script there"); check(a.times == had + 1, "without going back and forth")
    for text, problem in (('context.Network.AddScript("hello", "");', "has a script hello already"), ('context.Network.AddScript("../x", "");', "use 1 to 32"), ('context.Network.AddScript("big", new string((char)120, 1000000));', "too long")): proxy.listen(); proxy.write("plugins/Gives.cs", GIVES("init() { x(); }", text)); check(proxy.wait(problem) and proxy.wait("goes on as it was"), f"refused: {problem}")
    a.problems = b"plugin.Gives: there is a script of your own, storage/x.gsc\n"; proxy.listen(); proxy.write("shared/plugins/Gives.json", '{ "enabled": false }'); check(until(lambda: a.given == {}), "one that is turned off has it taken back"); check(proxy.wait("a goes without the scripts of plugin.Gives: there is a script of your own"), "what the server says of it is in the log")


def tools(proxy, P):
    a = Scripted(P + 10, 1); proxy.network("main", P + 3, {"a": a}, tools=f"127.0.0.1:{P + 6}"); proxy.start(); proxy.wait("admin tools can connect to"); at = ("127.0.0.1", P + 6)
    script = lambda place, text: (2, link.pack((1, place), (2, text)), True)
    both = link.pack((1, "iw4madmin"), script("storage/t4/raw/scripts/_base.gsc", "one"), script("storage/t4/raw/scripts/mp/_t4.gsc", "two"), (3, "storage/t4"), (4, "_old.gsc")); want = {"iw4madmin": {"storage/t4/raw/scripts/_base.gsc": b"one", "storage/t4/raw/scripts/mp/_t4.gsc": b"two"}}
    t = link.Tool(at, "main", key=proxy.key); r = t.command("", "scripts.set", both); check(r[0] == 0, f"a tool gives some: {r}"); check(until(lambda: a.given == want), f"and the server has them: {a.given}"); times = a.times; t.command("", "scripts.set", both); time.sleep(1.6); check(a.times == times, "the same again changes nothing")
    for place in ("/etc/x.gsc", "storage/../../x.gsc", "storage/x.dll", "..\\x.gsc", "x.gsc\0.dll", ""): r = t.command("", "scripts.set", link.pack((1, "bad"), script(place, "x"))); check(r[0] not in (0, None) and "no place for a script" in r[1], f"not just anywhere: {place!r}")
    check(t.command("", "scripts.set", link.pack((1, "a b"), script("x.gsc", "x")))[0] not in (0, None), "nor under any name"); check(t.command("", "scripts.set", link.pack((1, "big"), script("storage/x.gsc", "x" * 950000)))[0] not in (0, None), "nor without an end"); w = link.Tool(at, "main", role="read", key=proxy.key); check(w.command("", "scripts.set", both)[0] not in (0, None), "nor by who may only watch"); w.leave(); t.leave()
    proxy.stop(); a.given = {}; proxy.start(); check(until(lambda: a.given == want), "the proxy remembers them without the tool"); proxy.wait("admin tools can connect to"); t = link.Tool(at, "main", key=proxy.key); t.command("", "scripts.set", link.pack((1, "iw4madmin"))); check(until(lambda: a.given == {}), "the tool takes them back"); t.leave()


if __name__ == "__main__":
    only = sys.argv[2] if len(sys.argv) > 2 else None
    for i, part in enumerate(PARTS):
        if only not in (None, part): continue
        P = 26600 + i * 20; proxy = Proxy(sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy", P); print("==", part)
        try: globals()[part](proxy, P)
        except Exception: print(proxy.said[-4000:]); raise
        finally:
            if failures: print(proxy.said[-3000:])
            proxy.close()
    finish()
