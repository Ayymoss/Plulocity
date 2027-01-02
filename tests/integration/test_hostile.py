"""What one bad server or a stranger can do to a network, with simulated servers and players: test_hostile.py [FOLDER_OF_THE_PROXY [garbage|numbers|endless|takeover|tickets|answers|browsers|many|unfinished|scarce|log|pieces|restarted|unreadable]]

Each part can run at the same time as the others. Nobody else on the network may notice any of it.
"""
import os, random, re, socket, struct, subprocess, sys, threading, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
from simulation import *
import link
sys.stdout.reconfigure(errors="backslashreplace")

FLOOD = sys.argv[1:2] == ["flood"]
PARTS = ["garbage", "numbers", "endless", "takeover", "tickets", "answers", "browsers", "many", "unfinished", "scarce", "log", "pieces", "restarted", "unreadable"]; PART = sys.argv[2] if len(sys.argv) > 2 else None
if not FLOOD and PART not in (None, *PARTS): sys.exit(f"there is no part {PART}")
SOURCE = sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"
# After that of test_registration.py.
def port(part): return 32800 + 40 * PARTS.index(part)
def is_whole(proxy): return "has stopped" not in proxy.said and "starts again" not in proxy.said and "StopHost" not in proxy.said


def garbage(proxy, P):
    """A server that sends what nobody can read, in every kind of message there is."""
    good, bad = Server(P + 10, 1), Server(P + 12, 2); proxy.network("main", P + 3, {"good": good, "bad": bad}, default="good", tools=f"127.0.0.1:{P + 5}")
    proxy.write("plugins/Hears.cs", plugin("Hears", 'context.Network.Subscribe<GameLogged>(e => { }); context.Network.Subscribe<ScriptMessage>(e => { }); context.Network.Subscribe<PlayerChat>(e => { });')); proxy.write("shared/plugins/Hears.json", "{}")
    ann = Player("Ann", 5, good, P + 3); proxy.start(); check(proxy.wait("Ann .*(joined|already)"), "somebody plays on the good server"); time.sleep(1); ann.longest = 0; junk = b"\xff\xff\xff"
    def send(what):
        proxy.listen(); end = time.time() + 3
        while time.time() < end:
            for lane in list(bad.lanes):
                if getattr(lane, "has", None) == what: continue
                try: lane.send(what); lane.has = what
                except OSError: pass
            time.sleep(.05)
        return is_whole(proxy) and " up" in proxy.control("networks")
    event = lambda type, body=junk, number=0: link.message(link.EVENT, body, type, start=bad.stamp, sequence=number)
    for name, what in (("chat", event("proxy.chat")), ("typed", event("proxy.typed")), ("level", event("proxy.level")), ("answer", event("proxy.answer")), ("script", event("script", number=1 << 40)), ("log", event("log", number=1 << 41)),
                       ("a leave", event("player.left", number=1 << 42)), ("state", link.message(link.STATE, junk, start=bad.stamp)), ("alive", link.message(link.ALIVE, junk)), ("hello", link.message(link.HELLO, junk)), ("a result", link.message(link.RESULT, junk, request=1)), ("no message", junk)):
        check(send(what), f"nothing but its own link ends over a bad {name}")
    check("bad sent something that the proxy cannot deal with" in proxy.said and "good sent something" not in proxy.said, "the log names it"); check(ann.longest < 1 and ann.gone is None, f"whoever plays elsewhere notices nothing ({ann.longest:.2f} s)")
    check(until(lambda: "2 of 2 servers up" in proxy.control("networks"), 10), "and once it behaves, it counts again")


