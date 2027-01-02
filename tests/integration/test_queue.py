"""The Queue plugin, and what /server makes of it, with simulated servers and players: test_queue.py [FOLDER_OF_THE_PROXY [lines|slots|fails|servers|away|again|others|keeps]]

Each part can run at the same time as the others. The plugins are taken from their source, not from the built proxy.
"""
import json, os, re, shutil, socket, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *
sys.stdout.reconfigure(errors="backslashreplace")

PARTS = ["lines", "slots", "fails", "servers", "away", "again", "others", "keeps"]; PART = sys.argv[2] if len(sys.argv) > 2 else None
if PART not in (None, *PARTS): sys.exit(f"there is no part {PART}")
SOURCE = sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"
PLUGINS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "plugins")
def port(part): return 26120 + 12 * PARTS.index(part)
def source(name): return open(os.path.join(PLUGINS, name, f"{name}Plugin.cs"), encoding="utf-8").read()

# Stands in for a duel and a scaler, and does what an admin or another plugin would.
KIT = plugin("Kit", """var net = context.Network; var duels = new HashSet<string>(); string how = "", on = ""; IGameServer Server(CommandCall call) => net.FindServer(call.Arguments[0])!;
        net.AddPermissionSource((player, what) => what == "queue.priority" && player.Name.StartsWith("Vip") ? true : null);
        void Add(string name, Func<CommandCall, ValueTask<string>> what) => net.AddCommand(name, "test", async (call, ct) => await call.ReplyAsync("= " + await what(call), ct));
        Add("go", async call => await call.Player.MoveToAsync(new(Server(call))) is NotMoved no ? no.Kind.ToString() : "moved");
        Add("free", async call => Server(call).FreeSlots.ToString());
        Add("open", async call => { Server(call).IsOpen = call.Arguments[1] == "yes"; return "ok"; });
        Add("remove", async call => (await net.RemoveServerAsync(Server(call))).ToString());
        Add("duel", async call => duels.Remove(call.Arguments[0]) ? "over" : duels.Add(call.Arguments[0]).ToString());
        Add("how", async call => { how = call.Arguments[0]; on = call.Arguments.ElementAtOrDefault(1) ?? ""; return "ok"; });
        Add("call", async call => Encoding.UTF8.GetString(await net.CallAsync("queue.join", JsonSerializer.SerializeToUtf8Bytes(new { id = call.Arguments[0], server = call.Arguments[1] })) ?? "nobody"u8.ToArray()));
        net.AddFunction("duel.has", async (sent, ct) => how == "broken" ? throw new InvalidOperationException("broken") : JsonSerializer.SerializeToUtf8Bytes(duels.Contains(JsonNode.Parse(sent.Span)!["id"]!.ToString())));
        net.AddFunction("scaler.list", async (sent, ct) => JsonSerializer.SerializeToUtf8Bytes(new[] { new { name = "c", template = "x", isPrivate = how == "private", isTaken = false } }));
        net.Subscribe<PlayerMoving>(async (e, ct) => { if (e.Player.Name != on) return; if (how == "slow") await Task.Delay(2000, ct); if (how == "refuse") e.RefusedBecause = "not you"; });""",
    head="#pragma warning disable CS1998\nusing System.Text;\nusing System.Text.Json;\nusing System.Text.Json.Nodes;\nusing Plulocity.Api.Players;\nusing Plulocity.Api.Servers;\n")


class Choosy(Server):
    """Says no to some who are moved here, or keeps some from going."""
    turns_away, holds, tries = (), (), 0
    def answer(self, command, m):
        if command == "import":
            self.tries += 1; n, p = json.loads(link.one(m.fields, 2, b""))
            if p["name"] in self.turns_away: raise LookupError("no such luck")
        if command == "copy" and link.text(m.fields, 1) in self.holds: raise LookupError("client is still loading")
        return super().answer(command, m)
    def reply(self, game, p, sender):
        if p.startswith(OOB + b"getchallenge"): self.logins = getattr(self, "logins", 0) + 1; return self.send(game, OOB + b"challengeResponse 1", sender)
        super().reply(game, p, sender)


