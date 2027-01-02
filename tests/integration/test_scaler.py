"""The plugins that start servers when they are needed, and play duels on them, with a starter that is only simulated:

test_scaler.py [FOLDER_OF_THE_PROXY [private|public|trouble|duels|again]]    each can run at the same time as the others
"""
import os, re, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *
import link

HERE = os.path.dirname(os.path.abspath(__file__)); PARTS = ["private", "public", "trouble", "duels", "again"]

# In place of the real one. Says what it is asked to do, and this test has a server start or end.
STARTER = '''using System.Net; using System.Net.Sockets; using System.Text; using System.Text.Json; using Microsoft.Extensions.Logging; using Plulocity.Api.Plugins;
public sealed class AstarterPlugin : Plugin
{
    public sealed record Config(string Socket, int Port, int Copies, string Fails);
    public override string Name => "Astarter";
    private static readonly HashSet<string> On = [];
    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        var c = context.LoadConfig(new Config("", 0, 2, "")); File.Delete(c.Socket);
        var door = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified); door.Bind(new UnixDomainSocketEndPoint(c.Socket)); door.Listen(); stopping.Register(door.Dispose);
        foreach (var n in (context.LoadState<State>()?.On ?? [])) On.Add(n);
        _ = Task.Run(async () => { while (!stopping.IsCancellationRequested) { using var s = await door.AcceptAsync(stopping); var b = new byte[4096]; var n = await s.ReceiveAsync(b); var a = JsonSerializer.Deserialize<JsonElement>(b.AsSpan(0, n));
            var what = a.GetProperty("do").GetString(); var number = a.TryGetProperty("number", out var x) ? x.GetInt32() : 0; string said;
            if (what == "list") said = $$"""[{"template":"small","copies":{{c.Copies}},"running":[{{string.Join(",", On)}}]}]""";
            else if (what == "start" && c.Fails != "") said = $$"""{"error":"{{c.Fails}}"}""";
            else { if (what == "start") On.Add($"{number}"); else On.Remove($"{number}"); context.SaveState(new State([.. On])); var port = c.Port + 2 * number; context.Logger.LogInformation("{Text}", $"ASKED {what} {number}"); said = $$"""{"name":"small-{{number}}","game":"127.0.0.1:{{port}}","agent":"127.0.0.1:{{port + 1}}"}"""; }
            await s.SendAsync(Encoding.UTF8.GetBytes(said)); } });
        return ValueTask.CompletedTask;
    }
    public sealed record State(List<string> On);
}'''
CALLS = plugin("Calls", '''foreach (var f in new[] { "scaler.start", "scaler.stop", "scaler.list", "duel.has" }) context.Network.AddCommand("x" + f.Replace(".", ""), "test", async (call, ct) => {
        string said; try { var a = await context.Network.CallAsync(f, System.Text.Encoding.UTF8.GetBytes(call.Text.Length == 0 ? "{}" : call.Text), ct); said = a is null ? "none" : System.Text.Encoding.UTF8.GetString(a); } catch (InvalidOperationException e) { said = "failed: " + e.Message; } await call.ReplyAsync(said, ct); });
        context.Network.AddCommand("isopen", "test", async (call, ct) => await call.ReplyAsync(string.Join(" ", context.Network.Servers.OrderBy(s => s.Name).Select(s => $"{s.Name}={s.IsOpen}/{s.FreeSlots}")), ct));
        context.Network.AddPermissionSource((p, what) => p.Name == "Ann" ? true : null);''')


class Arena(Server):
    """Can begin its match again, and be at the end of it."""
    over, restarted = False, 0
    def start(self): self.ran_maps = []; super().start()
    def state(self): return super().state() + link.pack((6, 1 + self.restarted), *([(7, 1)] if self.over else []))
    def ran(self, command):
        if command == b"map_restart": self.restarted += 1
        if command.startswith(b"map "): self.ran_maps.append(command[4:].decode()); self.map = self.ran_maps[-1]; self.restarted += 1
        return super().ran(command)


def types(server, number, what, seconds=4, nth=1):
    had = len(server.told); server.typed.append(f"{number} {what}")
    until(lambda: len([t for t in server.told[had:] if t[0] == number]) >= nth, seconds); return " | ".join(t[1] for t in server.told[had:] if t[0] == number)
def told(server, number, pattern, seconds=10): return until(lambda: any(n == number and re.search(pattern, t) for n, t in server.told), seconds)
def here(server, *names): return until(lambda: sorted(p["name"] for p in server.players.values()) == sorted(names), 15)