def numbers(proxy, P):
    """A server that says it has more slots and players than can be."""
    good, bad = Server(P + 10, 1), Server(P + 12, 2); proxy.network("main", P + 3, {"good": good, "bad": bad}, default="good"); ann = Player("Ann", 5, good, P + 3); proxy.start(); proxy.wait("Ann .*(joined|already)"); time.sleep(1)
    count = lambda: query(P + 3)[0]["sv_maxclients"]; before = count(); tell = lambda info: lambda p: OOB + b"statusResponse\n" + info + b"\n" if p.startswith(OOB + b"getstatus") else None
    for slots in (b"2147483647", b"-2147483648", b"4294967296", b"x"):
        bad.answer_query = tell(b"\\sv_maxclients\\" + slots); time.sleep(3); check(is_whole(proxy) and int(count()) >= good.slots, f"{slots.decode()} slots do no harm ({count()} are told of)")
    bad.answer_query = lambda p: OOB + b"statusResponse\n\\sv_maxclients\\16\n" + b'1 1 "x"\n' * 7000 if p.startswith(OOB + b"getstatus") else None; time.sleep(3); check(is_whole(proxy), "nor does a list of thousands")
    del bad.answer_query; keep = bad.state; bad.state = lambda: link.pack((1, "m" * 5000), (2, "dm"), (3, 0xFFFFFFFF), (8, 0xFFFFFFFF), (11, "10.0.0.1"), *((5, link.pack((1, 1 + i), (2, str(i)), (3, "n" * 100), (11, link.zigzag(i))), True) for i in range(5000))); time.sleep(4)
    check(is_whole(proxy) and " up" in proxy.control("networks"), "nor what its agent says"); bad.state = keep; check(until(lambda: count() == before, 8), f"the real numbers are told as they are ({before}, then {count()})")


def endless(proxy, P):
    """An answer that never ends, which would have to be kept until it does."""
    good, bad = Server(P + 10, 1), Server(P + 12, 2); proxy.network("main", P + 3, {"good": good, "bad": bad}, default="good"); proxy.write("networks/main/plugins/ServerCommand.json", "{}"); real = bad.answer; sent = [0]; until_ = [0]
    def answer(command, m):
        if command != "register" or time.time() > until_[0]: return real(command, m)
        piece = link.message(link.RESULT, link.pack((3, b"A" * 1_000_000), (4, 1)), request=m.request)
        while time.time() < until_[0]:
            for lane in list(bad.lanes):
                try: lane.send(piece); sent[0] += 1
                except OSError: pass
            if not bad.lanes: time.sleep(.01)
        return "", b""
    bad.answer = answer; until_[0] = time.time() + 14; ann = Player("Ann", 5, good, P + 3); proxy.start(); most = 0
    while time.time() < until_[0]: most = max(most, memory_of(proxy)); time.sleep(.3)
    check(proxy.wait("bad was disconnected: an answer of its is longer than"), "it is cut off, and the log says why"); check(most < 700, f"and the memory stays as it is ({most} MB, after {sent[0]} MB were sent)"); check(is_whole(proxy) and ann.gone is None and ann.longest < 1.5, f"nobody else notices ({ann.longest:.2f} s)")


def open_at(ip, port=0):
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 1 << 21); s.bind((ip, port)); s.setblocking(False); return s
def heard(s):
    got = []
    while True:
        try: got.append(s.recv(65535))
        except ConnectionResetError: continue
        except OSError: return got


def cat_ports(server, number):
    """From where the proxy sends to a server what this player does."""
    return [server.came_from[number]]