class World:
    """A hub with room for all, and two small servers that are full of people who do not play through the proxy. In Call of Duty 4, where servers say whose id is certain."""
    def __init__(self, proxy, P, names, slots=2, config="{}", change=lambda s: s, queue=True):
        self.proxy, self.P = proxy, P; self.a, self.b, self.c = self.servers = [Choosy(P + 4 + 2 * i, i + 1, slots if i else 16, map=f"mp_{i}") for i in range(3)]; self.names = dict(zip("abc", self.servers)); self.people = {}
        proxy.network("main", P + 3, self.names, game="cod4x", default="a"); shutil.rmtree(os.path.join(proxy.folder, "plugins", "ServerCommand")); self.install("ServerCommand", source("ServerCommand")); self.install("Kit", KIT); self.code = change(source("Queue"))
        if queue: self.install("Queue", self.code, config)
        for s in (self.b, self.c): self.fill(s)
        for i, name in enumerate(names): self.comes(name, 5 + i)
        proxy.start(); check(until(lambda: all(re.search(rf"{n} \(\d+\) was already on a", proxy.news) for n in names), 15), "all are on")
    def install(self, name, text, settings="{}"): self.proxy.write(f"plugins/{name}.cs", text); self.proxy.write(f"shared/plugins/{name}.json", settings)
    def comes(self, name, number, server=None, certain=True, id=None):
        """All at once, as the server says who is on as soon as they are."""
        on = server or self.a
        with on.lock: player = self.people[name] = Player(name, number, on, self.P + 3); on.players[number].update(confirmed=certain, id=str(id or 1000 + number))
    def arrives(self, name, number, server=None, certain=True, id=None): self.proxy.listen(); self.comes(name, number, server, certain, id); check(self.proxy.wait(rf"{name} \(\d+\) (joined|was already) on"), f"{name} comes")
    def goes(self, name):
        """Quits, which the proxy notices some seconds later."""
        player = self.people[name]; self.proxy.listen(); player.quiet = True; [s.players.pop(player.number, None) for s in self.servers]; check(self.proxy.wait(rf"{name} \(\d+\) left", 12), f"{name} leaves")
    def fill(self, server):
        for n in [n for n in range(900, 920) if n not in server.players][:server.slots - len(server.players)]: server.players[n] = {"id": str(n), "name": f"Filler{n}", "address": "-"}
    def frees(self, server, count=1): [server.players.pop(n) for n in [n for n in server.players if n >= 900][:count]]
    def where(self, name): return "".join(n for n, s in self.names.items() if self.people[name].number in s.players)
    def told(self, name): return [text for s in self.servers for n, text in list(s.told) if n == self.people[name].number]
    def types(self, name, line, answer=None):
        """What they are answered, not counting what comes by itself."""
        number = self.people[name].number; server = self.names[self.where(name)]; before = len(server.told); server.typed.append(f"{number} {line}")
        fits = answer or ("^= " if line.split()[0] not in ("queue", "server") else "in line|room for you|no server|already on|offline|not taking|full|type /queue|is starting")
        found = until(lambda: [t for n, t in server.told[before:] if n == number and re.search(fits, t)]); return found[0].removeprefix("= ") if found else None
    def free(self, server, who=None): return self.types(who or next(iter(self.people)), f"free {server}")
    def line(self, *names, server="b"):
        for i, name in enumerate(names): said = self.types(name, f"queue {server}"); check(said and said.startswith(f"you are number {i + 1} in line for {server}"), f"{name} waits for {server} ({said})")
    def place(self, name): return (re.findall(r"number (\d+)", self.types(name, "queue") or "") or [None])[0]
    def kept_free(self, server, count, what): check(until(lambda: self.free(server) == str(count)), f"no slot of {server} stays reserved {what} ({self.free(server)} free)")


