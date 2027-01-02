"""What plugins can do, with simulated servers and players: test_plugin_api.py [FOLDER_OF_THE_PROXY [keeping|choosing|handlers|moving|consoles|scripts|leaving|calling|logs|muting|helping]]

Each part can run at the same time as the others. What needs a real game is in test_api.py and test_scripts.py.
"""
import os, re, socket, sys, threading, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *
import link
sys.stdout.reconfigure(errors="backslashreplace")

PARTS = ["keeping", "choosing", "handlers", "moving", "consoles", "scripts", "leaving", "calling", "logs", "muting", "helping"]; PART = sys.argv[2] if len(sys.argv) > 2 else None
if PART not in (None, *PARTS): sys.exit(f"there is no part {PART}")
SOURCE = sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"
# After those of test_networks.py, which has room for 51 parts before these, and before that of test_registration.py.
def port(part): return 32000 + 40 * PARTS.index(part)
def install(proxy, name, body, settings="{}", **more): proxy.write(f"plugins/{name}.cs", plugin(name, body, **more)); proxy.write(f"shared/plugins/{name}.json", settings)
class Door(Server):
    """Counts who logs in."""
    logins = 0
    def answer_query(self, p): self.logins += p.startswith(OOB + b"getchallenge")
def arrives(port):
    """Someone new, whose game asks to log in."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s: s.bind(("127.0.0.1", 0)); s.sendto(OOB + b"getchallenge 1", ("127.0.0.1", port)); time.sleep(.4)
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
    # A version that calls something by another name would read it as empty, and save that.
    old = '{ "banned": ["1", "2"], "note": "mine" }'; body = 'var state = context.LoadState<State>(); context.Logger.LogInformation("has {N}", state?.Names?.Count); '
    for name, text, more_ in (("Renamed", old, "public sealed record State(List<string> Names);"), ("Lacks", '{ "other": 1 }', "public sealed record State(List<string> Names, int Other = 0);"), ("Nulls", '{ "names": null }', "public sealed record State(List<string> Names);")):
        proxy.listen(); proxy.write(f"networks/main/state/plugins/{name}.json", text); install(proxy, name, body, more=more_); proxy.wait(f"plugin {name}"); time.sleep(.3); check(f"{name}.json: " in proxy.news and "has " not in proxy.news and open(proxy.path(f"networks/main/state/plugins/{name}.json")).read() == text, f"what does not fit is not taken for nothing: {name}")
    proxy.listen(); proxy.write("networks/main/state/plugins/Blind.json", old); install(proxy, "Blind", 'context.SaveState(new State(["x"])); context.SaveState(new State(["y"])); ' + say('"saved"'), more="public sealed record State(List<string> Names);"); proxy.wait("saved"); kept = [f for f in os.listdir(os.path.dirname(state)) if f.startswith("Blind.json.")]
    check(len(kept) == 1 and open(os.path.join(os.path.dirname(state), kept[0])).read() == old and "y" in open(proxy.path("networks/main/state/plugins/Blind.json")).read(), f"one that saves without a look leaves a copy, once {kept}")
    install(proxy, "Many", '''await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() => { for (var n = 0; n < 40; n++) context.SaveState(new State([.. Enumerable.Repeat(i.ToString(), 200)])); }))); ''' + say('"saved " + context.LoadState<State>()!.Banned.Count'), more="public sealed record State(List<string> Banned);")
    source = open(proxy.path("plugins/Many.cs")).read().replace("override ValueTask StartAsync", "override async ValueTask StartAsync").replace("return ValueTask.CompletedTask;", ""); proxy.listen(); proxy.write("plugins/Many.cs", source); check(proxy.wait("saved 200", 15) and "could not load" not in proxy.news, "many saves at once" + proxy.news[-300:] * ("saved 200" not in proxy.news))
    # What goes wrong while saving loses nothing.
    file = proxy.path("networks/main/state/plugins/Fails.json"); proxy.listen(); proxy.write("networks/main/state/plugins/Fails.json", old)
    install(proxy, "Fails", 'try { context.SaveState(new State(["x"])); } catch (Exception e) { context.Logger.LogInformation("not saved: {T}", e.GetType().Name); }', more='public sealed record State(List<string> Names) { public string Bad => throw new InvalidOperationException("on purpose"); }')
    check(proxy.wait("not saved: ") and open(file).read() == old and not [f for f in os.listdir(os.path.dirname(state)) if f.startswith("Fails.json.dam")], "if saving fails, what was there still is")
    # A new version saves in its own form and then fails, and one that has been stopped is still at it.
    form = lambda what: f"public sealed record State(List<string> {what});"; file = proxy.path("networks/main/state/plugins/Turns.json")
    first = 'var had = context.LoadState<State>() ?? new([]); context.Logger.LogInformation("first has {N}", had.Banned.Count); if (had.Banned.Count == 0) context.SaveState(new State(["1", "2"])); ' + """
        _ = Task.Run(async () => { await Task.Delay(-1, stopping).ContinueWith(_ => { }); await Task.Delay(700); try { context.SaveState(new State(["late"])); } catch (InvalidOperationException e) { context.Logger.LogInformation("too late: {M}", e.Message); } });"""
    proxy.listen(); install(proxy, "Turns", first, more=form("Banned")); proxy.wait("first has 0"); proxy.wait("loaded plugin Turns"); proxy.listen(); proxy.write("plugins/Turns.cs", plugin("Turns", 'context.SaveState(new State(["new"])); throw new InvalidOperationException("on purpose");', more=form("Names")))
    check(proxy.wait("Turns goes on as it was") and "first has 2" in proxy.news and '"2"' in open(file).read(), f"one whose new version fails after it has saved has its own back ({open(file).read()})")
    proxy.listen(); proxy.write("plugins/Turns.cs", plugin("Turns", 'context.SaveState(new State(["new"]));', more=form("Names"))); proxy.wait("reloaded plugin Turns"); time.sleep(1.5); check("too late: Turns has been stopped" in proxy.news and "new" in open(file).read() and "late" not in open(file).read(), f"one that has been stopped cannot save over its successor ({open(file).read()})")


def choosing(proxy, P):
    """Where someone new starts, when several plugins have a say."""
    a, b, c = servers = [Door(P + 10 + 2 * i, i + 1) for i in range(3)]; proxy.network("main", P + 3, dict(zip("abc", servers)), default="a", onlineMode=False)
    def where(): before = [s.logins for s in servers]; arrives(P + 3); return "".join(n for n, s, x in zip("abc", servers, before) if s.logins > x)
    choose = lambda name, order="Normal", more="": f'context.Network.AddServerChooser(who => {{ {more} return context.Network.FindServer("{name}"); }}, Plulocity.Api.HandlerOrder.{order});'
    proxy.start(); time.sleep(1.5); check(where() == "a", "without a plugin, on the default server")
    def now(name, body, what="loaded"): proxy.listen(); install(proxy, name, body); proxy.wait(f"{what} plugin {name}"); time.sleep(.2)
    now("Bbb", choose("b")); check(where() == "b", "where a plugin says"); now("Ccc", choose("c")); check(where() == "b", "the first answer counts, by the names of plugins"); now("Ccc", choose("c", "Early"), "reloaded"); check(where() == "c", "but one that is early comes first")
    c.players.update({900 + i: {"id": str(i), "name": f"P{i}", "address": "-"} for i in range(4)}); time.sleep(.8); check(where() == "b", "the next one is asked if there is no room"); c.players.clear(); time.sleep(.8); check(where() == "c", "and not once there is")
    now("Ccc", choose("c", "Early", 'if (who.Address.ToString() == "127.0.0.1") throw new InvalidOperationException("on purpose");'), "reloaded"); check(where() == "b" and "plugin Ccc failed to choose" in proxy.news, "or if it fails")
    now("Bbb", "context.Network.AddServerChooser(_ => null); " + choose("c") + "context.Network.AddServerChooser(_ => context.Network.FindServer(\"b\")).Dispose();", "reloaded"); check(where() == "c", "null leaves it to others, and what is disposed is not asked")
    # One that looks something up, and one that blocks. Anyone can have them asked without having logged in.
    looks = lambda how: f'context.Network.AddServerChooser(async (who, ct) => {{ await Task.Delay({how}, ct); return context.Network.FindServer("b"); }}, Plulocity.Api.HandlerOrder.First);'
    now("Ddd", looks(300)); before = b.logins; arrives(P + 3); check(b.logins == before + 1, "one can look something up first")
    proxy.listen(); install(proxy, "Ddd", 'context.Network.AddServerChooser(who => { context.Logger.LogInformation("asked"); Thread.Sleep(4000); return context.Network.FindServer("b"); }, Plulocity.Api.HandlerOrder.First);'); proxy.wait("reloaded plugin Ddd"); ann = Player("Ann", 5, a, P + 3); proxy.wait("Ann.* on a"); time.sleep(.5); ann.longest = 0; proxy.listen(); counts = [s.logins for s in servers]; began = time.time()
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.bind(("127.0.0.1", 0)); [s.sendto(OOB + b"getchallenge 1", ("127.0.0.1", P + 3)) for _ in range(3)]; until(lambda: a.logins > counts[0], 3); took = time.time() - began; time.sleep(.3)
        check(.8 < took < 1.8 and a.logins == counts[0] + 3 and [b.logins, c.logins] == counts[1:], f"one that blocks costs a newcomer a second, and then they start on the default server ({took:.1f} s, {a.logins - counts[0]})")
    check(proxy.news.count("asked") == 1, f"and it is asked once at a time for each of them ({proxy.news.count('asked')})"); check("plugin Ddd did not choose a server within 1 second" in proxy.news, "the log names it")
    # Somebody sends logins in the name of Ann, who plays.
    ann.longest = 0; end = time.time() + 4
    while time.time() < end: ann.sock.sendto(OOB + b"getchallenge 1", ann.to); time.sleep(.2)
    check(ann.longest < .6 and ann.gone is None and 5 in a.players, f"nor does a login in the name of somebody who plays hold them up ({ann.longest:.2f} s)")
    many = [socket.socket(socket.AF_INET, socket.SOCK_DGRAM) for _ in range(120)]; [(s.bind(("127.0.0.1", 0)), s.sendto(OOB + b"getchallenge 1", ("127.0.0.1", P + 3))) for s in many]; time.sleep(3); [s.close() for s in many]
    check(proxy.news.count("asked") <= 40, f"however many come, it is only asked so often at once ({proxy.news.count('asked')})"); check(ann.longest < .6, f"and whoever plays notices nothing ({ann.longest:.2f} s)")
    # One that never comes back, whatever it is told. It only stands in its own way.
    now("Ddd", 'context.Network.AddServerChooser(async (who, ct) => { await Task.Delay(-1); return null; }, Plulocity.Api.HandlerOrder.First);', "reloaded"); many = [socket.socket(socket.AF_INET, socket.SOCK_DGRAM) for _ in range(50)]; [(s.bind(("127.0.0.1", 0)), s.sendto(OOB + b"getchallenge 1", ("127.0.0.1", P + 3))) for s in many]; time.sleep(2.5); [s.close() for s in many]
    check(where() == "c" and "plugin Ddd still has 32 choices" in proxy.news, "one that never comes back is no longer asked, and the others are"); now("Ddd", choose("b", "First"), "reloaded"); check(where() == "b", "and once it is mended, it is again")


def handlers(proxy, P):
    """Who hears of what, in which order, and what a slow plugin holds up."""
    a, b = Server(P + 10, 1), Server(P + 12, 2); proxy.network("main", P + 3, {"a": a, "b": b}, default="a"); ann = Player("Ann", 5, a, P + 3)
    hears = lambda word, order: f'context.Network.Subscribe<PlayerChat>((e, ct) => {{ context.Logger.LogInformation("{word} heard {{T}}", e.Text); return ValueTask.CompletedTask; }}, Plulocity.Api.HandlerOrder.{order}); '
    install(proxy, "Aaa", hears("late", "Late") + hears("last", "Last")); install(proxy, "Mmm", hears("normal", "Normal")); install(proxy, "Zzz", hears("early", "Early") + hears("first", "First"))
    install(proxy, "Slow", """context.Network.Subscribe<PlayerChat>(async (e, ct) => { if (e.Text == "stuck") try { await Task.Delay(-1, ct); } catch (OperationCanceledException) { context.Logger.LogInformation("told to give up"); throw; } });
        context.Network.Subscribe<PlayerJoined>((e, ct) => { context.Logger.LogInformation("{N} is in", e.Player.Name); return ValueTask.CompletedTask; });
        context.Network.Subscribe<PlayerRestored>((e, ct) => { context.Logger.LogInformation("{N} is in", e.Player.Name); return ValueTask.CompletedTask; });
        context.Network.Subscribe<MatchStarted>(async (e, ct) => { var map = e.Server.Map; context.Logger.LogInformation("began {M}", map); await Task.Delay(3500, ct); context.Logger.LogInformation("done {M}", map); });
        context.Network.Subscribe<PlayerMoving>(async (e, ct) => { if (_how == "crash") throw new InvalidOperationException("on purpose"); if (_how == "hang") await Task.Delay(-1); });
        context.Network.Subscribe<PlayerChat>(e => context.Logger.LogInformation("plainly got {T}", e.Text)); context.Network.Subscribe<PlayerChat>(e => { if (e.Text == "wait") _ = Wait(); });
        async Task Wait() { var next = context.Network.WaitForAsync<MatchStarted>(m => m.Server.Map == "mp_later", TimeSpan.FromSeconds(6), stopping); context.Logger.LogInformation("waits"); context.Logger.LogInformation("came: {M}", (await next)?.Server.Map ?? "nothing"); }
        for (var i = 0; i < 1000; i++) context.Network.Subscribe<PlayerChat>(_ => context.Logger.LogInformation("still there")).Dispose();
        var once = context.Network.AddCommand("once", "test", async (call, ct) => await call.ReplyAsync("once", ct)); context.Network.AddCommand("end", "test", async (call, ct) => { once.Dispose(); await call.ReplyAsync("ended", ct); });
        context.Network.AddCommand("how", "test", async (call, ct) => { _how = call.Arguments[0]; await call.ReplyAsync("ok", ct); });
        context.Network.AddCommand("go", "test", async (call, ct) => await call.ReplyAsync(await call.Player.MoveToAsync(new(context.Network.FindServer(call.Arguments[0])!), null, ct) switch { Plulocity.Api.Players.NotMoved no => $"{no.Kind}: {no.Reason}", _ => "moved" }, ct));""", members='private volatile string _how = "";')
    proxy.start(); check(proxy.wait("Ann is in"), "someone is on"); time.sleep(.5)
    proxy.listen(); a.typed.append("! 5 all hello"); proxy.wait("last heard hello"); order = re.findall(r"(\w+) heard hello", proxy.news); check(order == ["first", "early", "normal", "late", "last"], f"in the order they asked for {order}")
    proxy.listen(); began = time.time(); a.typed += ["! 5 all stuck", "! 5 all after"]; check(proxy.wait("told to give up", 7) and 4.5 < time.time() - began < 6.5, f"a slow one is told to give up after 5 seconds ({time.time() - began:.1f})")
    check(proxy.wait("last heard after"), "and the others go on"); order = re.findall(r"last heard (\w+)", proxy.news); check(order == ["stuck", "after"] and "within 5 seconds" in proxy.news, f"what one player does comes in order {order}")
    proxy.listen(); a.map = "mp_next"; proxy.wait("began mp_next"); bob = Player("Bob", 6, a, P + 3); check(proxy.wait("Bob is in", 3) and "done mp_next" not in proxy.news, "a slow plugin does not hold up who is on that server")
    a.map = "mp_other"; check(proxy.wait("began mp_other", 6) and proxy.news.index("done mp_next") < proxy.news.index("began mp_other"), "but the next match waits for its turn")
    check("plainly got hello" in proxy.said and "still there" not in proxy.said, "a handler with nothing to wait for is simpler, and one that is disposed hears nothing")
    proxy.listen(); a.typed.append("! 5 all wait"); proxy.wait("waits"); a.map = "mp_later"; check(proxy.wait("came: mp_later", 8), "a plugin can wait for the next match"); proxy.listen(); a.typed.append("! 5 all wait"); check(proxy.wait("came: nothing", 8), "but not for ever")
    install(proxy, "Next", """context.Network.Subscribe<MatchStarted>(async (e, ct) => { if (e.Server.Map != "mp_one") return; var next = await context.Network.WaitForAsync<MatchStarted>(m => m.Server == e.Server, TimeSpan.FromSeconds(4), ct); context.Logger.LogInformation("then {M}", next?.Server.Map ?? "nothing"); });
        context.Network.Subscribe<ServerAdded>(async (e, ct) => { await Task.Delay(1500, ct); context.Logger.LogInformation("added {S}", e.Server.Name); }); context.Network.Subscribe<ServerUp>(e => context.Logger.LogInformation("up {S}", e.Server.Name));
        context.Network.AddCommand("add", "test", async (call, ct) => { await context.Network.AddServerAsync("c", System.Net.IPEndPoint.Parse(call.Arguments[0]), System.Net.IPEndPoint.Parse(call.Arguments[1])); await call.ReplyAsync("adds"); });"""); proxy.wait("loaded plugin Next"); time.sleep(4)
    proxy.listen(); b.map = "mp_one"; time.sleep(1); b.map = "mp_two"; check(proxy.wait("then mp_two", 6), "a handler can wait for the next event about the same server")
    c = Server(P + 14, 3); types(a, 5, f"add 127.0.0.1:{P + 14} 127.0.0.1:{P + 15}"); check(proxy.wait("up c") and "added c" in proxy.news and proxy.news.index("added c") < proxy.news.index("up c"), "a server is added before it is up, also for a slow plugin")
    proxy.listen(); install(proxy, "Forgot", 'context.Network.Subscribe<PlayerChat>(async e => await Task.Delay(1));'); check(proxy.wait("has to take a CancellationToken too"), "one that forgets the token is told so")
    types(a, 5, "how crash"); r = types(a, 5, "go b"); check(r.startswith("Refused: it could not be checked") and 5 in a.players and "Slow failed to handle PlayerMoving" in proxy.news, f"a plugin that fails to say whether someone may go refuses it ({r})")
    types(a, 5, "how hang"); r = types(a, 5, "go b"); check(r.startswith("Refused: ") and 5 in a.players, f"and so does one that does not answer ({r})"); types(a, 5, "how fine"); check(types(a, 5, "once") == "once" and types(a, 5, "end") == "ended" and "there is no command" in types(a, 5, "once"), "a command can be taken back")
    # What plugins answer is part of the event, and must not keep the proxy from letting go of it.
    install(proxy, "Refuses", """var on = true; context.Network.Subscribe<PlayerMoving>(e => { if (on) e.RefusedBecause = "no"; }); _ = context.Network.WaitForAsync<ServerRemoved>(_ => true, TimeSpan.FromMinutes(5), stopping);
        object Part(object of, string name) { const System.Reflection.BindingFlags any = (System.Reflection.BindingFlags)52; return of.GetType().GetFields(any).FirstOrDefault(f => f.Name.Contains(name))?.GetValue(of) ?? of.GetType().GetProperty(name, any)!.GetValue(of)!; }
        context.Network.AddCommand("many", "test", async (call, ct) => { for (var i = 0; i < 300; i++) await call.Player.MoveToAsync(new(context.Network.FindServer("b")!), null, ct); on = false; await Task.Delay(500); await call.ReplyAsync("kept " + ((System.Collections.ICollection)Part(Part(Part(context.Network, "services"), "Events"), "_last")).Count); });"""); proxy.wait("loaded plugin Refuses")
    r = types(a, 5, "many"); check(re.fullmatch(r"kept \d", r), f"nothing is left of 300 events that a plugin has answered ({r})")
    check(types(a, 5, "go b") == "moved" or until(lambda: 5 in b.players), "with nothing in the way they go")


def moving(proxy, P):
    """What comes of a move, and what players are told."""
    a, b, c = (Server(P + 10 + 2 * i, i + 1, 2 if i else 8) for i in range(3)); proxy.network("main", P + 3, {"a": a, "b": b, "c": c}, default="a"); ann, bob, cat = (Player(n, 5 + i, a, P + 3) for i, n in enumerate(("Ann", "Bob", "Cat")))
    install(proxy, "Moves", """var net = context.Network; IReservation? kept = null; string Say(NotMoved no) => $"{no.Kind}: {no.Reason}";
        net.AddCommand("go", "test", async (call, ct) => { MoveTarget to = call.Arguments[0] == "kept" ? new(kept!) : new(net.FindServer(call.Arguments[0])!); await Tell(call, await call.Player.MoveToAsync(to, cancellationToken: ct) switch { NotMoved no => Say(no), _ => "moved" }); });
        net.AddCommand("all", "test", async (call, ct) => { MoveTarget to = call.Arguments[0] == "kept" ? new(kept!) : new(net.FindServer(call.Arguments[0])!); await Tell(call, await net.MoveGroupAsync(net.Players, to, ct) switch { NotMoved no => Say(no), PartlyMoved => "partly", _ => "all moved" }); });
        net.AddCommand("keep", "test", async (call, ct) => { kept?.Dispose(); kept = net.FindServer(call.Arguments[0])!.Reserve(1, TimeSpan.FromMinutes(1)); await Tell(call, $"kept {kept?.Left}"); });
        net.AddCommand("close", "test", async (call, ct) => { net.FindServer(call.Arguments[0])!.IsOpen = false; await Tell(call, "closed"); });
        net.AddCommand("odd", "test", async (call, ct) => await Tell(call, "Zażółć “é” – ñ €5 Привет"));
        net.AddCommand("script", "test", async (call, ct) => { try { await call.Player.SendToScriptsAsync("x", "ł"); await Tell(call, "sent"); } catch (ArgumentException e) { await Tell(call, e.Message); } });
        async Task Tell(CommandCall call, string text) => await call.ReplyAsync(text);""", head="using Plulocity.Api.Players;\nusing Plulocity.Api.Servers;\n")
    proxy.start(); until(lambda: proxy.said.count("joined on a") + proxy.said.count("was already on a") == 3); time.sleep(.5); go = lambda where, who=5: types(a, who, f"go {where}")
    r = go("a"); check(r == "AlreadyThere: already on a", r); r = types(a, 5, "all b"); check(r.startswith("Full: b does not have room for 3"), r); types(a, 5, "keep b"); types(a, 6, "go b"); check(until(lambda: 6 in b.players), "one of two slots is free, and the other kept")
    r = go("b", 7); check(r == "Full: b: server is full", r); a.typed.append("7 go kept"); check(until(lambda: 7 in b.players), "into a slot that was kept"); r = go("kept"); check(r.startswith("Full: the slots reserved on b"), r)
    types(a, 5, "close c"); r = go("c"); check(r == "Closed: c is not taking players right now", r); c.stop(); time.sleep(1); check(proxy.wait("c is down"), "c is down"); r = go("c"); check(r == "Offline: c is offline", r)
    r = types(a, 5, "odd"); check(r == 'Zazólc "é" - ñ EUR5 ??????', f"what games do not have becomes what is closest ({r})"); r = types(a, 5, "script"); check("do not have the character 'l'" in r, f"but not for scripts, where it would be a mistake ({r})")


USES = "using Plulocity.Api.Players;\nusing Plulocity.Api.Servers;\nusing System.Text;\n"
def consoles(proxy, P):
    """The console and settings of a server, and what is known about it."""
    class Console(Server):
        hangs = True
        def ran(self, command):
            running.append((command, time.time()))
            if command.startswith(b"slow"): time.sleep(.6)
            if command.startswith(b"map "): raise LookupError("a map ended it", 2)
            if command.startswith(b"never"): self.hang_up(); return None
            if command == b"busy": raise LookupError("the game was busy")
            return b"done \xe9 " + command
    running = []; a, b = Console(P + 10, 1), Console(P + 12, 2, map="mp_b"); b.mod = "mods/own"; proxy.network("main", P + 3, {"a": a, "b": b}, default="a"); ann = Player("Ann", 5, a, P + 3)
    install(proxy, "Runs", """var net = context.Network;
        net.AddCommand("run", "test", async (call, ct) => { string said; try { said = await net.FindServer(call.Arguments[0])!.RunCommandAsync(string.Join(' ', call.Arguments.Skip(1)), call.Arguments[1] != "quiet") switch { CommandRan r => $"ran {r.IsBrokenOff} {r.Output ?? "-"}", CommandNotRun n => "not: " + n.Reason, CommandUnknown u => "unknown: " + u.Reason }; } catch (ArgumentException e) { said = e.Message; } await call.ReplyAsync(said); });
        net.AddCommand("dvar", "test", async (call, ct) => await call.ReplyAsync($"[{await call.Player.Server.GetDvarAsync(call.Arguments[0]) ?? "null"}]"));
        net.AddCommand("set", "test", async (call, ct) => { string said; try { said = $"{await call.Player.Server.SetDvarAsync(call.Arguments[0], call.Text[(call.Text.IndexOf(' ') + 1)..])}"; } catch (ArgumentException e) { said = e.Message; } await call.ReplyAsync(said); });
        net.AddCommand("two", "test", async (call, ct) => { var s = net.FindServer("b")!; await Task.WhenAll(s.RunCommandAsync("slow 1"), s.RunCommandAsync("slow 2")); await call.ReplyAsync("both"); });
        net.AddCommand("facts", "test", async (call, ct) => { var s = net.FindServer("b")!; await call.ReplyAsync($"{s.Address} {s.AgentAddress} {s.Mod} {s.IsWithoutAgent}"); });
        net.AddCommand("lines", "test", async (call, ct) => { var said = new List<string>(); foreach (var what in new Func<Task>[] { () => net.FindServer("b")!.GetDvarAsync("g_x\\n"), () => call.Player.SendToScriptsAsync("x\\n", "y"), () => { net.AddFunction("x\\n", (s, c) => default).Dispose(); return Task.CompletedTask; }, () => { net.AddCommand("x\\n", "x", (c, t) => default).Dispose(); return Task.CompletedTask; } }) try { await what(); said.Add("taken"); } catch (ArgumentException) { said.Add("refused"); } await call.ReplyAsync(string.Join(' ', said)); });
        net.AddCommand("text", "test", async (call, ct) => await call.ReplyAsync($"{call.Arguments.Count} [{call.Text}]"));""", head=USES)
    proxy.start(); proxy.wait("Ann.* on a"); time.sleep(.5); ask = lambda line: types(a, 5, line)
    r = ask("run b status"); check(r == "ran False done é status", f"a command runs, and its output comes back ({r})"); check("Plugin.Runs[0] runs on b: status" in re.sub(r"\[\d+\]", "[0]", proxy.said), "the log says which plugin it was"); r = ask("run b quiet"); check(r == "ran False -", r)
    ask("run b set rcon_password abc"); check("abc" not in [l for l in proxy.said.split("\n") if "runs on" in l][-1], "but not a password"); line = lambda: [l for l in proxy.said.split("\n") if "runs on" in l][-1].split("runs on b: ")[1]
    for typed, logged in (("seta sv_x abc", "seta sv_x ..."), ("say hi; g_privatekey abc; status", "say hi; g_privatekey ...; status"), ('sets a "x; y" z', "sets a ..."), ("login me abc", "login ..."), ("set sv_x", "set sv_x"), ("map mp_x", "map mp_x")): ask("run b " + typed); check(line() == logged, f"{typed!r} is {line()!r} in the log")
    r = ask("run b map mp_x"); check(r.startswith("ran True"), f"a map change breaks it off, and it ran all the same ({r})"); r = ask("run b busy"); check(r == "not: the game was busy", r)
    r = ask("run b never"); check(r.startswith("unknown: "), f"a connection that is lost meanwhile leaves it open whether it ran ({r})"); check(len([c for c, _ in running if c == b"never"]) == 1, "and it is not repeated"); r = ask("run b " + "x" * 1001); check(r.startswith("use one line of at most 1000"), r)
    until(lambda: len(b.lanes) > 1); time.sleep(1); ask("two"); at = [t for c, t in running if c.startswith(b"slow")]; check(len(at) == 2 and at[1] - at[0] > .5, "one at a time for each server")
    check(ask("dvar mapname") == "[mp_castle]" and ask("dvar nothing") == "[null]" and ask("dvar g_empty") == "[]", "settings are read, and one that is not there is told from an empty one"); r = ask("set g_gametype war now"); sent = link.unpack([m for m in a.asked_for if m.type == "dvar.set"][-1].body); check(r == "True" and (link.text(sent, 1), link.text(sent, 2)) == ("g_gametype", "war now"), f"and set ({r})"); r = ask("set bad;name 1"); check(r.startswith("use 1 to 127"), r); r = ask("lines"); check(r == "refused refused refused refused", f"a line that ends within a name is refused everywhere ({r})")
    r = ask("facts"); check(r == f"127.0.0.1:{P + 12} 127.0.0.1:{P + 13} mods/own False", f"what is known about a server ({r})")
    r = ask("text  hello   there \"you\" "); check(r == '3 [hello   there "you"]', f"what was typed, as it was typed ({r})"); check(ask("text") == "0 []", "or nothing")
    b.stop(); proxy.wait("b is down"); r = ask("run b status"); check(r == "not: the server is down", r)


def scripts(proxy, P):
    """Asking a game script, whose answer may come late, never, or in another order."""
    class Scripted(Server):
        def asked_script(self, number, channel, what, question):
            wait = {"late": 1.5, "slow": .5}.get(what.split(" ")[0], 0)
            if channel == "points" and question: threading.Timer(wait, self.script_answers, (question, f"{number}:{what}")).start()
            if what == "twice": threading.Timer(.1, self.script_answers, (question, "again")).start(); threading.Timer(.1, self.script_answers, (question + 1, "to none")).start()
    a = Scripted(P + 10, 1); proxy.network("main", P + 3, {"a": a}); ann = Player("Ann", 5, a, P + 3)
    install(proxy, "Asks", """var net = context.Network; var second = TimeSpan.FromSeconds(1);
        net.Subscribe<ScriptMessage>((m, ct) => { context.Logger.LogInformation("message on {C}", m.Channel); return ValueTask.CompletedTask; });
        net.AddCommand("ask", "test", async (call, ct) => await call.ReplyAsync(await call.Player.AskScriptsAsync("points", call.Text, second, ct) ?? "none"));
        net.AddCommand("all", "test", async (call, ct) => await call.ReplyAsync(await call.Player.Server.AskScriptsAsync("points", "all", second, ct) ?? "none"));
        net.AddCommand("two", "test", async (call, ct) => await call.ReplyAsync(string.Join(" ", await Task.WhenAll(call.Player.AskScriptsAsync("points", "slow", second, ct), call.Player.AskScriptsAsync("points", "quick", second, ct)))));
        net.AddCommand("long", "test", async (call, ct) => { try { await call.Player.AskScriptsAsync("points", new string('x', 1001), second, ct); } catch (ArgumentException e) { await call.ReplyAsync(e.Message); } });
        net.AddCommand("nobody", "test", async (call, ct) => await call.ReplyAsync(await call.Player.AskScriptsAsync("nobody", "", second, ct) ?? "none"));
        net.AddCommand("cancel", "test", async (call, ct) => { using var stop = new CancellationTokenSource(200); try { await call.Player.AskScriptsAsync("points", "late cancelled", TimeSpan.FromSeconds(9), stop.Token); } catch (OperationCanceledException) { await call.ReplyAsync("cancelled"); } });""", head=USES)
    proxy.start(); proxy.wait("Ann.* on a"); time.sleep(.5); ask = lambda line: types(a, 5, line)
    check(ask("ask how many") == "5:how many", "a script is asked, and answers"); check(ask("all") == "None:all", "also for the whole server"); check(ask("two") == "5:slow 5:quick", "each answer is for its own question")
    check(ask("ask late one") == "none", "nobody waits for ever"); before = ask("ask next"); time.sleep(1); check(before == "5:next" and ask("ask again") == "5:again", "and one that comes late is not taken for the next"); check(ask("ask twice") == "5:twice" and ask("ask after") == "5:after", "nor is one that comes twice, or to no question"); check(ask("nobody") == "none", "nor if no script listens"); r = ask("long"); check(r.startswith("use one line of at most 1000"), r)
    a.forgotten = []; check(ask("cancel") == "cancelled" and until(lambda: len(a.forgotten) == 1, 2), f"a server is told of a question that is taken back {a.forgotten}")
    a.script_says(5, "points", "by itself"); check(proxy.wait("message on points") and proxy.said.count("message on") == 1, "answers are no messages, and others still are")


def leaving(proxy, P):
    """Why somebody left."""
    a, b = Server(P + 10, 1, 9), Server(P + 12, 2, 9); b.mod = "mods/other"; proxy.network("main", P + 3, {"a": a, "b": b}, default="a"); names = ("Ann", "Bob", "Cat", "Dan", "Eve"); ann, bob, cat, dan, eve = (Player(n, 5 + i, a, P + 3) for i, n in enumerate(names))
    install(proxy, "Leaves", """context.Network.Subscribe<PlayerLeft>((e, ct) => { context.Logger.LogInformation("{P} is gone: {R}", e.Player.Name, e.Reason); return ValueTask.CompletedTask; });
        context.Network.AddCommand("kick", "test", async (call, ct) => await context.Network.Players.First(p => p.Name == call.Arguments[0]).DisconnectAsync("test", ct));
        context.Network.AddCommand("go", "test", async (call, ct) => { var name = call.Player.Name; context.Logger.LogInformation("{P} went: {R}", name, await call.Player.MoveToAsync(new(context.Network.FindServer("b")!)) switch { Moved m => $"again={m.HasToJoinAgain}", NotMoved n => n.Reason }); });""", head=USES)
    proxy.start(); until(lambda: proxy.said.count("already on a") == 5); time.sleep(.5)
    def go(player, number, why): player.quiet = True; a.why[number] = why; a.players.pop(number, None)
    a.typed.append("9 kick Bob"); go(ann, 5, 0); go(cat, 7, 1); go(dan, 8, 2)
    for name, why in (("Ann", "Quit"), ("Bob", "Kicked"), ("Cat", "LostConnection"), ("Dan", "Kicked")): check(proxy.wait(f"{name} is gone: {why}", 15), f"{name}: {why}" + str(re.findall(name + " is gone: .*", proxy.news)))
    a.typed.append("9 go"); check(proxy.wait("Eve went: again=True"), "a move to another mod says that they have to join again"); time.sleep(.5); eve.quiet = True; eve.sock.sendto(OOB + b"getchallenge 1", eve.to); check(proxy.wait("Eve is gone: JoiningAgain"), "and so does their leaving" + str(re.findall("Eve is gone: .*", proxy.news)))


def calling(proxy, P):
    """Plugins that work together, files of their own, and an address for tools that is there later than the proxy."""
    taken = socket.create_server(("127.0.0.1", P + 6)); proxy.network("main", P + 3, {"a": Server(P + 10, 1)}, tools=f"127.0.0.1:{P + 6}"); proxy.network("other", P + 4, {"a": Server(P + 14, 2)})
    install(proxy, "Party", """context.Network.AddFunction("party.of", (sent, ct) => ValueTask.FromResult(Encoding.UTF8.GetBytes("party of " + Encoding.UTF8.GetString(sent.Span)))); context.Network.AddFunction("party.bad", (sent, ct) => throw new InvalidOperationException("no parties")); context.Network.AddFunction("party.stuck", async (sent, ct) => { await Task.Delay(-1, CancellationToken.None); return []; });
        File.AppendAllText(Path.Combine(context.DataDirectory, "party.txt"), context.Network.Name);""", head=USES)
    install(proxy, "Zz", """_ = Task.Run(async () => { await Task.Delay(500); context.Logger.LogInformation("{A}", Encoding.UTF8.GetString(await context.Network.CallAsync("party.of", Encoding.UTF8.GetBytes("Ann")) ?? []));
        context.Logger.LogInformation("nobody: {A}", await context.Network.CallAsync("nobody.there", default) is null); try { await context.Network.CallAsync("party.bad", default); } catch (InvalidOperationException e) { context.Logger.LogInformation("{A}", e.Message); }
        try { context.Network.AddFunction("party.of", (s, c) => default); } catch (InvalidOperationException e) { context.Logger.LogInformation("{A}", e.Message); }
        var began = Environment.TickCount64; using var stop = new CancellationTokenSource(300); try { await context.Network.CallAsync("party.stuck", default, stop.Token); } catch (OperationCanceledException) { context.Logger.LogInformation("gave up {T}", Environment.TickCount64 - began < 1500); } });""", head=USES)
    proxy.start(); check(proxy.wait("party of Ann"), "one plugin calls another"); check(proxy.wait("nobody: True"), "one that is not there is no mistake"); check(proxy.wait("party.bad of the plugin Party failed: no parties"), "one that fails says why"); check(proxy.wait("party.of is taken by Party"), "a name is taken once"); check(proxy.wait("gave up True"), "whoever calls can give up, also if the other takes no notice")
    said = [open(proxy.path(f"networks/{n}/state/plugins/Party/party.txt")).read() for n in ("main", "other")]; check(said == ["main", "other"], f"each network has a folder of its own for files {said}")
    time.sleep(5.5); check(proxy.news.count("no admin tool can connect") == 1 and "admin tools can connect to" not in proxy.news, "an address for tools that cannot be used is said once"); taken.close(); check(proxy.wait("admin tools can connect to", 8), "and is used as soon as it can be"); link.Tool(("127.0.0.1", P + 6), "main", key=proxy.key).leave()


def logs(proxy, P):
    """The game's log goes to plugins that ask for it."""
    a = Server(P + 10, 1); proxy.network("main", P + 3, {"a": a}); all = 'context.Network.Subscribe<NetworkEvent>((e, ct) => { context.Logger.LogInformation("any {E}", e.GetType().Name); return ValueTask.CompletedTask; });'
    install(proxy, "Any", all); proxy.start(); time.sleep(1.5); a.log += b"  0:02 K;1;2\n"; time.sleep(.5)
    install(proxy, "Reads", 'context.Network.Subscribe<GameLogged>(async (e, ct) => { if (e.Line.EndsWith("wait")) await Task.Delay(1500, ct); context.Logger.LogInformation("{S} logged [{L}]", e.Server.Name, e.Line.Replace("\u00eb", "(e)")); });'); proxy.wait("loaded plugin Reads"); a.log += "  0:03 say;1;Zoë;hello\n".encode("latin-1")
    check(proxy.wait(r"a logged \[  0:03 say;1;Zo\(e\);hello\]"), "as the game wrote it"); check("K;1;2" not in proxy.said and "Before" not in proxy.said, "nothing from before it asked"); check("any GameLogged" not in proxy.said, "only to who asks for just that")
    proxy.listen(); a.log += b"wait\n" + b"".join(b"line %d\n" % i for i in range(5000)); a.map = "mp_other"; check(proxy.wait("any MatchStarted", 1.4), "a slow reader does not hold up other events"); proxy.wait(r"\[line 4999\]", 15); got = [int(n) for n in re.findall(r"\[line (\d+)\]", proxy.news)]
    check(got[-1:] == [4999] and got == sorted(got) and 4000 <= len(got) < 5000, f"and if there are too many, the oldest are left out ({len(got)})")


