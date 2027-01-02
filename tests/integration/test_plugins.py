"""Plugins as .cs files, settings, and changing both while the proxy runs. Needs no game servers:

test_plugins.py [FOLDER_OF_THE_PROXY [loading|settings|reloading]]    each can run at the same time as the others
"""
import os, re, shutil, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *
import link

PARTS = ["loading", "settings", "reloading"]; PART = sys.argv[2] if len(sys.argv) > 2 else None; PORT = 27000 + 10 * [None, *PARTS].index(PART)
proxy = Proxy(sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy", PORT + 2); compiled = proxy.path("state/compiled"); alpha = Server(PORT + 5, 1)
proxy.network("main", PORT + 1, {"alpha": alpha})
def kept(): return sorted(f for f in os.listdir(compiled) if f.endswith(".dll"))
def install(name, text, settings="{}"): proxy.write(f"plugins/{name}", text); proxy.write(f"shared/plugins/{name.split('/')[0].removesuffix('.cs')}.json", settings)
def remove(name): proxy.remove(f"plugins/{name}"); proxy.remove(f"shared/plugins/{name.split('/')[0].removesuffix('.cs')}.json")
def again(): proxy.stop(); return proxy.start()


def loading():
    plain = again(); check("listening" in proxy.news, f"no plugins: {plain:.2f} s to start")
    install("Single.cs", plugin("Single", say('"started " + Name'), head="#!/usr/bin/env dotnet\n#:package Plulocity.Api@1.0.0\n#:property OutputType=Library\n"))
    install("Several/Main.cs", plugin("Several", say("Greeting.Text + new[] { 1, 2, 3 }.Sum()"))); proxy.write("plugins/Several/Greeting.cs", 'internal static class Greeting { public const string Text = "sum "; }\n')
    first = again(); check("started Single" in proxy.news and "loaded plugin Single" in proxy.news, "a file on its own, with lines for editors"); check("sum 6" in proxy.news, "a folder of files")
    before = kept(); check(len(before) == 2, f"both kept {before}")
    second = again(); check("started Single" in proxy.news and "sum 6" in proxy.news and second < plain + .5 and kept() == before, f"not compiled again: {first:.2f} s, then {second:.2f} s")
    install("Single.cs", plugin("Single", say('"changed"'))); again(); check("changed" in proxy.news and len(kept()) == 2, "but it is after a change, and the old one goes")

    install("Broken.cs", plugin("Broken", "context.Nonsense();\n        int x = \"text\";")); again()
    check(re.search(r"Broken\.cs cannot be used:\s+Broken\.cs\(10,17\): CS1061.*\n\s+Broken\.cs\(11,17\): CS0029", proxy.news) and "changed" in proxy.news and "sum 6" in proxy.news and "   at " not in proxy.news, "mistakes are shown by line, and the others go on"); remove("Broken.cs")
    install("Crash.cs", plugin("Crash", 'throw new InvalidOperationException("on purpose");')); again(); check(re.search(r"on purpose[\s\S]*Crash\.cs:line 10", proxy.news) and "changed" in proxy.news, "an error while starting says the line"); remove("Crash.cs")
    install("Core.cs", plugin("Core", "_ = typeof(Plulocity.Core.ProxyHost);")); again(); check("Core.cs(10," in proxy.news, "plugins cannot use the proxy's insides"); remove("Core.cs")
    # What admin tools ask of plugins.
    proxy.network("main", PORT + 1, {"alpha": alpha}, tools=f"127.0.0.1:{PORT + 7}")
    install("Points.cs", plugin("Points", '''context.Network.AddFunction("points.top", (sent, ct) => ValueTask.FromResult((byte[])[.. sent.Span, 1, 2]), forTools: true); context.Network.AddFunction("points.bad", (sent, ct) => throw new InvalidOperationException("no points yet"), forTools: true); context.Network.AddFunction("points.own", (sent, ct) => ValueTask.FromResult((byte[])[]));''')); again(); proxy.wait("admin tools can connect to")
    tool = link.Tool(("127.0.0.1", PORT + 7), "main", key=proxy.key); check(tool.command("", "x.points.top", b"ab") == (0, "", b"ab\1\2"), "a tool can ask a plugin"); check(tool.command("", "x.points.bad")[:2] == (1, "no points yet") and tool.command("", "x.nobody")[0] == 1, "and is told what went wrong"); check(tool.command("", "x.points.own")[:2] == (1, "no plugin of this network knows that command"), "what is only for plugins is not for tools")
    old = link.Tool(("127.0.0.1", PORT + 7), "main", key=proxy.key, speaks=0); check(old.command("", "x.points.top", b"ab")[0] == 0 and proxy.wait("test at .* may not fit this proxy: it speaks version 0") and proxy.said.count("may not fit") == 1, "a tool with another version of the link is served, and named in the log"); old.leaving = True; old.close()
    watcher = link.Tool(("127.0.0.1", PORT + 7), "main", role="read", key=proxy.key); check(watcher.command("", "x.points.top")[0] == 1, "one that may only watch cannot"); tool.leave(); watcher.leave(); remove("Points.cs")
    install("Generated.cs", plugin("Generated", 'LogFound(context.Logger, Words.Count("three little words"), JsonSerializer.Serialize(new Box(7), Known.Default.Box));', head="using System.Text.Json;\nusing System.Text.Json.Serialization;\nusing System.Text.RegularExpressions;\n",
        more="public sealed record Box(int Size);\n[JsonSerializable(typeof(Box))] internal sealed partial class Known : JsonSerializerContext;\n", members="""[GeneratedRegex("[a-z]+")] private static partial Regex Words { get; }
    [LoggerMessage(LogLevel.Information, "found {Number} and {Text}")] private static partial void LogFound(ILogger log, int number, string text);"""))
    again(); check('found 3 and {"Size":7}' in proxy.news, "code generators run, as in a build"); remove("Generated.cs")
    install("Part.cs", plugin("Part", head="#:include other.cs\n")); again(); check("includes other.cs. Files that belong together go in a folder" in proxy.news, "a file that is somewhere else is named"); remove("Part.cs")
    install("Needy.cs", plugin("Needy", head="#:package Some.Library@2.*\n")); again(); check("needs the package Some.Library" in proxy.news and "CS0" not in proxy.news, "a package that is not there is named"); remove("Needy.cs")
    proxy.write("plugins/Several.cs", plugin("Several", say('"twice"'))); os.makedirs(proxy.path("plugins/Empty")); install("Nothing.cs", "public class Nothing;\n"); install("Other.cs", plugin("Different")); proxy.write("shared/plugins/Ghost.json", "{}"); proxy.write("plugins/Idle.cs", plugin("Idle")); again(); time.sleep(1.2)
    check(all(w in proxy.news for w in ("ignoring", "no plugin in", "has no public class", "calls itself Different", "no plugin called Ghost", "the plugin Idle is installed", "sum 6")) and "twice" not in proxy.news, "a file beside a folder of its name, an empty folder, no plugin inside, another name, settings without a plugin, and a plugin without settings are pointed out")
    check(proxy.news.count("no plugin called Ghost") == 1, "but only once")
    for name in ("Nothing.cs", "Other.cs"): remove(name)
    for name in ("plugins/Several.cs", "plugins/Empty", "plugins/Idle.cs", "shared/plugins/Ghost.json"): proxy.remove(name)

    # A library: a plugin's file, compiled, is as good as any. It fails as a plugin, but is kept.
    install("Lib.cs", "namespace Lib; public static class Words { public static string Say() => \"from the library\"; }\n"); again(); library = [f for f in kept() if f.startswith("Lib-")]; remove("Lib.cs")
    install("User/User.cs", plugin("User", say("Lib.Words.Say()"), head="#:package Lib@1.0\n")); shutil.copy(os.path.join(compiled, library[0]), proxy.path("plugins/User/Lib.dll")); again(); check("from the library" in proxy.news, "a library in its folder"); remove("User/User.cs"); proxy.remove("plugins/User")
    proxy.stop(); shutil.rmtree(proxy.path("state")); open(proxy.path("state"), "w").close(); again(); check("changed" in proxy.news and "listening" in proxy.news, "it also works where nothing can be kept"); proxy.stop(); os.remove(proxy.path("state"))


def settings():
    source = plugin("Asks", 'var c = context.LoadConfig(new Config(3, ["a", "b"], new(1, 2), new Dictionary<string, int> { ["x"] = 1 })); ' + say('$"asks {c.Number} {string.Join("+", c.List)} {c.Inner.A}/{c.Inner.B} {string.Join("+", c.Map.Keys)}."'), more="public sealed record Config(int Number, IReadOnlyList<string> List, Inner Inner, IReadOnlyDictionary<string, int> Map);\npublic sealed record Inner(int A, int B);\n")
    install("Asks.cs", source); again(); check("asks 3 a+b 1/2 x." in proxy.news, "{} is the defaults")
    def now(text, expected, what): proxy.listen(); proxy.write("shared/plugins/Asks.json", text); check(proxy.wait(re.escape(expected)) and "reloaded plugin Asks" in proxy.news or proxy.wait("reloaded plugin Asks", 2) and expected in proxy.news, what + ("" if expected in proxy.news else proxy.news[-300:]))
    now('{ "number": 5, "inner": { "b": 9 }, /* why not */ "map": { "y": 1 }, }', "asks 5 a+b 1/9 y.", "what they leave out is as in the defaults, and changes take effect at once")
    now('{ "numbr": 5 }', "asks 3 a+b 1/2 x.", "a mistyped one is ignored"); check("has 'numbr', which is not a setting" in proxy.news, "but pointed out")
    proxy.listen(); proxy.write("shared/plugins/Asks.json", "{ half"); time.sleep(2); check("Asks.json: " in proxy.news and "stopped" not in proxy.news and "reloaded" not in proxy.news, "a broken file leaves it as it is")
    now('{ "list": [] }', "asks 3  1/2 x.", "until it is good again")
    proxy.listen(); proxy.write("networks/main/plugins/Asks.json", '{ "number": 8 }'); check(proxy.wait("asks 8 a[+]b 1/2 x[.]"), "the network's own file replaces the shared one as a whole")
    proxy.listen(); proxy.write("networks/main/plugins/Asks.json", '{ "enabled": false }'); check(proxy.wait("stopped plugin Asks"), "and can turn it off")
    proxy.listen(); proxy.remove("networks/main/plugins/Asks.json"); check(proxy.wait("asks 3  1/2 x[.]") and proxy.wait("loaded plugin Asks"), "without it, the shared one counts again"); remove("Asks.cs")


def reloading():
    hot = lambda word, extra="": plugin("Hot", f'''context.Network.AddCommand("hot", "test", async (call, ct) => await call.ReplyAsync("{word}", ct));
        context.Network.Subscribe<PlayerChat>((chat, ct) => {{ context.Logger.LogInformation("{{Text}}", "{word} heard " + chat.Text); return ValueTask.CompletedTask; }});
        _state = (context.LoadState<State>() ?? new(0)) with {{ }}; _context = context; stopping.Register(() => context.Logger.LogInformation("{{Text}}", "{word} is told to stop")); {extra}
        {say(f'"{word} runs, " + _state.Count + " before, " + context.Network.Players.Count + " on"')}''', more="public sealed record State(int Count);", members='''private State _state = new(0); private IPluginContext _context = null!;
    public override ValueTask StopAsync() { _context.SaveState(new State(_state.Count + 1)); return ValueTask.CompletedTask; }''')
    install("Hot.cs", hot("first")); install("Aaa.cs", plugin("Aaa", 'context.Network.Subscribe<PlayerChat>((chat, ct) => { context.Logger.LogInformation("{Text}", "aaa heard " + chat.Text); return ValueTask.CompletedTask; });'))
    # Says how many versions of the others are still in memory. Hears things last, by its name.
    install("Zcount.cs", plugin("Zcount", '''context.Network.Subscribe<PlayerChat>((chat, ct) => { for (var i = 0; i < 4; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            context.Logger.LogInformation("{Text}", "in memory: " + System.Runtime.Loader.AssemblyLoadContext.All.Count(a => a.Name == "Hot") + " of " + chat.Text); return ValueTask.CompletedTask; });'''))
    alpha.players.clear(); player = Player("Ann", 5, alpha, PORT + 1); again(); check(proxy.wait("Ann.* on alpha"), "someone is on"); time.sleep(.5); player.longest = 0
    def types(what): alpha.told.clear(); alpha.typed.append(f"5 {what}"); until(lambda: alpha.told, 3); return alpha.told[-1][1] if alpha.told else None
    def chats(text): proxy.listen(); alpha.typed.append(f"! 5 all {text}"); proxy.wait(rf"in memory: \d+ of {text}"); return proxy.news
    until(lambda: types("hot"), 4); check(types("hot") == "first", "its command works")
    proxy.listen(); began = time.time(); proxy.write("plugins/Hot.cs", hot("second")); check(proxy.wait("second runs, 1 before, 1 on") and proxy.wait("reloaded plugin Hot"), f"a changed file takes over, {time.time() - began:.1f} s later, with the state it kept and who is on")
    check("first is told to stop" in proxy.news and proxy.news.index("first is told to stop") < proxy.news.index("second runs"), "after the one before has stopped"); check(types("hot") == "second", "its command is the new one's")
    said = chats("hello"); check(said.count("heard hello") == 2 and "second heard hello" in said, "events come once, to the new one"); check(said.index("aaa heard") < said.index("second heard"), "and in the same order as before")
    proxy.listen(); proxy.write("plugins/Hot.cs", hot("third").replace("async (call", "async (cal")); check(proxy.wait("cannot be used") and proxy.wait("goes on as it was") and types("hot") == "second", "a mistake leaves the one before running")
    proxy.listen(); proxy.write("plugins/Hot.cs", hot("fourth", 'throw new InvalidOperationException("no");')); check(proxy.wait("could not load") and proxy.wait("goes on as it was") and types("hot") == "second", "and so does failing to start"); check(chats("again").count("heard again") == 2, "of which nothing is left behind")
    for i in range(6): proxy.listen(); proxy.write("plugins/Hot.cs", hot(f"round{i}")); proxy.wait("reloaded plugin Hot")
    check(types("hot") == "round5", "six more changes"); left = int(re.search(r"in memory: (\d+)", chats("count"))[1]); check(left <= 2, f"old versions leave memory: {left} there")
    proxy.listen(); proxy.write("plugins/Hot.cs", hot("same").replace('"hot"', '"cold"')); proxy.wait("reloaded plugin Hot"); check(types("cold") == "same" and "there is no command" in (types("hot") or ""), "a renamed command: the old one is gone, and says so")
    proxy.listen(); proxy.remove("plugins/Hot.cs"); check(proxy.wait("stopped plugin Hot") and "there is no command" in (types("cold") or ""), "a file taken away stops it")
    proxy.listen(); os.makedirs(proxy.path("plugins/Hot")); proxy.write("plugins/Hot/Part.cs", "internal static class Part { public const string Word = \"parts\"; }"); time.sleep(.3); proxy.write("plugins/Hot/Hot.cs", hot("folder", say("Part.Word"))); check(proxy.wait("folder runs") and proxy.wait("loaded plugin Hot") and "cannot be used" not in proxy.news, "one that is added starts, once all its files are there")
    check(player.gone is None and player.longest < 1 and not player.maps, f"the player noticed nothing of it: {player.longest:.2f} s without a packet at most"); player.leave()


try:
    for part in PARTS:
        if PART in (None, part): print("==", part); globals()[part]()
except Exception: print(proxy.news[-3000:]); raise
finally: proxy.close()
finish()