def lines(proxy, P):
    """Who waits where, and what they are told."""
    w = World(proxy, P, ["Ann", "Bob", "Cat", "Vip", "Vipera", "Dan"], config='{ "mostWaiting": 4 }')
    check((w.types("Ann", "queue") or "").startswith("nobody is in line") and w.types("Ann", "queue leave") == "you are not in line", "nobody waits yet")
    check([w.types("Ann", "queue " + s) for s in ("x", "a")] == ["no server called x", "you are already on a"], "only for another server"); w.line("Ann", "Bob"); check((w.types("Ann", "queue b") or "").startswith("you are number 1 in"), "asking twice changes nothing")
    w.line("Cat", server="c"); check(w.types("Dan", "queue") == "in line: b 2, c 1" and w.types("Bob", "queue B") and w.types("Bob", "queue") == "you are number 2 of 2 in line for b", "who asks is told where they are, or how many wait")
    said = w.types("Cat", "queue b"); check(said.startswith("you are number 3") and w.types("Dan", "queue") == "in line: b 3", f"one place for each, so the other one is gone ({said})")
    said = w.types("Vip", "queue b"); check(said.startswith("you are number 1 in"), f"with priority, ahead of those without ({said})"); check(until(lambda: [w.told(n)[-1:] for n in ("Ann", "Bob")] == [["you are number 2 in line for b"], ["you are number 3 in line for b"]]), "who are told"); time.sleep(.3); check("you are number 4 in line for b" not in w.told("Cat"), "but not beyond the third")
    said = w.types("Dan", "queue b"); check(said == "the line for b is full", f"there is a limit ({said})"); check(w.types("Cat", "queue leave") == "you are no longer in line for b" and w.types("Cat", "queue").startswith("in line: b 3"), "one can leave")
    said = w.types("Vipera", "queue b"); check(said.startswith("you are number 2 in"), f"but behind others with priority ({said})"); before = len(w.told("Vip")); w.types("Ann", "queue leave"); check(until(lambda: w.told("Bob")[-1] == "you are number 3 in line for b") and len(w.told("Vip")) == before, "a place is told only if it changes")
    for name in ("Vip", "Vipera", "Bob"): w.types(name, "queue leave")
    check(until(lambda: w.types("Ann", "queue").startswith("nobody is in line")), "all have left"); w.frees(w.b); until(lambda: w.free("b") == "1"); said = w.types("Ann", "queue b"); check(said == "b has room for you, moving you now" and until(lambda: w.where("Ann") == "b"), f"with room there is nothing to wait for ({said})"); check(w.told("Ann").count(said) == 1, "which is said once")


def slots(proxy, P):
    """A slot goes to the first in line, and to nobody else."""
    w = World(proxy, P, ["Zed", "Ann", "Bob", "Cat", "Dan", "Eve", "Fay"], slots=4); w.line("Ann", "Bob", "Cat", "Dan", "Eve")
    check(w.types("Zed", "go b") == "Full", "nobody gets in"); w.types("Zed", "how slow Ann"); w.frees(w.b); check(until(lambda: "b has room for you, moving you now" in w.told("Ann")), "a slot is free, and the first in line is called")
    check(w.free("b", "Zed") == "0" and w.types("Zed", "go b") == "Full" and w.where("Ann") == "a", "it is theirs while they are on their way"); check(until(lambda: w.where("Ann") == "b") and until(lambda: w.told("Bob")[-1] == "you are number 1 in line for b"), "they are moved, and the next are told"); w.types("Zed", "how none"); w.kept_free("b", 0, "")
    # Someone is at the door at the very moment.
    for name in ("Bob", "Cat"):
        w.a.typed += ["5 go b"] * 5; w.frees(w.b); w.a.typed += ["5 go b"] * 20; check(until(lambda: w.where(name) == "b") and w.where("Zed") == "a", f"{name} gets it, and not who tries all the time")
    w.frees(w.b); check(until(lambda: w.where("Dan") == "b"), "the next one"); check(w.types("Eve", "queue") == "you are number 1 of 1 in line for b", "one is left")
    # Several at once.
    w.line("Fay", "Zed", server="c"); w.arrives("Gus", 20); said = w.types("Gus", "queue c"); w.frees(w.c, 2); check(until(lambda: w.where("Fay") + w.where("Zed") == "cc") and w.where("Gus") == "a", f"two slots are for the first two ({said})"); time.sleep(.5); check(w.place("Gus") == "1", "and the third waits on")
    w.frees(w.c, 2); check(until(lambda: w.where("Gus") == "c"), "until there is room"); w.kept_free("c", 1, "once nobody waits")
    # Someone new, for whom a plugin chose that server.
    w.install("Sends", plugin("Sends", 'context.Network.AddServerChooser(_ => context.Network.FindServer("b"));')); proxy.wait("loaded plugin Sends"); w.types("Eve", "how slow Eve"); before = getattr(w.b, "logins", 0); gone = w.people["Ann"]; gone.quiet = True; w.b.players.pop(gone.number)
    for _ in range(40):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s: s.bind(("127.0.0.1", 0)); s.sendto(OOB + b"getchallenge 1", ("127.0.0.1", P + 3)); time.sleep(.1)
        if w.where("Eve") == "b": break
    check(until(lambda: w.where("Eve") == "b", 15) and getattr(w.b, "logins", 0) == before, f"nor does someone new take it ({getattr(w.b, 'logins', 0) - before})")