def takeover(proxy, P):
    """Somebody behind the same address, who has not logged in, sends as a player who is silent for a moment. And a player whose router gives them another port."""
    a = Server(P + 10, 1); a.came_from = {}; reply = a.reply
    def noted(game, p, sender):
        if p[:4] != OOB and len(p) > 5: a.came_from[struct.unpack_from("<h", p, 4)[0]] = sender[1]
        reply(game, p, sender)
    a.reply = noted; proxy.network("main", P + 3, {"a": a}); proxy.start(); time.sleep(1.5); ann = Player("Ann", 1234, a, P + 3); proxy.wait("Ann .*(joined|already)"); time.sleep(1); ann.quiet = True; time.sleep(1.5)
    play = lambda n, sequence=9, message=0, command=0: struct.pack("<IhBii", sequence, n, 7, message, command) + b"\1"
    s = open_at("127.0.0.1"); [s.sendto(play(1234, ann.sequence + 1 + i), ("127.0.0.1", P + 3)) for i in range(3)]; time.sleep(.5); check(not heard(s), "the number alone is not enough")
    began = time.time(); n = 0; got = []
    while time.time() - began < 6:
        while n < (time.time() - began) * 400: s.sendto(play(1230 + n % 9, max(1, ann.sequence + random.randrange(-1000, 1000)), ann.message + random.choice((-1, 1)) * random.randrange(200, 1000)), ("127.0.0.1", P + 3)); n += 1  # near, but never right, which one of the first few can be by luck
        got += [r for r in heard(s) if r[:4] != OOB]; time.sleep(.005)  # not that it does not know them
    check(not got, f"nor are {n} tries"); [s.sendto(play(1234, ann.sequence + 1 + i, ann.message), ("127.0.0.1", P + 3)) for i in range(5) if not time.sleep(.02)]; time.sleep(1); check(not [r for r in heard(s) if r[:4] != OOB], "and then not even what would have been right, as an address has only a few"); ann.quiet = False; time.sleep(1.5); check(time.time() - ann.heard < .5, "the player goes on as if nothing had been")
    # Now it is the player. The first try has to do.
    time.sleep(31); ann.quiet = True; time.sleep(.2); old = ann.sock; ann.sock = open_at("127.0.0.1"); old.close(); proxy.listen(); ann.heard = began = time.time(); ann.quiet = False
    check(until(lambda: ann.heard > began, 6), "somebody whose router gives them another port goes on"); check(proxy.wait("continues #", 3) and "Ann left" not in proxy.news, f"as the same player, after {ann.heard - began:.1f} s"); time.sleep(3); check(time.time() - ann.heard < .5, "and stays")
    # The same after they were cut off for a while.
    ann.quiet = True; time.sleep(9); ann.sequence += 700; old = ann.sock; ann.sock = open_at("127.0.0.1"); old.close(); ann.heard = began = time.time(); ann.quiet = False; check(until(lambda: ann.heard > began, 6), "also after some seconds without a line")


    # A router that does so twice, and the second time just after they were told to load a map, when silence says nothing.
    cat = Player("Cat", 2345, a, P + 3); proxy.wait("Cat .*joined"); time.sleep(3)
    def moves(): old = cat.sock; cat.sock = open_at("127.0.0.1"); old.close(); cat.heard = began = time.time(); return until(lambda: cat.heard > began, 12) and cat.heard - began
    first = moves(); time.sleep(4); [a.send(a.game, OOB + b"loadingnewmap\nmp_castle\ndm\0", ("127.0.0.1", p)) for p in cat_ports(a, 2345)]; time.sleep(1); second = moves(); check(first and first < 4 and second and second < 4, f"twice in a row, too, also while they load a map ({first and round(first, 1)} and {second and round(second, 1)} s)")
    # Nor does it take the way back from anybody that packets with their address name very many others.
    bob = Player("Bob", 4321, a, P + 3); proxy.wait("Bob .*joined"); time.sleep(61 - min(60, time.time() - proxy.began)); [s.sendto(play(20000 + i), ("127.0.0.1", P + 3)) for s in (open_at("127.0.0.1"),) for i in range(300) if not time.sleep(.003)]
    bob.quiet = True; time.sleep(.2); old = bob.sock; bob.sock = open_at("127.0.0.1"); old.close(); bob.heard = began = time.time(); bob.quiet = False; check(until(lambda: bob.heard > began, 6), "also while somebody tries very many numbers in their name")


def tickets(proxy, P):
    """Somebody sends made-up logins in the name of an address, so that nobody there gets in."""
    a = Server(P + 10, 1); a.online_too = True; a.answer_query = lambda p: OOB + b"challengeResponse 4242" if p.startswith(OOB + b"getchallenge") else None; proxy.network("main", P + 3, {"a": a}, onlineMode=True); proxy.start(); time.sleep(2); to = ("127.0.0.1", P + 3)
    def joins(ip, account, seconds):
        """As a game does: asks every 2 seconds, sends back what it is told, and joins again if it has to."""
        s = open_at(ip); began = time.time(); asked = 0
        while time.time() - began < seconds:
            if time.time() - asked > 2: asked = time.time(); s.sendto(OOB + b'getchallenge %x "good.%d.V" 5417' % (account, account), to)
            for r in heard(s):
                if r.endswith(b"challengeResponse 4242"): s.close(); return time.time() - began
                if b"challengeResponse" in r: s.sendto(OOB + b'connect "\\challenge\\' + r.split()[1].rstrip(b"\0") + b'\\name\\V"', to)
                elif b"Join again" in r or b"oin" in r: asked = 0
            time.sleep(.02)
        s.close()
    took = joins("127.0.0.5", 7001, 5); check(took and took < 2, "usually they get in at once"); stop = threading.Event()
    def flood():
        many = [open_at("127.0.0.5") for _ in range(4)]; began = time.time(); n = 0
        while not stop.is_set():
            while n < (time.time() - began) * 20: many[n % 4].sendto(OOB + b'getchallenge 5 "bad%d" 5417' % n, to); n += 1
            time.sleep(.01)
    threading.Thread(target=flood, daemon=True).start(); time.sleep(1.5); took = joins("127.0.0.5", 7002, 20); check(took, f"while somebody sends others in their name, they still do, after {took or 0:.1f} s"); took = joins("127.0.0.6", 7003, 5); check(took and took < 3, "and those elsewhere as before"); stop.set()