def helping(proxy, P):
    """Which commands there are, those of the same name, and those there are not."""
    a = Server(P + 10, 1, 8); proxy.network("main", P + 3, {"a": a}); command = lambda word, name="duel", more="": f'context.Network.AddCommand("{name}", "{word}", ["/{name} <who>", "/{name} now"], async (call, ct) => await call.ReplyAsync("{word} " + call.Text, ct){more});'
    install(proxy, "Duel", command("one on one")); install(proxy, "Rings", command("rings") + command("hidden", "secret", ', "rings.secret"') + "".join(command(f"number {i}", f"n{i}") for i in range(6)) + 'context.Network.AddPermissionSource((p, what) => p.Name == "Ann" ? true : null);'); proxy.write("shared/plugins/ServerCommand.json", "{}")
    Player("Ann", 5, a, P + 3); Player("Bob", 6, a, P + 3); proxy.start(); proxy.wait("Bob.* on a"); proxy.wait("Ann.* on a")
    def all(n, line, count): had = len(a.told); a.typed.append(f"{n} {line}"); until(lambda: len([1 for t in a.told[had:] if t[0] == n]) >= count, 5); time.sleep(.2); return [t for m, t in a.told[had:] if m == n]
    check(types(a, 5, "duel x") == "one on one x" and types(a, 5, "rings:duel x") == "rings x" and types(a, 5, "duel:duel x") == "one on one x" and types(a, 5, "DUEL:Duel x") == "one on one x", "two of one name: the first has it, and each can be named"); check("Rings has a command duel, and so has Duel, which came first. It is typed as /rings:duel" in proxy.said, "the log says so")
    registered = {link.text(m.fields, 1) for m in a.asked_for if m.type == "agent.register"}; check({"duel", "duel:duel", "rings:duel", "plulocity:help", "help", "version"} <= registered, f"servers know them: {sorted(registered)}")
    first = all(6, "help", 7); check(first[0] == "help, page 1 of 2: /help <page>, or /help <command>" and first[1] == "duel:duel - one on one" and len(first) == 7, f"a page of them: {first}"); second = all(6, "help 2", 5); check("page 2 of 2" in second[0] and not {*first[1:]} & {*second[1:]} and "servercommand:server" in second[-1], f"and the next: {second}")
    check(not any("secret" in l or "plugins" in l for l in first + second), "without those one cannot use"); mine = all(5, "help 1", 7) + all(5, "help 2", 7); check(any("rings:secret - hidden" == l for l in mine) and any("plulocity:plugins" in l for l in mine), "who may, sees them")
    check(all(6, "help rings:duel", 3) == ["/duel (rings:duel) - rings", "/duel <who>", "/duel now"], "one of them, by its full name"); r = all(6, "help duel", 1); check(r == ["several plugins have that: /help duel:duel, /help rings:duel"], f"or by its name, if that is enough: {r}"); r = all(6, "help /N0", 3); check(r[0] == "/n0 (rings:n0) - number 0", f"{r}")
    r = all(6, "help rings", 7); check("help rings, page 1 of 2" in r[0] and all(6, "help rings 2", 2)[1].startswith("rings:"), f"or all of a plugin: {r}"); check(all(6, "help secret", 1) == ["there is no command or plugin secret, or not for you"] and all(5, "help secret", 4)[-1] == "for the permission rings.secret", "a secret one is not told of")
    check(types(a, 6, "jiasaushdu now") == "there is no command /jiasaushdu. Type /help to see those there are", "one that nobody has"); check(types(a, 6, "duel:n0 x") == "there is no command /duel:n0. Type /help to see those there are", "nor the plugin")
    proxy.listen(); proxy.write("plugins/Duel.cs", plugin("Duel", command("one") + command("two"))); check(proxy.wait("has a command duel already") and proxy.wait("goes on as it was"), "one plugin cannot have two of a name")