def fails(proxy, P):
    """Somebody cannot be moved. Others are not to wait for them, nor the slot."""
    w = World(proxy, P, ["Ann", "Bob", "Cat", "Dan", "Eve"], slots=3); w.line("Ann", "Bob", "Cat")
    w.types("Dan", "how refuse Ann"); w.frees(w.b); check(until(lambda: w.where("Bob") == "b") and w.where("Ann") == "a", "a plugin refuses the first, so the next one goes"); check(until(lambda: "you are out of line for b: not you" in w.told("Ann")) and w.place("Ann") is None, "who is refused is out of line, and told why")
    # Loading, for a while.
    w.types("Dan", "how none"); w.a.holds = ("7",); w.types("Ann", "queue b"); w.frees(w.b); check(until(lambda: w.where("Ann") == "b") and w.where("Cat") == "a", "someone who is still loading is passed over"); check(w.place("Cat") == "1" and any("You keep your place" in t for t in w.told("Cat")), "but keeps their place"); w.frees(w.b); time.sleep(1); check(until(lambda: w.free("b", "Dan") == "1"), "a slot that they cannot take is not reserved all the time")
    w.a.holds = (); check(until(lambda: w.where("Cat") == "b", 10), "and goes once they can"); check(sum("moving you now" in t for t in w.told("Cat")) == 1, "having been called once")
    # The server turns somebody away.
    w.c.turns_away = ("Dan",); w.line("Dan", "Eve", server="c"); w.frees(w.c); check(until(lambda: w.where("Eve") == "c"), "one whom the server turns away does not hold up the next either"); w.frees(w.c); check(until(lambda: any("you are out of line for c: " in t for t in w.told("Dan")), 20) and w.c.tries == 4, f"after three tries they are out ({w.c.tries})"); w.kept_free("c", 1, "for them")
    # They give up, or quit, while they are being moved.
    w.arrives("Fay", 20); w.fill(w.c); until(lambda: w.free("c", "Fay") == "0"); w.line("Fay", server="c"); w.types("Dan", "how slow Fay"); w.frees(w.c); until(lambda: any("moving you now" in t for t in w.told("Fay"))); check(w.types("Fay", "queue leave") == "you are no longer in line for c", "one leaves the line on their way"); w.kept_free("c", 1, "for who has left the line"); time.sleep(2.5); check(w.where("Fay") == "a", "and stays where they were")
    w.fill(w.c); until(lambda: w.free("c", "Dan") == "0"); w.line("Fay", server="c"); w.frees(w.c); until(lambda: sum("moving you now" in t for t in w.told("Fay")) == 2); w.goes("Fay"); w.people.pop("Fay"); check(until(lambda: w.free("c", "Dan") == "1"), "nor does a slot stay reserved for who has quit")