def answers(proxy, P):
    """Somebody has the answers to short questions sent to others."""
    a = Server(P + 10, 1, slots=64); a.players.update({200 + i: {"id": str(9000 + i), "name": f"Some player no. {i}", "address": f"127.0.0.1:{60000 + i}"} for i in range(60)}); proxy.network("main", P + 3, {"a": a}); proxy.start(); time.sleep(2.5)
    many = [open_at(f"127.0.9.{i + 1}") for i in range(100)]; got = asked = 0; began = time.time()
    while time.time() - began < 5:
        for s in many: s.sendto(OOB + b"getstatus", ("127.0.0.1", P + 3)); asked += 1
        time.sleep(.03); got += sum(len(r) for s in many for r in heard(s))
    check(got < 700_000, f"a neighbourhood of addresses gets {got / 5e3:.0f} KB a second at most, for {asked} questions"); one = open_at("127.0.44.1"); one.sendto(OOB + b"getstatus", ("127.0.0.1", P + 3)); time.sleep(.3); check(sum(r.count(b"Some player") for r in heard(one)) == 60, "others are answered meanwhile, in full")
    house = [open_at("127.0.45.1") for _ in range(20)]; [s.sendto(OOB + b"getstatus", ("127.0.0.1", P + 3)) for s in house]; time.sleep(.5); check(all(heard(s) for s in house), "and twenty people behind one address, all at once")


def browsers(proxy, P):
    """The same with what the browser of Black Ops asks, which its online server answers."""
    a = Server(P + 10, 1); a.online_too = True; hits = [0]
    def own(p):
        if p[:5] == OOB + b"\x02": hits[0] += 1; return OOB + b"\x03" + p[5:13] + b"\\key\\value" * 90
    a.answer_query = own; proxy.network("main", P + 3, {"a": a}, game="t5mp", onlineMode=True); proxy.start(); time.sleep(2); s = open_at("127.0.0.7"); began = time.time(); n = got = 0; ask = OOB + b"\x0212345678"
    while time.time() - began < 5:
        while n < (time.time() - began) * 1500: s.sendto(ask, ("127.0.0.1", P + 3)); n += 1
        got += len(heard(s)); time.sleep(.002)
    check(hits[0] <= 200 and got <= 200, f"{n} questions from one address: the server hears {hits[0]}, and {got} are answered"); one = open_at("127.0.0.8"); one.sendto(ask, ("127.0.0.1", P + 3)); time.sleep(.5); check(heard(one), "somebody else is answered")


def many(proxy, P):
    """Very many begin to log in at once, from many addresses. Those who play must not lose what they send."""
    a = Server(P + 10, 1, slots=30); connects = [0]
    def refuses(p):  # as every server does without its challenge
        if p.startswith(OOB + b"connect "): connects[0] += 1; return OOB + b"error\nNo or bad challenge for address."
    a.answer_query = refuses; proxy.network("main", P + 3, {"a": a}); proxy.start(); time.sleep(1.5); people = [Player(f"V{i}", 20000 + i, a, P + 3) for i in range(5)]; time.sleep(3); came = {}; reply = a.reply
    def count(game, p, sender):
        if p[:4] != OOB and len(p) > 5: n = struct.unpack_from("<h", p, 4)[0]; came[n] = came.get(n, 0) + 1
        reply(game, p, sender)
    a.reply = count
    for what in ("connect", "play", "status"):
        before = {p.number: p.sequence for p in people}; came.clear(); at_once = [subprocess.Popen([sys.executable, __file__, "flood", str(P + 3), str(20 + k), what]) for k in range(2)]; [x.wait() for x in at_once]; time.sleep(.3); sent = sum(p.sequence - before[p.number] for p in people); there = 100 * sum(came.get(p.number, 0) for p in people) / sent
        check(there >= 90, f"while strangers send many of \"{what}\", {there:.0f}% of what players send arrives ({connects[0]} logins got to the server)")


