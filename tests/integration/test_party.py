"""The plugin Party, with simulated servers and players: test_party.py [FOLDER_OF_THE_PROXY [inviting|answering|following|crowding|hurrying|staying|claiming|modded]]

Each part can run at the same time as the others. Queue and Duel are stood in for by plugins that only answer.
"""
import json, os, re, shutil, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *
sys.stdout.reconfigure(errors="backslashreplace")

PARTS = ["inviting", "answering", "following", "crowding", "hurrying", "staying", "claiming", "modded"]; PART = sys.argv[2] if len(sys.argv) > 2 else None
if PART not in (None, *PARTS): sys.exit(f"there is no part {PART}")
SOURCE = sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"
PLUGIN = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "plugins", "Party", "PartyPlugin.cs")
def port(part): return 26000 + 12 * PARTS.index(part)

USES = "using System.Text;\nusing System.Text.Json;\nusing Plulocity.Api.Players;\n"
ASKS = """var net = context.Network;
        net.AddCommand("go", "test", async (call, ct) => { if (await call.Player.MoveToAsync(new(net.FindServer(call.Arguments[0])!)) is NotMoved no) await call.ReplyAsync($"{no.Kind}: {no.Reason}"); });
        net.AddCommand("of", "test", async (call, ct) => await call.ReplyAsync("of " + Encoding.UTF8.GetString(await net.CallAsync("party.of", JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["id"] = call.Arguments[0] })) ?? [])));
        net.Subscribe<PlayerLeft>(e => context.Logger.LogInformation("gone: {P}, {R}", e.Player.Name, e.Reason));
        net.Subscribe<PlayerMoved>(e => context.Logger.LogInformation("moved: {P} to {S}, rescued {R}", e.Player.Name, e.To.Name, e.Rescued));"""
QUEUE = """context.Network.AddFunction("queue.join", (sent, ct) => { var asked = Encoding.UTF8.GetString(sent.Span); context.Logger.LogInformation("queue got {T}", asked); return ValueTask.FromResult("{\\"text\\":\\"you are 1st in line\\"}"u8.ToArray()); });"""
DUEL = """var busy = new HashSet<string>(); context.Network.AddCommand("duelling", "test", async (call, ct) => { busy = [.. call.Arguments]; await call.ReplyAsync("duelling " + call.Text); });
        context.Network.AddFunction("duel.has", (sent, ct) => { var id = JsonDocument.Parse(sent).RootElement.GetProperty("id").GetString()!; if (busy.Contains("broken")) throw new InvalidOperationException("on purpose"); return ValueTask.FromResult(busy.Contains(id) ? "true"u8.ToArray() : "false"u8.ToArray()); });"""


class Loads(Server):
    """Does not let go of who is still loading."""
    loading_map = ()
    def answer(self, command, m):
        if command == "copy" and int(link_text(m)) in self.loading_map: raise LookupError("client is still loading")
        return super().answer(command, m)
def link_text(m): import link; return link.text(m.fields, 1)