def servers(proxy, P):
    """The server that people wait for goes away, for a while or for good."""
    w = World(proxy, P, ["Ann", "Bob", "Cat"]); w.line("Ann", "Bob"); w.line("Cat", server="c")
    proxy.listen(); w.b.stop(); check(proxy.wait("b is down", 12), "it goes down"); check(w.place("Bob") == "2", "the line stays"); check((w.types("Cat", "queue b") or "") == "b is offline" and w.place("Cat") == "1", "nobody else can wait for it, and keeps the place they have")
    w.b.start(); w.fill(w.b); check(proxy.wait("b is (back|up)", 15) or until(lambda: w.types("Cat", "go b") == "Full", 10), "it is back"); time.sleep(1)
    if w.where("Ann") == "a": w.frees(w.b)
    check(until(lambda: w.where("Ann") == "b", 15), "and the first in line gets there"); check(w.place("Bob") == "1", "the next is first")
    w.types("Cat", "open b no"); w.frees(w.b); check(until(lambda: w.types("Cat", "free b") == "1") and w.where("Bob") == "a", "nobody is moved to a closed server, and no slot kept"); check("not taking players" in w.types("Cat", "queue b"), "nor can one wait for it"); w.types("Cat", "open b yes"); check(until(lambda: w.where("Bob") == "b"), "once it is open they are")
    check(w.types("Ann", "remove c") == "True" and until(lambda: "c is gone, and the line for it too" in w.told("Cat")), "one that is removed has no line any more"); check((w.types("Cat", "queue") or "").startswith("nobody is in line"), "and nobody in it")


def away(proxy, P):
    """Someone leaves the network, and is back soon or not."""
    w = World(proxy, P, ["Zed", "Ann", "Bob", "Cat"], change=lambda s: s.replace("LongestAway = TimeSpan.FromMinutes(2)", "LongestAway = TimeSpan.FromSeconds(25)")); check("FromSeconds(25)" in w.code, "two minutes are shorter here"); w.line("Ann", "Bob", "Cat")
    w.goes("Ann"); check(w.types("Zed", "queue") == "in line: b 3" and w.place("Bob") == "2", "someone who has just left keeps their place"); w.arrives("Ann", 30)
    check(w.place("Ann") is None, "which is not for somebody else of that name"); w.goes("Ann"); w.arrives("Ann", 31, id=1006); check(until(lambda: w.place("Ann") == "1"), "they are back with the same id, as somebody new to plugins, and still first")
    w.frees(w.b); check(until(lambda: w.where("Ann") == "b") and w.where("Bob") == "a", "so the slot is theirs")
    w.goes("Bob"); w.frees(w.b); check(until(lambda: w.where("Cat") == "b"), "while one is away, the next goes first"); check(w.types("Zed", "queue") == "in line: b 1", "who is away still waits"); check(until(lambda: w.types("Zed", "queue").startswith("nobody is in line"), 30), "but not for long"); w.arrives("Bob", 32, id=1007); check(w.place("Bob") is None, "and has no place any more")
    # Whoever goes there without the line.
    w.fill(w.c); w.line("Zed", server="c"); w.types("Zed", "go b"); check(w.place("Zed") == "1", "elsewhere they wait on"); w.a.holds = ("5",); w.frees(w.c); time.sleep(.5); w.a.holds = (); check(until(lambda: w.where("Zed") == "c", 12) and until(lambda: w.types("Zed", "queue").startswith("nobody is in line")), "who is there does not wait any more")
    # An id that anyone can claim.
    w.arrives("Eve", 40, certain=False); w.fill(w.b); until(lambda: w.free("b", "Zed") == "0"); w.line("Eve"); w.arrives("Mallory", 41, certain=False, id=1040); check(w.place("Mallory") is None and w.types("Mallory", "queue leave") == "you are not in line" and w.place("Eve") == "1", "whose id is not certain has a place of their own, which nobody gets by claiming it")
    said = w.types("Zed", "call 1040 b"); check("type /queue b" in said, f"and other plugins are not to guess which of them is meant ({said})"); w.goes("Eve"); check(until(lambda: w.types("Zed", "queue").startswith("nobody is in line"), 3), "it ends at once when they leave")