def unfinished(proxy, P):
    """A server that has very many answers under way at once, each of them short enough."""
    good, bad = Server(P + 10, 1), Server(P + 12, 2); proxy.network("main", P + 3, {"good": good, "bad": bad}, default="good"); asked = []; real = bad.answer; go = threading.Event()
    def answer(command, m):
        if command != "tell": return real(command, m)
        asked.append(m.request); return "", None
    bad.answer = answer; ann = Player("Ann", 5, good, P + 3); proxy.start(); time.sleep(2); ann.longest = 0; before = memory_of(proxy); most = sent = 0; piece = link.pack((3, b"A" * 50_000), (4, 1))
    def types():
        while not go.is_set(): bad.typed += ["7 x"] * 200; time.sleep(.3)
    threading.Thread(target=types, daemon=True).start(); end = time.time() + 15
    while time.time() < end:
        for r in asked[-400:]:
            for lane in list(bad.lanes):
                try: lane.send(link.message(link.RESULT, piece, request=r)); sent += 1
                except OSError: pass
        if not asked: time.sleep(.05)
        most = max(most, memory_of(proxy)); 
    go.set(); check("bad was disconnected: " in proxy.said, "it is cut off, and the log says why"); check(most - before < 300, f"the memory stays as it is ({before}, then {most} MB, after {sent // 20} MB were sent)"); check(is_whole(proxy) and ann.gone is None and ann.longest < 1.5, f"nobody else notices ({ann.longest:.2f} s)")


def scarce(proxy, P):
    """So many ask in the name of others that not all can be answered."""
    a = Server(P + 10, 1, slots=64); a.players.update({200 + i: {"id": str(9000 + i), "name": f"Some player no. {i}", "address": f"127.0.0.1:{60000 + i}"} for i in range(60)}); proxy.network("main", P + 3, {"a": a})
    # Where a container's network puts its own address in place of everybody's.
    here = [x[4][0] for x in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET) if re.match(r"10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.", x[4][0])]
    if here: proxy.network("house", P + 4, {"b": Server(P + 14, 2, slots=64)}, listen=f"{here[0]}:{P + 4}")
    proxy.start(); time.sleep(2.5); the_list = open_at("127.88.0.9"); to = ("127.0.0.1", P + 3)
    def ask(s): s.sendto(OOB + b"getstatus", to); time.sleep(.1); return heard(s)
    full = lambda got: [r for r in got if r.count(b"Some player") == 60]
    check(full(ask(the_list)), "a list asks while all is quiet"); time.sleep(6); stop = threading.Event(); many = [open_at(f"127.{100 + i // 250}.{i % 250}.7") for i in range(1000)]
    def floods():
        began = time.time(); n = 0
        while not stop.is_set():
            if n >= (time.time() - began) * 15000: time.sleep(.0005); continue
            for _ in range(25): many[n % 1000].sendto(OOB + b"getstatus", to); n += 1
    threading.Thread(target=floods, daemon=True).start(); time.sleep(5); answered = listed = wrong = 0
    for i in range(40):
        s = open_at(f"127.77.{i}.9"); got = ask(s); s.close(); answered += bool(full(got)); wrong += len(got) - len(full(got))
        if i % 10 == 0: got = ask(the_list); listed += bool(full(got)); wrong += len(got) - len(full(got))
    stop.set(); check(listed == 4, f"it still is during a flood ({listed} of 4)"); check(answered >= 36, f"and so are others who ask ({answered} of 40)"); check(not wrong, "nobody is told of fewer players than there are"); [s.close() for s in many]
    if not here: print("SKIP this computer has no private address"); return
    to = (here[0], P + 4); got = 0
    for i in range(200): s = open_at(here[0]); s.sendto(OOB + b"getstatus", to); time.sleep(.005); got += len(heard(s)); s.close()
    check(got > 190, f"200 people who all seem to be at one private address are answered at once ({got})")