def muting(proxy, P):
    """Whoever is muted stays so on other servers, and when the proxy starts over. Whether games go along with it is in test_muting.py."""
    a, b, c = (Server(P + 10 + 2 * i, i + 1, 9) for i in range(3)); c.mutes = False; proxy.network("main", P + 3, {"a": a, "b": b, "c": c}, default="a"); ann, bob, eve = (Player(n, 5 + i, a, P + 3) for i, n in enumerate(("Ann", "Bob", "Eve")))
    install(proxy, "Mutes", """context.Network.Subscribe<PlayerChat>((e, ct) => { context.Logger.LogInformation("{P} said {T}, muted {M}", e.Player.Name, e.Text, e.WasMuted); return ValueTask.CompletedTask; });
        context.Network.AddCommand("mute", "test", async (call, ct) => await call.ReplyAsync($"{await context.Network.Players.First(p => p.Name == call.Arguments[0]).SetMutedAsync(call.Arguments[1] == "on", ct) switch { Plulocity.Api.Players.MuteNotSet no => no.Kind.ToString(), _ => "True" }}"));
        context.Network.AddCommand("can", "test", async (call, ct) => await call.ReplyAsync(string.Join(" ", context.Network.Servers.OrderBy(s => s.Name).Select(s => s.CanMute))));
        context.Network.AddCommand("who", "test", async (call, ct) => await call.ReplyAsync("muted: " + string.Join(" ", context.Network.Players.Where(p => p.IsMuted).Select(p => p.Name))));
        context.Network.AddCommand("go", "test", async (call, ct) => await context.Network.Players.First(p => p.Name == call.Arguments[0]).MoveToAsync(new(context.Network.FindServer(call.Arguments[1])!), null, ct));""")
    on = lambda: proxy.wait("Eve.* on a") and until(lambda: proxy.news.count(" (100") >= 3) and time.sleep(.5); proxy.start(); on(); ask = lambda line: types(a, 7, line)
    check(ask("mute Ann on") == "True" and a.players[5].get("muted") and ask("who") == "muted: Ann", "a server is told to mute somebody"); a.typed += ["! 5 all quiet", "! 6 all loud"]; check(proxy.wait("Ann said quiet, muted True") and proxy.wait("Bob said loud, muted False"), "plugins still hear them, and that nobody else did")
    a.typed.append("7 go Ann b"); check(until(lambda: b.players.get(5, {}).get("muted")), "it goes with them to another server"); proxy.stop(); proxy.start(); on(); check(ask("who") == "muted: Ann" and b.players[5].get("muted"), "and stays when the proxy starts over")
    check(ask("mute Ann off") == "True" and not b.players[5].get("muted") and ask("who") == "muted: ", "until it is taken back"); a.typed.append("7 go Bob c"); until(lambda: 6 in c.players); time.sleep(.3); check(ask("mute Bob on") == "CannotMute" and ask("can") == "True True False", "a server that cannot says so")
    proxy.listen(); ask("mute Eve on"); a.typed.append("7 go Eve c"); check(proxy.wait("Eve .* is muted, but c cannot do that") and until(lambda: 7 in c.players), "somebody who is muted comes to a server that cannot do it, and the log says so"); time.sleep(4); check(proxy.news.count("is muted, but c") == 1, "once")
    c.mutes = True; c.says_again(); check(until(lambda: c.players.get(7, {}).get("muted"), 5), "a server that finds out later that it can says so, and does it")


for part in PARTS:
    if PART not in (None, part): continue
    print("==", part, flush=True); proxy = Proxy(SOURCE, port(part) + 2)
    try: globals()[part](proxy, port(part))
    except Exception: print(proxy.said[-3000:]); raise
    finally: os.environ.get("SHOW") and print(proxy.said); proxy.close()
finish()