def again(proxy, P):
    """The server has another mod, so that players have to join again."""
    w = World(proxy, P, ["Zed", "Ann", "Bob", "Cat"], change=lambda s: s.replace("ToJoinAgain = TimeSpan.FromMinutes(1)", "ToJoinAgain = TimeSpan.FromSeconds(12)")); check("FromSeconds(12)" in w.code, "a minute is shorter here"); w.b.mod = "mods/own"; time.sleep(1); w.line("Ann", "Bob", "Cat")
    def leaves(name): player = w.people[name]; player.quiet = True; time.sleep(1.5); player.sock.sendto(OOB + b"getchallenge 1", player.to); w.a.players.pop(player.number, None)
    def sent(name): return until(lambda: any("moving you now" in t for t in w.told(name))) and until(lambda: w.people[name].maps)
    w.frees(w.b); check(sent("Ann"), "the first is told to join again"); leaves("Ann"); check(until(lambda: getattr(w.b, "logins", 0) == 1), "and gets in, as the slot is not closed to them"); check(w.free("b") == "1" and w.where("Bob") == "a" and w.place("Bob") == "2", "the next one leaves it to them meanwhile")
    w.arrives("Ann", 30, w.b, id=1006); check(until(lambda: w.place("Bob") == "1") and until(lambda: "you are number 1 in line for b" in w.told("Bob")), "once they are in, the next is first, and told")
    # One who does not come.
    w.frees(w.b); check(sent("Bob"), "the next is told to join again"); leaves("Bob"); time.sleep(3); check(not w.people["Cat"].maps, "the slot is left to them for a while"); check(until(lambda: w.people["Cat"].maps, 15), "but not for ever: the one after gets it")
    w.arrives("Bob", 31, id=1007); said = w.types("Bob", "queue"); check(said == "you are number 1 of 2 in line for b", f"if they come back elsewhere, they are still first ({said})")
    # It cannot be known for certain who is back. So nobody has to keep off for longer, but there is no place for them either.
    leaves("Cat"); w.arrives("Cat", 32, w.b, id=1008); [w.types(n, "queue leave") for n in ("Bob", "Zed")]; w.arrives("Eve", 33, certain=False); w.line("Eve", "Zed"); w.goes("Ann"); check(sent("Eve"), "one whose id is not certain is told to join again")
    leaves("Eve"); time.sleep(1); check(not w.people["Zed"].maps, "the slot is left to them too"); w.arrives("Eve", 34, certain=False, id=1033); check(w.place("Eve") is None and until(lambda: w.people["Zed"].maps, 4), "until somebody of that name and id is on, who has no place")