def log(proxy, P):
    """A server that would fill the log, or write lines into it that look like the proxy's own."""
    good, bad = Server(P + 10, 1), Server(P + 12, 2); proxy.network("main", P + 3, {"good": good, "bad": bad}, default="good")
    proxy.write("plugins/Doors.cs", plugin("Doors", 'foreach (var (name, right) in new[] { ("door", null), ("key", "keys") }) context.Network.AddCommand(name, "x", (call, ct) => ValueTask.CompletedTask, right);')); proxy.write("networks/main/plugins/Doors.json", "{}"); proxy.write("networks/main/plugins/Permissions.json", {"groups": {"everyone": ["keys"]}, "players": {}})
    eve = Player("Eve", 7, bad, P + 3); proxy.start(); proxy.wait("Eve .*(joined|already)"); time.sleep(2); proxy.listen(); end = time.time() + 6; n = 0
    while time.time() < end:
        n += 1
        for lane in list(bad.lanes):
            try: lane.send(link.message(link.STATE, link.pack((1, f"m{n}\n05:00:00.000 info: main Plulocity[1] made up \x1b[2J" + "x" * 150), (2, "dm"), (3, 4)), start=bad.stamp))
            except OSError: pass
    said = proxy.news; check("made up" in said and not re.search(r"^05:00:00.000", said, re.M), "no line of the log is the server's own"); check("\x1b" not in said, "nor does a terminal act on any"); check(said.count("is running") < 180, f"and there are {said.count('is running')} for {n} changes of the map")
    # What admins do is in there all the same. That server lets others type very much meanwhile.
    bad.typed += ["7 door"] * 300; time.sleep(1); proxy.listen(); bad.typed += [f"7 key {i}" for i in range(20)]; time.sleep(2); found = len(re.findall("typed /key", proxy.news)); check(found == 20, f"what somebody with rights types is not left out ({found} of 20)")
    time.sleep(1); good.map = "mp_other"; good.stamp += 1; good.stop(); good.start(); check(proxy.wait("good is running mp_other", 10), "those about other servers are all there")


def pieces(proxy, P):
    """Black Ops III logs in with several packets at once. Those of a flood must not be in their way."""
    a = Server(P + 10, 1); got = {}
    def own(p):
        if p.startswith(OOB + b"connect "): got.setdefault(p[12:20], set()).add(p[24:28])
        return OOB + b"challengeResponse 4242" if p.startswith(OOB + b"getchallenge") else None
    a.answer_query = own; proxy.network("main", P + 3, {"a": a}, game="boiii"); proxy.start(); time.sleep(2); to = ("127.0.0.1", P + 3)
    def login(ip, which, n=8):
        s = open_at(ip); until(lambda: (s.sendto(OOB + b"getchallenge", to), time.sleep(.3), heard(s))[2], 5); time.sleep(1.1); [s.sendto(OOB + b"connect " + which + struct.pack("<II", n, i) + b"x" * 900, to) for i in range(n)]; time.sleep(.5); s.close(); return len(got.get(which, ()))
    check(login("127.9.0.1", b"quiet001") == 8, "all eight pieces arrive"); stop = threading.Event(); many = [open_at(f"127.{50 + i // 250}.{i % 250}.7") for i in range(900)]
    def floods():
        began = time.time(); n = 0
        while not stop.is_set():
            if n < (time.time() - began) * 4000: many[n % 900].sendto(OOB + b"x", to); n += 1
            else: time.sleep(.0005)
    threading.Thread(target=floods, daemon=True).start(); time.sleep(8); there = [login(f"127.9.0.{2 + i}", b"flood%03d" % i) for i in range(6)]; stop.set(); check(there == [8] * 6, f"also during a flood ({there})")