class Net:
    """A network with the plugin, and people who type in it."""
    def __init__(self, proxy, P, slots=(8, 8, 8), **settings):
        self.proxy, self.P = proxy, P; self.servers = {n: Loads(P + 4 + 2 * i, i + 1, slots[i], map=f"mp_{n}") for i, n in enumerate("abc"[:len(slots)])}; self.mark = {}
        for name, server in self.servers.items(): setattr(self, name, server)
        # A game in which the server says whose id is certain.
        proxy.network("main", P + 3, self.servers, game="cod4x", default="a", rescue=["b"] if len(slots) > 1 else []); self.install("Asks", ASKS); self.settings(**settings); os.makedirs(proxy.path("plugins"), exist_ok=True); shutil.copy(PLUGIN, proxy.path("plugins/Party.cs"))
    def install(self, name, body): self.proxy.write(f"plugins/{name}.cs", plugin(name, body, head=USES)); self.proxy.write(f"shared/plugins/{name}.json", "{}")
    def settings(self, **settings): self.proxy.write("shared/plugins/Party.json", settings)
    def add(self, name, number, server="a", **more):
        """Somebody gets on. All they are is there before the proxy hears of them."""
        s = self.servers[server]
        with s.lock: player = Player(name, number, s, self.P + 3); s.players[number].update(more)
        return player
    def on(self, *names): self.proxy.start(); ok = check(all(self.proxy.wait(rf"{n} \(\w*\) (was already|joined) on", 10) for n in names), f"{', '.join(names)} are on"); return ok
    def where(self, number): return "".join(n for n, s in self.servers.items() if number in s.players)
    def leaves(self, player, number): player.quiet = True; [s.players.pop(number, None) for s in self.servers.values()]; self.proxy.listen(); check(self.proxy.wait(f"gone: {re.escape(player.name)}", 15), f"{player.name} leaves")
    def type(self, number, line):
        self.mark = {n: len(s.told) for n, s in self.servers.items()}; self.servers[self.where(number)[-1]].typed.append(f"{number} {line}")
    def heard(self, number): return [t for name, s in self.servers.items() for n, t in s.told[self.mark.get(name, 0):] if n == number]
    def hears(self, number, pattern, what, seconds=8): check(until(lambda: any(re.search(pattern, t) for t in self.heard(number)), seconds), f"{what} ({self.heard(number)[-3:]})")
    def asks(self, number, line, pattern, what): self.type(number, line); self.hears(number, pattern, what)
    def party(self, *numbers, what="a party"):
        """The first one leads."""
        for n in numbers[1:]: self.type(numbers[0], f"party {self.name(n)}"); until(lambda: self.heard(n)); self.type(n, "party accept"); until(lambda: any("you are in the party" in t for t in self.heard(n)))
        self.asks(numbers[0], "party list", rf"^party: {re.escape(self.name(numbers[0]))} \(leads\)" + "".join(rf".*{re.escape(self.name(n))}" for n in numbers[1:]), what)
    def name(self, number): return next(s.players[number]["name"] for s in self.servers.values() if number in s.players)
    def of(self, number, id):
        self.type(number, f"of {id}"); until(lambda: any(t.startswith("of ") for t in self.heard(number))); found = json.loads(next(t for t in self.heard(number) if t.startswith("of "))[3:]); return found["leader"], found["members"]
    def are(self, where, *numbers, what, seconds=10): check(until(lambda: all(self.where(n) == where for n in numbers), seconds), f"{what} ({[self.where(n) for n in numbers]})")
    def stay(self, where, *numbers, what, seconds=1.5): check(not until(lambda: any(self.where(n) != where for n in numbers), seconds), f"{what} ({[self.where(n) for n in numbers]})")


def inviting(proxy, P):
    """Whom a name means, and what comes of an invitation."""
    net = Net(proxy, P, (16,)); names = ["Ann", "^1Bob", "Bobby", "Cat", "Dan One", "Eve", "leave"]; [net.add(n, 5 + i) for i, n in enumerate(names)]; net.on("Ann", "Cat", "leave")
    net.asks(5, "party", "in no party", "nobody is in a party at first"); check(net.of(5, 1005) == (None, []), "which other plugins are told too")
    net.asks(5, "party nobody", "nobody called nobody", "a name that nobody has"); net.asks(5, "party ann", "nobody called ann", "nor can one invite oneself"); net.asks(5, "party o", "several fit: Bob, Bobby, Dan One", "a part that several have")
    net.asks(5, "party bob", "invited Bob$", "a whole name comes before a part, whatever its colours"); net.hears(6, "^Ann invites you to a party", "who is invited is told"); net.asks(5, "party ^2BOB", "Bob has yet to answer", "once is enough")
    net.asks(5, "party list", "in no party", "it is none before somebody accepts"); net.asks(6, "party decline", "declined", "they can decline"); net.hears(5, "Bob does not want", "which the other one is told"); net.asks(6, "party accept", "nobody has invited you", "and it is gone then")
    net.asks(5, "party bobb", "invited Bobby", "a part that only one has"); net.asks(7, "party accept", "you are in the party of Ann, who is on a", "they accept"); net.hears(5, "Bobby is in the party", "which the other one is told"); check(net.of(5, 1007) == ("1005", ["1005", "1007"]) == net.of(5, 1005), "other plugins are told who belongs together, and who leads")
    net.asks(7, "party dan one", "invited Dan One", "a name of two words, and whoever is in the party can invite"); net.asks(9, "party accept", "in the party of Ann", "it is the same party"); net.asks(5, "party dan", "in your party already", "who is in it is not invited"); net.asks(8, "party dan", "in another party", "nor by others")
    net.asks(5, "party invite leave", "invited leave", "somebody who is called like a command"); net.asks(11, "party accept", "in the party of Ann", "can be invited too"); net.asks(5, "party eve", "full: 4", "there is a limit")
    net.asks(5, "p hello  all", r"^\[party\] Ann: hello", "what is written to the party comes back"); [net.hears(n, r"^\[party\] Ann: hello", "and is there for the others") for n in (7, 9, 11)]; check(not net.heard(8) and not net.heard(10), "but for nobody else"); net.asks(10, "p hi", "in no party", "who is in none cannot write to it"); net.asks(5, "p", "writes to your party", "nothing is not sent")
    net.asks(7, "party kick dan", "only Ann can", "only the leader removes"); net.asks(5, "party kick dan", "removed Dan One", "who does"); net.hears(9, "Ann has removed you", "and they are told"); check(net.of(5, 1009) == (None, []), "they are in none then")
    net.asks(5, "party leave", "you have left", "the leader leaves"); net.hears(7, "Ann has left the party. Bobby leads now", "and the next one leads"); check(net.of(5, 1011) == ("1007", ["1007", "1011"]), "which is what other plugins are told"); net.asks(11, "party leave", "you have left", "one of two leaves"); net.hears(7, "the party is over", "and it is over"); net.asks(7, "party leave", "in no party", "for both")