def others(proxy, P):
    """What other plugins say and ask, and /server."""
    w = World(proxy, P, ["Ann", "Bob", "Cat", "Dan"], queue=False); said = w.types("Ann", "server b"); check(said == "b: server is full", f"without this plugin, /server says that it is full ({said})"); check(w.types("Ann", "call 1005 b") == "nobody", "nobody has a line")
    proxy.listen(); w.install("Queue", w.code); proxy.wait("loaded plugin Queue"); said = w.types("Ann", "server b"); check(said and said.startswith("you are number 1 in line for b"), f"with it, they wait ({said})")
    said = json.loads(w.types("Cat", "call 1006 b")); check(list(said) == ["text"] and said["text"].startswith("you are number 2 in line for b") and w.place("Bob") == "2", f"another plugin puts someone in line {said}"); said = [json.loads(w.types("Cat", f"call {x}"))["text"] for x in ("1006 x", "7777 b")]; check(said == ["no server called x", "to wait for b, type /queue b"], f"and hears what is wrong {said}")
    w.types("Cat", "duel 1005"); w.frees(w.b); check(until(lambda: w.where("Bob") == "b") and w.where("Ann") == "a" and w.place("Ann") == "1", "someone in a duel waits, and the next goes first"); w.frees(w.b); time.sleep(1); check(w.where("Ann") == "a" and until(lambda: w.free("b", "Cat") == "1") and not any("moving" in t for t in w.told("Ann")), "nobody is taken out of a duel, nor is a slot kept"); w.types("Cat", "duel 1005"); check(until(lambda: w.where("Ann") == "b", 10), "once it is over they go")
    w.types("Cat", "how private"); said = w.types("Cat", "queue c"); check("not taking players" in said, f"there is no line for a private server ({said})"); w.types("Cat", "how none"); w.line("Cat", "Dan", server="c"); w.types("Cat", "how private"); w.frees(w.c); time.sleep(1); check(w.where("Cat") == "a" and until(lambda: w.free("c", "Cat") == "1"), "nor is anyone moved to one")
    w.types("Cat", "how broken"); check(until(lambda: w.where("Cat") == "c", 12), "another plugin that fails does not hold up the line"); check(proxy.wait("duel.has gave no answer"), "and the log says so")


def keeps(proxy, P):
    """The proxy starts over, or the plugin does."""
    w = World(proxy, P, ["Zed", "Ann", "Vip", "Cat"]); w.a.players[8]["confirmed"] = False; proxy.stop(); proxy.start(); until(lambda: proxy.news.count("was already on a") == 4); w.line("Ann"); w.types("Vip", "queue b"); w.types("Cat", "queue b"); w.line("Zed", server="c")
    order = lambda: [w.place(n) for n in ("Vip", "Ann", "Cat")]; check(order() == ["1", "2", "3"], f"three wait {order()}"); [s.told.clear() for s in w.servers]
    proxy.stop(); proxy.start(); until(lambda: proxy.news.count("was already on a") == 4); check(until(lambda: order() == ["1", "2", "3"]) and w.place("Zed") == "1", f"the lines are there after a restart of the proxy, also for whose id is not certain {order()}"); check(not [t for n in w.people for t in w.told(n) if t.startswith("you are number") and "of" not in t], "nobody is told what they know")
    def reload(change): proxy.listen(); proxy.write("plugins/Queue.cs", w.code + change); check(proxy.wait("reloaded plugin Queue", 12), "the plugin is replaced")
    reload("// 1\n"); check(order() == ["1", "2", "3"], f"and nothing changes {order()}")
    # In the middle of a move.
    w.types("Zed", "how slow Vip"); w.frees(w.b); until(lambda: any("moving you now" in t for t in w.told("Vip"))); reload("// 2\n"); w.types("Zed", "how none"); check(until(lambda: w.where("Vip") == "b", 10), "someone who was on their way gets there all the same"); check(until(lambda: w.place("Ann") == "1"), "and the next is first"); w.kept_free("b", 0, "")
    w.frees(w.b); check(until(lambda: w.where("Ann") == "b"), "who goes too"); w.types("Zed", "how slow Cat"); w.fill(w.b); w.b.slots += 1; until(lambda: any("moving you now" in t for t in w.told("Cat"))); proxy.listen(); proxy.remove("shared/plugins/Queue.json"); check(proxy.wait("stopped plugin Queue", 10), "the plugin is turned off while someone is on their way"); check(until(lambda: w.free("b", "Zed") == ("0" if w.where("Cat") == "b" else "1")), f"which leaves no slot reserved ({w.free('b', 'Zed')})")


for name in PARTS:
    if PART not in (None, name): continue
    print("==", name, flush=True); proxy = Proxy(SOURCE, port(name) + 2)
    try: globals()[name](proxy, port(name))
    except Exception: print(proxy.said[-5000:]); raise
    finally: os.environ.get("SHOW") and print(proxy.said); proxy.close()
finish()
