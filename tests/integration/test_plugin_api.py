"""What plugins can do, with simulated servers and players: test_plugin_api.py [FOLDER_OF_THE_PROXY [keeping]]

Each part can run at the same time as the others. What needs a real game is in test_api.py and test_scripts.py.
"""
import os, re, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *

PARTS = ["keeping"]; PART = sys.argv[2] if len(sys.argv) > 2 else None
if PART not in (None, *PARTS): sys.exit(f"there is no part {PART}")
SOURCE = sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"
def port(part): return 31000 + 40 * PARTS.index(part)
def install(proxy, name, body, settings="{}", **more): proxy.write(f"plugins/{name}.cs", plugin(name, body, **more)); proxy.write(f"shared/plugins/{name}.json", settings)
def types(server, number, line):
    """What is answered to someone who types a command."""
    before = len(server.told); server.typed.append(f"{number} {line}"); until(lambda: len(server.told) > before, 8); return server.told[-1][1] if len(server.told) > before else None


def keeping(proxy, P):
    """What a plugin saved is never lost without a word."""
    proxy.network("main", P + 3, {"a": Server(P + 10, 1)}); state = proxy.path("networks/main/state/plugins/Bans.json"); more = "public sealed record State(List<string> Banned);"
    body = lambda word: f'var state = context.LoadState<State>() ?? new([]); {say(chr(36) + chr(34) + word + " {state.Banned.Count} banned" + chr(34))} context.SaveState(new State([.. state.Banned, "x"]));'
    install(proxy, "Bans", body("first:"), more=more); proxy.start(); check(proxy.wait("first: 0 banned") and until(lambda: os.path.exists(state)), "nothing saved yet is no mistake"); proxy.stop()
    broken = '{ "banned": ["1", "2", "3"'; proxy.write("networks/main/state/plugins/Bans.json", broken); proxy.start(); time.sleep(.5)
    check(open(state).read() == broken and "Bans.json: " in proxy.news and "loaded plugin Bans" not in proxy.news, "a damaged file stops the plugin, and stays as it is"); check("listening" in proxy.news, "the network goes on")
    proxy.listen(); proxy.write("networks/main/state/plugins/Bans.json", '{ "banned": ["1", "2", "3"] }'); proxy.write("plugins/Bans.cs", plugin("Bans", body("mended:"), more=more)); check(proxy.wait("mended: 3 banned"), "once it is mended, all is there")
    # Another version wants something else of the same file.
    proxy.listen(); proxy.write("plugins/Bans.cs", plugin("Bans", 'var state = context.LoadState<State>(); context.SaveState(new State([]));' + say('"other"'), more="public sealed record State(Dictionary<string, int> Banned);")); check(proxy.wait("goes on as it was") and re.search(r"mended: \d banned", proxy.news) and "x" in open(state).read(), "a new version that cannot read it does not take over")
    proxy.listen(); proxy.write("networks/main/state/plugins/Bans.json", broken); proxy.write("plugins/Bans.cs", plugin("Bans", 'State state; try { state = context.LoadState<State>() ?? new([]); } catch (InvalidDataException) { state = new([]); } context.SaveState(state);' + say('"afresh"'), more=more)); proxy.wait("afresh"); kept = [f for f in os.listdir(os.path.dirname(state)) if ".damaged-" in f]
    check(len(kept) == 1 and open(os.path.join(os.path.dirname(state), kept[0])).read() == broken and kept[0] in proxy.news, f"one that goes on without it leaves a copy {kept}")
    install(proxy, "Many", '''await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() => { for (var n = 0; n < 40; n++) context.SaveState(new State([.. Enumerable.Repeat(i.ToString(), 200)])); }))); ''' + say('"saved " + context.LoadState<State>()!.Banned.Count'), more="public sealed record State(List<string> Banned);")
    source = open(proxy.path("plugins/Many.cs")).read().replace("override ValueTask StartAsync", "override async ValueTask StartAsync").replace("return ValueTask.CompletedTask;", ""); proxy.listen(); proxy.write("plugins/Many.cs", source); check(proxy.wait("saved 200", 15) and "could not load" not in proxy.news, "many saves at once" + proxy.news[-300:] * ("saved 200" not in proxy.news))


for part in PARTS:
    if PART not in (None, part): continue
    print("==", part, flush=True); proxy = Proxy(SOURCE, port(part) + 2)
    try: globals()[part](proxy, port(part))
    except Exception: print(proxy.said[-3000:]); raise
    finally: proxy.close()
finish()