def answering(proxy, P):
    """Invitations that cross, run out, or are of somebody who has gone."""
    net = Net(proxy, P, (16,), most=3); people = {5 + i: net.add(n, 5 + i) for i, n in enumerate(("Ann", "Bob", "Cat", "Dan", "Eve", "Fay"))}; net.on("Ann", "Fay")
    for n in (5, 6): net.asks(n, "party cat", "invited Cat", "two invite the same")
    net.asks(7, "party accept", "several have invited you: .*Ann, Bob", "who then has to say which"); net.asks(7, "party accept dan", "nobody called dan", "and only one of those"); net.asks(7, "party accept bob", "in the party of Bob", "they say"); net.asks(7, "party accept ann", "nobody has invited you", "the other invitation is gone")
    # Both at once: whoever accepts first is in the other's party, and nothing is left of theirs.
    net.asks(8, "party eve", "invited Eve", "somebody invites"); net.asks(9, "party dan", "invited Dan", "who invites them at the same time"); net.a.typed += ["8 party accept", "9 party accept"]; check(until(lambda: {t for n in (8, 9) for t in net.heard(n) if "nobody has" in t}), "both accept at once, which only one can"); found = net.of(5, 1008); check(sorted(found[1]) == ["1008", "1009"] and found == net.of(5, 1009), f"and they are in one party {found}")
    # Whoever has invited somebody and then joined another party: it is that one.
    net.asks(5, "party fay", "invited Fay", "somebody invites"); net.asks(6, "party ann", "invited Ann", "and is invited"); net.asks(5, "party accept", "in the party of Bob", "they accept that"); net.asks(10, "party accept", "party of Ann is full", "it may be full by then"); net.asks(7, "party leave", "you have left", "one leaves"); net.asks(10, "party accept", "in the party of Bob", "so there is room"); check(net.of(6, 1010) == ("1006", ["1006", "1005", "1010"]), "in the party that the inviter is in by now")
    # Who invited is gone, and so is who was invited.
    net.asks(8, "party leave", "you have left", "a party ends"); net.asks(8, "party cat", "invited Cat", "somebody invites"); net.asks(9, "party cat", "invited Cat", "and another"); net.leaves(people[8], 8); net.asks(7, "party accept dan", "Dan has left", "who has invited them is gone"); net.leaves(people[7], 7); cat = net.add("Cat", 27, id="1007"); check(proxy.wait(r"Cat \(1007\) (joined|was already) on"), "who was invited has come back"); net.asks(27, "party accept", "in the party of Eve", "and can still accept"); net.asks(27, "party leave", "you have left", "but does not stay")
    proxy.listen(); net.settings(inviteSeconds=2); check(proxy.wait("reloaded plugin Party"), "other settings take effect"); net.asks(5, "party list", r"^party: Bob \(leads\) on a, Ann on a, Fay on a$", "and the party is still there")
    net.asks(9, "party cat", "invited Cat", "somebody invites"); net.hears(9, "Cat has not answered", "and gets no answer"); net.asks(27, "party accept", "nobody has invited you", "it is too late then"); net.asks(9, "party cat", "invited Cat", "they can do it again")