def set_up(proxy, P, scaler, copies=2, duel=None, servers=None, default="alpha"):
    servers = servers or {"alpha": Arena(P + 10, 1, 8), "bravo": Arena(P + 12, 2, 8)}; proxy.network("main", P + 3, servers, default=default)
    socket_at = os.path.join(proxy.place, "s.sock").replace("\\", "/")
    proxy.write("plugins/Astarter.cs", STARTER); proxy.write("shared/plugins/Astarter.json", {"socket": socket_at, "port": P + 20, "copies": copies}); proxy.write("plugins/Calls.cs", CALLS); proxy.write("shared/plugins/Calls.json", "{}")
    proxy.write("shared/plugins/ServerCommand.json", "{}")
    for name, settings in (("Scaler", {"socket": socket_at, **scaler}), ("Duel", duel)):
        if settings is not None: proxy.write(f"plugins/{name}.cs", open(os.path.join(HERE, f"../../plugins/{name}/{name}Plugin.cs"), encoding="utf-8").read()); proxy.write(f"shared/plugins/{name}.json", settings)
    return servers, {"socket": socket_at, "port": P + 20, "copies": copies}


def asked(proxy, what, seconds=10): return proxy.wait(f"ASKED {what}", seconds)


def private(proxy, P):
    (servers, _) = set_up(proxy, P, {"templates": {"small": {"ready": 1, "idleMinutes": 0.05}}}); a = servers["alpha"]; Player("Ann", 5, a, P + 3); Player("Bob", 6, a, P + 3)
    proxy.start(); check(asked(proxy, "start 1"), "one is made ready before anybody asks"); one = Arena(P + 22, 11, 2); check(proxy.wait("small-1 is running"), "and joins the network"); time.sleep(4.5)
    check("ASKED start 2" not in proxy.news and "ASKED stop" not in proxy.news, "just one, and it is not stopped for standing empty"); check("small-1=False" in types(a, 5, "isopen"), "it is closed"); check("not taking players" in types(a, 6, "server small-1"), "so nobody gets in by themselves")
    check(types(a, 5, 'xscalerstart {"template":"small"}') .startswith('{"name":"small-1"'), "whoever asks gets it at once"); check(asked(proxy, "start 2"), "and the next one is made ready"); two = Arena(P + 24, 12, 2); proxy.wait("small-2 is running")
    check('"name":"small-1","template":"small","isPrivate":true,"isTaken":true' in types(a, 5, "xscalerlist"), "the list says whose it is")
    r = types(a, 5, 'xscalerstart {"template":"small"}'), types(a, 5, 'xscalerstart {"template":"small"}'); check("small-2" in r[0] and "every small server is in use" in r[1], f"two are all there are: {r}"); check("no template other" in types(a, 5, 'xscalerstart {"template":"other"}'), "one that is not in the settings is refused")
    proxy.listen(); types(a, 5, 'xscalerstop {"name":"small-1"}'); check(asked(proxy, "stop 1"), "one that is given back is stopped"); one.stop(); check(asked(proxy, "start 1"), "and started afresh to be ready"); one.start()
    r = types(a, 6, "scaler list"); check("small" not in r and "none" not in r, f"/scaler is not for everybody: {r}"); check(asked(proxy, "stop 2", 15), "one that is taken, and that nobody went to, is stopped in the end")


def public(proxy, P):
    (servers, _) = set_up(proxy, P, {"templates": {"small": {"public": True, "freeSlots": 2, "with": ["bravo"], "idleMinutes": 0.05}}}, copies=3, servers={"alpha": Arena(P + 10, 1, 8), "bravo": Arena(P + 12, 2, 4)}); b = servers["bravo"]; Player("Ann", 5, b, P + 3); Player("Bob", 6, b, P + 3)
    proxy.start(); time.sleep(13); check("ASKED" not in proxy.news, "nothing is started while there is room"); Player("Cid", 7, b, P + 3); check(asked(proxy, "start 1"), "with one slot left, another server starts"); one = Arena(P + 22, 11, 4); check(proxy.wait("small-1 is running"), "and is there")
    time.sleep(4.5); check("ASKED start 2" not in proxy.news and "ASKED stop" not in proxy.news, "that is enough, and it stays although empty, as it is needed"); types(b, 5, "server small-1"); check(here(one, "Ann"), "anybody can go there")
    Player("Dan", 8, b, P + 3); Player("Eve", 9, b, P + 3); bots = one; bots.bots = 2; check(asked(proxy, "start 2"), "when that fills up too, the next"); two = Arena(P + 24, 12, 4); proxy.wait("small-2 is running"); bots.bots = 0
    b.players.pop(6); b.players.pop(7); b.players.pop(8); check(asked(proxy, "stop 2", 15), "an empty one is stopped when it is not needed any more"); two.stop(); time.sleep(4); check("ASKED stop 1" not in proxy.news and here(one, "Ann"), "but never one with somebody on it")
    one.stop(); check(until(lambda: any(p["name"] == "Ann" for s in servers.values() for p in s.players.values()), 20), "whoever is on one that dies is rescued")