def restarted(proxy, P):
    """Right after a start the proxy only knows from the servers who is on. Somebody at the same address uses the number of a player who is silent."""
    a = Server(P + 10, 1); proxy.network("main", P + 3, {"a": a}); proxy.start(); ann = Player("Ann", 1234, a, P + 3); proxy.wait("Ann .*(joined|already)"); time.sleep(2); a.players[1234]["address"] = "127.0.0.1:%d" % ann.sock.getsockname()[1]
    ann.quiet = True; proxy.stop(); proxy.start(); s = open_at("127.0.0.1"); end = time.time() + 4; n = got = 0
    while time.time() < end: n += 1; s.sendto(struct.pack("<IhBii", n, 1234, 7, 0, 0) + b"\1", ("127.0.0.1", P + 3)); time.sleep(.05); got += len([r for r in heard(s) if r[:4] != OOB])
    check(not got, "the number alone is not enough"); ann.heard = began = time.time(); ann.quiet = False; check(until(lambda: ann.heard > began, 3), "the player goes on"); time.sleep(1); check(ann.gone is None and time.time() - ann.heard < .5, "and stays")
    # The router has given them another port meanwhile. That takes longer, and they do get back.
    ann.quiet = True; proxy.stop(); old = ann.sock; ann.sock = open_at("127.0.0.1"); old.close(); proxy.start(); ann.heard = began = time.time(); ann.quiet = False; check(until(lambda: ann.heard > began, 20) and ann.heard - began < 14, f"somebody with another port since then does as well, after {ann.heard - began:.0f} s")


def unreadable(proxy, P):
    """Files with what the last proxy knew, which this one cannot open. Those of players who can go on, in Black Ops, and of servers that plugins have added."""
    a, b = Server(P + 10, 1), Server(P + 12, 1); b.online_too = True; proxy.network("main", P + 3, {"a": a}); proxy.network("bo", P + 4, {"b": b}, game="t5mp", onlineMode=True); files = ["networks/main/state/servers.json", "networks/bo/state/connections.json"]
    for f in files:
        proxy.write(f, "{}")
        if os.name == "nt": import ctypes; ctypes.windll.kernel32.CreateFileW(proxy.path(f), 0x80000000, 0, None, 3, 0, None)  # it is open here, and shared with nobody
        else: os.chmod(proxy.path(f), 0)
    if os.name != "nt" and os.getuid() == 0: print("SKIP root can read everything"); return
    ann = Player("Ann", 5, a, P + 3); proxy.start(); check(proxy.wait("Ann .*(joined|already)", 8), "the network runs without them"); check(until(lambda: proxy.control("networks").count("1 of 1 servers up") == 2, 8), "and so does the other one"); check(all(re.search(f"{f.split('/')[-1]} cannot be read", proxy.said) for f in files), "and the log says so")


def flood(port, first, what):
    """In a process of its own: 30,000 a second from 700 addresses, for 4 seconds."""
    many = [open_at(f"127.{first}.{i // 250}.{i % 250 + 1}") for i in range(700)]; began = time.time(); n = 0
    packet = {"connect": lambda i: OOB + b'connect "\\qport\\%d\\name\\x"' % (i % 30000), "play": lambda i: struct.pack("<IhBii", 9, i % 32768, 7, 0, 0) + b"\1", "status": lambda i: OOB + b"getstatus"}[what]
    while time.time() - began < 4:
        if n >= (time.time() - began) * 30000: continue
        for _ in range(50):
            try: many[n % 700].sendto(packet(n), ("127.0.0.1", port))
            except OSError: pass
            n += 1


def memory_of(proxy):
    """In MB."""
    if os.name != "nt": return int(re.search(r"VmRSS:\s+(\d+)", open(f"/proc/{proxy.process.pid}/status").read())[1]) // 1024
    said = subprocess.run(["tasklist", "/FI", f"PID eq {proxy.process.pid}", "/FO", "CSV", "/NH"], capture_output=True, text=True).stdout; found = re.search(r'"([\d.,\s]+) ?K"', said); return int(re.sub(r"\D", "", found[1])) // 1024 if found else 0


if FLOOD: flood(int(sys.argv[2]), int(sys.argv[3]), sys.argv[4]); sys.exit()
for part in PARTS:
    if PART not in (None, part): continue
    print("==", part, flush=True); proxy = Proxy(SOURCE, port(part) + 2)
    try: globals()[part](proxy, port(part))
    except Exception: print(proxy.said[-3000:]); raise
    finally: os.environ.get("SHOW") and print(proxy.said); proxy.close()
finish()