def following(proxy, P):
    """Where the leader goes, and who does not go along."""
    net = Net(proxy, P); net.install("Duel", DUEL); [net.add(n, 5 + i) for i, n in enumerate(("Ann", "Bob", "Cat", "Dan"))]; net.on("Ann", "Dan"); time.sleep(.5); net.party(5, 6, 7)
    net.type(5, "go b"); net.are("b", 5, 6, 7, what="the others follow the leader"); net.hears(6, "following Ann to b", "and are told why"); net.stay("a", 8, what="nobody else does", seconds=.5)
    net.type(6, "go a"); net.are("a", 6, what="somebody else goes back"); net.stay("b", 5, 7, what="whom nobody follows"); net.type(5, "go c"); net.are("c", 5, 6, 7, what="the next time, they come along from wherever they are")
    # Duels.
    net.asks(8, "duelling 1005", "duelling", "the leader is in a duel"); net.type(5, "go a"); net.are("a", 5, what="and goes"); net.stay("c", 6, 7, what="nobody follows there"); net.asks(8, "duelling 1006", "duelling", "a member is in a duel"); net.type(5, "go b"); net.are("b", 5, 7, what="the other one follows"); net.stay("c", 6, what="who is in a duel stays")
    net.asks(8, "duelling broken", "duelling", "nobody can tell"); net.type(5, "go a"); net.are("a", 5, what="the leader goes"); net.stay("b", 7, what="and to be safe, nobody is moved"); check(proxy.wait("duel.has gave no answer"), "which is in the log"); net.asks(8, "duelling none", "duelling", "no duels")
    net.type(5, "go b"); net.are("b", 5, 6, 7, what="all together again")
    # Another leads.
    net.asks(5, "party leave", "you have left", "the leader leaves the party"); net.type(5, "go a"); net.are("a", 5, what="and goes"); net.stay("b", 6, 7, what="alone"); net.type(6, "go c"); net.are("c", 6, 7, what="the new leader is followed"); net.type(7, "go b"); net.are("b", 7, what="another is not"); net.stay("c", 6, what="by the leader either")
    # Their server dies. A copy of everyone is made every now and then, without which nobody is rescued.
    net.type(6, "go a"); net.are("a", 6, 7, what="both are on a server"); net.type(7, "go c"); net.are("c", 7, what="one goes elsewhere"); time.sleep(4); proxy.listen(); net.a.stop(); check(proxy.wait("moved: Bob to b, rescued True", 15), "the leader is rescued"); net.stay("c", 7, what="which nobody follows", seconds=2); net.a.start()


def crowding(proxy, P):
    """Too little room where the leader goes."""
    net = Net(proxy, P, (8, 3, 2)); net.install("Queue", QUEUE); people = {5 + i: net.add(n, 5 + i) for i, n in enumerate(("Ann", "Bob", "Cat", "Dan"))}; net.on("Ann", "Dan"); time.sleep(.5); net.party(5, 6, 7, 8)
    proxy.listen(); net.type(5, "go b"); net.are("b", 5, 6, 7, what="as many as fit, by when they came"); net.hears(8, "you are 1st in line", "the last one is told what the queue says"); net.stay("a", 8, what="and stays", seconds=.5); got = re.findall("queue got (.*)", proxy.news); check([json.loads(g) for g in got] == [{"id": "1008", "server": "b"}], f"which was asked once {got}")
    net.type(5, "go a"); net.are("a", 5, 6, 7, 8, what="back again"); proxy.listen(); proxy.remove("plugins/Queue.cs"); proxy.remove("shared/plugins/Queue.json"); check(proxy.wait("stopped plugin Queue"), "without a queue")
    net.type(5, "go c"); net.are("c", 5, 6, what="only one fits"); [net.hears(n, "Ann went to c, which has no room for you", "the others are told") for n in (7, 8)]; net.stay("a", 7, 8, what="and stay", seconds=.5)
    net.type(6, "go a"); net.are("a", 6, what="one leaves"); net.type(7, "go c"); net.are("c", 7, what="nothing is kept there any more, so another can go"); net.type(7, "go a"); net.are("a", 7, what="and back")
    # Somebody else wants the place that is kept for who is still loading.
    eve = net.add("Eve", 9); check(proxy.wait(r"Eve \(1009\) (joined|was already) on"), "somebody else comes"); net.asks(7, "party leave", "you have left", "the party is smaller"); net.asks(8, "party leave", "you have left", "by two"); net.type(5, "go a"); net.are("a", 5, what="the leader is back"); net.a.loading_map = (6,); net.type(5, "go c"); net.are("c", 5, what="the leader goes"); time.sleep(.5); net.asks(9, "go c", "^Full", "the last place is kept"); net.a.loading_map = (); net.are("c", 6, what="for who was still loading")