def trouble(proxy, P):
    (servers, starter) = set_up(proxy, P, {"templates": {"small": {"ready": 1}, "typo": {}}, "startMinutes": 0.1}); a = servers["alpha"]; Player("Ann", 5, a, P + 3)
    proxy.write("shared/plugins/Astarter.json", {**starter, "fails": "no space left"}); proxy.start(); check(proxy.wait("the starter says: no space left"), "the log has what the starter says"); check("no template typo" in proxy.news, "and a template that it does not have"); time.sleep(5); check(proxy.news.count("no space left") == 1, "it is not tried again at once"); check(types(a, 5, "xscalerlist") == "[]", "nothing is left of it")
    proxy.listen(); proxy.write("shared/plugins/Astarter.json", starter); proxy.wait("reloaded plugin Astarter"); types(a, 5, "scaler start small"); check(asked(proxy, "start 1"), "an admin can have one"); check(asked(proxy, "stop 1", 20) and "it did not start" in proxy.wait("stopped small-1.*", 5)[0], "one that never comes up is given up")
    proxy.stop(); os.remove(starter["socket"]); proxy.write("shared/plugins/Astarter.json", '{ "enabled": false }'); proxy.start(); check(proxy.wait("the starter does not answer"), "without a starter, it says so"); time.sleep(4.5); check(proxy.news.count("does not answer") == 1, "once")


def duels(proxy, P):
    (servers, _) = set_up(proxy, P, {"templates": {"small": {"ready": 0}}}, duel={"template": "small", "answerSeconds": 3}); a, b = servers["alpha"], servers["bravo"]
    Player("^1Ann", 5, a, P + 3); bob = Player("Bob", 6, b, P + 3); Player("Bobby", 7, a, P + 3); Player("Cid", 8, a, P + 3); proxy.start(); proxy.wait("Cid.* on alpha")
    check("nobody here is called Zed" in types(a, 5, "duel Zed"), "a name that is not there"); check("several are called that" in types(a, 5, "duel Bo"), "one that fits two"); check("cannot challenge yourself" in types(a, 5, "duel ann"), "oneself"); check("nobody has challenged" in types(b, 6, "duel accept"), "nothing to accept")
    check("3 seconds to answer" in types(a, 5, "duel bob") and told(b, 6, "Ann challenges you to a duel on dome"), "a challenge, across servers"); types(b, 6, "duel decline"); check(told(a, 5, "Bob does not want to"), "turned down")
    types(a, 5, "duel bob"); time.sleep(3.5); check("nobody has challenged" in types(b, 6, "duel accept"), "one that has run out")
    check("no map rust for duels, only dome, courtyard, hangar" in types(a, 5, "duel bob rust") and "dome, courtyard" in types(a, 5, "duel maps"), "maps that there are, and not"); types(a, 5, "duel bob Hangar"); check(told(b, 6, "on hangar"), "a map of their choice"); types(b, 6, "duel accept"); check(told(a, 5, "Bob accepts") and asked(proxy, "start 1"), "accepted: a server starts"); check(types(a, 5, 'xduelhas {"id":"1005"}') == "true" and types(a, 5, 'xduelhas {"id":"1008"}') == "false", "others can ask who is in one"); check("in a duel already" in types(a, 8, "duel bob"), "nobody can have two")
    check(here(a, "^1Ann", "Bobby", "Cid"), "they play on meanwhile"); one = Arena(P + 22, 11, 2); check(here(one, "^1Ann", "Bob"), "then they go there together"); check(one.ran_maps == ["mp_hangar"], f"for a match from its beginning, on that map: {one.ran_maps}"); check(until(lambda: "alpha=True/5" in types(a, 8, "isopen") and "bravo=True/7" in types(a, 8, "isopen")), f"their slots are kept: {types(a, 8, 'isopen')}"); check("small-1=True/0" in types(a, 8, "isopen"), "and nobody else can come")
    r = types(a, 8, "server small-1"); check("full" in r and len(one.players) == 2, f"not even by asking: {r}"); one.over = True; check(here(a, "^1Ann", "Bobby", "Cid") and here(b, "Bob"), "when the match is over they are back where they were"); check(told(one, 5, r"drew, \d+ each") and told(a, 8, "drew"), "everybody there hears how it went")
    check(asked(proxy, "stop 1"), "and their server is stopped"); one.stop(); check(until(lambda: "alpha=True/5" in types(a, 8, "isopen") and "bravo=True/7" in types(a, 8, "isopen")), "nothing is kept any more")
    proxy.listen(); types(a, 5, "duel bob"); types(b, 6, "duel accept"); asked(proxy, "start 1"); types(a, 5, "duel leave"); check(told(b, 6, "Ann gave up") and asked(proxy, "stop 1"), "leaving while they wait ends it")
    proxy.listen(); types(a, 5, "duel bob"); types(b, 6, "duel accept"); asked(proxy, "start 1"); one.over = False; one.start(); here(one, "^1Ann", "Bob"); time.sleep(1); bob.leave(); one.players.pop(6, None); check(here(a, "^1Ann", "Bobby", "Cid"), "when one quits, the other is brought back"); check(asked(proxy, "stop 1"), "and the server stopped"); one.stop()