def hurrying(proxy, P):
    """Several moves at once."""
    net = Net(proxy, P); people = {5 + i: net.add(n, 5 + i) for i, n in enumerate(("Ann", "Bob", "Cat"))}; net.on("Ann", "Cat"); time.sleep(.5); net.party(5, 6, 7)
    net.a.typed += ["5 go b", "6 go b", "7 go b"]; net.are("b", 5, 6, 7, what="all go at once"); time.sleep(1); check([p.maps for p in people.values()] == [["mp_b"]] * 3, f"each once {[p.maps for p in people.values()]}")
    # The leader goes on while the others still load.
    net.b.loading_map = (6, 7); net.type(5, "go a"); net.are("a", 5, what="the leader goes"); time.sleep(1); net.type(5, "go c"); net.are("c", 5, what="and on"); net.b.loading_map = (); net.are("c", 6, 7, what="the others go where the leader is by then"); check(all("mp_a" not in people[n].maps for n in (6, 7)), f"and nowhere else {[people[n].maps for n in (6, 7)]}")
    for i, where in enumerate("ababcacbacbc"): net.type(5, f"go {where}"); until(lambda: net.where(5) == where); time.sleep(.03 * (i % 4))
    net.are("c", 5, 6, 7, what="a dozen moves in a row end where the leader is"); net.stay("c", 5, 6, 7, what="and nothing comes after")
    # One leaves the party, and another the network, while they wait to go.
    net.c.loading_map = (6, 7); net.type(5, "go a"); net.are("a", 5, what="the leader goes"); net.asks(7, "party leave", "you have left", "one who waits leaves the party"); net.c.loading_map = (6,); net.stay("c", 7, what="and is not moved"); net.leaves(people[6], 6); net.asks(5, "party list", r"Bob \(away\)", "another is gone"); check("could not look after" not in proxy.said, "which is no error")


def staying(proxy, P):
    """What a party survives: short absences, a restart of the proxy, and a new version of the plugin."""
    net = Net(proxy, P, awaySeconds=6); people = {5 + i: net.add(n, 5 + i) for i, n in enumerate(("Ann", "Bob", "Cat"))}; net.on("Ann", "Cat"); time.sleep(.5); net.party(5, 6, 7)
    net.leaves(people[6], 6); net.asks(5, "party list", r"Bob \(away\)", "the party keeps their place"); net.add("Bob", 26, id="1006"); check(proxy.wait(r"Bob \(1006\) (joined|was already) on"), "they are back, as another player with the same id"); net.asks(26, "party list", r"^party: Ann \(leads\) on a, Bob on a, Cat on a$", "and in the party"); time.sleep(7); check(net.of(5, 1006) == ("1005", ["1005", "1006", "1007"]), "also once the time would have been up")
    net.type(5, "go b"); net.are("b", 5, 26, 7, what="and follow")
    # The proxy is killed.
    proxy.stop(); net.on("Ann", "Bob", "Cat"); net.asks(7, "party", r"^party: Ann \(leads\) on b, Bob on b, Cat on b$", "the party survives a restart of the proxy"); net.type(5, "go a"); net.are("a", 5, 26, 7, what="and they follow")
    proxy.listen(); source = open(PLUGIN, encoding="utf-8").read(); proxy.write("plugins/Party.cs", source + "// another\n"); check(proxy.wait("reloaded plugin Party"), "a new version takes over"); net.asks(7, "party", r"^party: Ann \(leads\) on a, Bob on a, Cat on a$", "and the party is still there"); net.type(5, "go c"); net.are("c", 5, 26, 7, what="and they follow")
    # The leader does not come back.
    net.leaves(people[5], 5); net.asks(7, "party", r"Ann \(leads\) \(away\)", "the leader is gone"); net.hears(7, "Ann has not come back. Bob leads now", "and after a while, the next one leads", 12); net.type(26, "go b"); net.are("b", 26, 7, what="who is followed")
    # Gone while the proxy restarts.
    proxy.stop(); [s.players.pop(7, None) for s in net.servers.values()]; people[7].quiet = True; net.on("Bob"); net.asks(26, "party", r"Cat \(away\)", "somebody left while the proxy was down"); net.hears(26, "Cat has not come back, so the party is over", "it waits for them as well", 12); check(net.of(26, 1006) == (None, []), "and it is over")
    state = json.load(open(proxy.path("networks/main/state/plugins/Party.json"))); check(state == {"parties": []}, f"nothing is left of it {state}")


def claiming(proxy, P):
    """Ids that are not certain."""
    net = Net(proxy, P); people = {5: net.add("Ann", 5), 6: net.add("Bob", 6), 7: net.add("Cat", 7, confirmed=False), 8: net.add("Dan", 8, id="1007", confirmed=False), 9: net.add("Liar", 9, id="1006", confirmed=False), 10: net.add("Eve", 10, confirmed=False)}; net.on("Ann", "Cat", "Dan", "Liar", "Eve"); time.sleep(.5); net.party(5, 6, 7, what="who is not certain can be in a party")
    net.asks(8, "party", "in no party", "but nobody else with that id is"); net.asks(9, "party", "in no party", "nor somebody who claims a member's"); net.asks(9, "p hi", "in no party", "who cannot write to it either"); check(net.of(5, 1006) == ("1005", ["1005", "1006", "1007"]), "other plugins are told of the one whose id is certain"); check(net.of(5, 1007) == (None, []), "and nothing of an id that two claim")
    net.type(5, "go b"); net.are("b", 5, 6, 7, what="they follow"); net.stay("a", 8, 9, what="and only they", seconds=.5); net.asks(5, "party eve", "invited Eve", "another"); net.asks(10, "party accept", "in the party of Ann", "comes in"); check(net.of(5, 1010)[0] == "1005", "other plugins are told of an id that only one claims")
    net.type(5, "nothing"); net.leaves(people[7], 7); net.hears(5, "Cat has left", "whose id is not certain loses their place at once"); net.add("Cat", 27, id="1007", confirmed=False); check(proxy.wait(r"Cat \(1007\) (joined|was already) on"), "somebody comes with that id"); net.asks(27, "party", "in no party", "and is not in the party")
    proxy.stop(); net.on("Ann", "Bob", "Eve"); net.asks(5, "party", r"^party: Ann \(leads\) on b, Bob on b$", "nor are they after a restart of the proxy, which cannot know whether it is them")


def modded(proxy, P):
    """A server with another mod, for which they leave and join again."""
    net = Net(proxy, P, awaySeconds=1); net.c.mod = "mods/custom"; people = {5 + i: net.add(n, 5 + i) for i, n in enumerate(("Ann", "Bob", "Cat"))}; net.on("Ann", "Cat"); time.sleep(3); net.party(5, 6, 7)
    def again(*numbers):
        """Their games leave, and log in where they were sent."""
        for n in numbers: people[n].quiet = True
        time.sleep(2); proxy.listen()
        for n in numbers: people[n].sock.sendto(OOB + b"getchallenge 1", people[n].to)
        for n in numbers: check(proxy.wait(f"gone: {people[n].name}, JoiningAgain"), f"{people[n].name} leaves to join again")
        time.sleep(2.5)  # longer than others may be away
        for n in numbers: p = net.a.players.pop(n); people[n].sock.sendto(OOB + b"connect x", people[n].to); time.sleep(.3); net.c.players[n] = p; people[n].quiet = False
        for n in numbers: check(proxy.wait(rf"{people[n].name} \(\w+\) (joined|was already) on c"), "and is there")
    net.type(5, "go c"); check(until(lambda: "rejoin" in net.a.asked), "the leader is told to join again"); net.stay("a", 6, 7, what="and nobody goes before they have", seconds=1); check(net.a.asked.count("rejoin") == 1, "nor is told to"); again(5); net.hears(6, "following Ann to c", "then the others are told to as well"); net.hears(7, "following Ann to c", "all of them")
    again(6, 7); net.asks(7, "party", r"^party: Ann \(leads\) on c, Bob on c, Cat on c$", "and it is still the same party, however long that took"); check(net.a.asked.count("rejoin") == 3, "each was told once")


for part in PARTS:
    if PART not in (None, part): continue
    print("==", part, flush=True); proxy = Proxy(SOURCE, port(part) + 2)
    try: globals()[part](proxy, port(part))
    except Exception: print(proxy.said[-3000:]); raise
    finally: os.environ.get("SHOW") and print(proxy.said); proxy.close()
finish()