def again(proxy, P):
    fixed = {"alpha": Arena(P + 10, 1, 8), "bravo": Arena(P + 12, 2, 8), "ring": Arena(P + 14, 3, 2)}; (servers, _) = set_up(proxy, P, {"templates": {"small": {"ready": 1}}}, duel={"template": "", "servers": ["ring"]}, servers=fixed); a, ring = fixed["alpha"], fixed["ring"]
    Player("Ann", 5, a, P + 3); Player("Bob", 6, a, P + 3); Player("Cid", 7, a, P + 3); proxy.start(); asked(proxy, "start 1"); one = Arena(P + 22, 11, 2); proxy.wait("small-1 is running"); proxy.wait("Cid.* on alpha"); check("ring=False" in types(a, 7, "isopen"), "a server only for duels is closed to others"); r = types(a, 7, "version"), types(a, 5, "plugins"), types(a, 7, "plugins"); check(re.match(r"Plulocity \S+$", r[0]) and "plugins: Astarter, Calls, Duel, Scaler, ServerCommand" in r[1] and "not allowed" in r[2], f"the proxy's own commands: {r}"); r = types(a, 5, "version duel", nth=4), types(a, 7, "version duel"), types(a, 5, "version nothing"); check(re.match(r"Duel.* by Ayymoss \| Two players .* \| https://\S+ \| commands: /duel$", r[0]) and "not allowed" in r[1] and "no plugin called nothing" in r[2], f"and what it knows of a plugin: {r}")
    types(a, 5, "duel bob"); types(a, 6, "duel accept"); check(here(ring, "Ann", "Bob"), "a duel without the Scaler"); time.sleep(1); types(ring, 5, "duel cid"); proxy.stop(); proxy.start(); check(proxy.wait("Ann.* on ring") and "could not" not in proxy.news, "the proxy restarts under it")
    check(until(lambda: "small-1=False" in types(a, 7, "isopen")) and "ASKED start" not in proxy.news and "ASKED stop" not in proxy.news, "what was ready still is, and is still closed"); check(until(lambda: "alpha=True/5" in types(a, 7, "isopen")), f"their slots are kept again: {types(a, 7, 'isopen')}")
    source = open(os.path.join(HERE, "../../plugins/Duel/DuelPlugin.cs"), encoding="utf-8").read(); proxy.listen(); proxy.write("plugins/Duel.cs", source + "\n// changed\n"); check(proxy.wait("reloaded plugin Duel"), "the plugin is replaced under it"); time.sleep(1)
    check(here(ring, "Ann", "Bob"), "the duel goes on"); ring.over = True; check(here(a, "Ann", "Bob", "Cid"), "and they come back"); check(until(lambda: "ring=False" in types(a, 7, "isopen")), "the ring is closed again"); check(until(lambda: "alpha=True/5" in types(a, 7, "isopen")), "nothing is kept any more")


if __name__ == "__main__":
    only = sys.argv[2] if len(sys.argv) > 2 else None
    for i, part in enumerate(PARTS):
        if only not in (None, part): continue
        P = 26360 + i * 40; proxy = Proxy(sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy", P + 2); print("==", part)
        try: globals()[part](proxy, P)
        except Exception: print(proxy.said[-4000:]); raise
        finally:
            if failures: print(proxy.said[-3500:])
            proxy.close()
    finish()
