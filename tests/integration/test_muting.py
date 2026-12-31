"""Does a game keep what a muted player says from the others, and its log still have it? Straight to a running server, without a proxy:

test_muting.py    with HOST, PORT, AGENT and GATEWAY of the server, PLULOCITY_KEYS, and on PYTHONPATH support and the folder of the game's player.py.
                  World at War has none, and needs STACK_GAME=t4mp or t4sp.
"""
import os, random, re, sys, threading, time
import link; link.only_for = lambda *stacks: None  # it is told where to go
from link import ADMIN, EVENT, STATE, AsProxy, one, pack, person, text, unpack, unzigzag

HOST, PORT, AGENT, GATEWAY = os.environ["HOST"], int(os.environ["PORT"]), int(os.environ["AGENT"]), os.environ["GATEWAY"]; T4 = os.environ.get("STACK_GAME", "").startswith("t4"); failed = 0
def check(ok, what): global failed; failed += not ok; print("PASS" if ok else "FAIL", what, flush=True)
def ask(command, arg="-", payload=b""): return link.ask(AGENT, command, arg, payload, host=HOST)
number = lambda q: q  # by which the server knows them
def me(q): q = number(q); m = re.search(rf"\| slot=(\d+) state=(\d) qport={q} .*?client_server_id=(\w+) reliable=(\d+)/(\d+)", ask("status")[1]); return dict(zip("slot state id rel ack".split(), m.groups())) if m else {}
def ident(): return int(re.search(r"server_id=(\w+)", ask("status")[1])[1], 16)

if T4:
    from bot_player import Bot, Crowd, blob
    crowd = Crowd()
    def join(q, name): ok = ask("import", payload=blob(q, 7, GATEWAY, name=name)); p = Bot(name, q, (HOST, PORT), server_id=7); crowd.add(p); return ok, p
    def run(seconds): crowd.run(seconds)
    def say(p, line): p.say_command(line)
    settle = lambda: None
else:
    import player
    if "boiii" in player.__file__: number = player.account
    for module in [m for m in sys.modules.values() if getattr(m, "__file__", None) and "player" in os.path.basename(m.__file__) and hasattr(m, "GATEWAY")]: module.GATEWAY = GATEWAY
    player.Player.go = lambda s, port: (s.sock.connect((HOST, PORT)), s.sock.setblocking(False)); players = []; typed = {}
    def join(q, name): ok = ask("import", payload=player.blob(q, 7, name)); p = player.Player(q, PORT, 7); players.append(p); return ok, p
    def run(seconds):
        end = time.time() + seconds
        while time.time() < end: [(p.tick(), p.read()) for p in players]; time.sleep(.02)
    def say(p, line):
        import struct
        if hasattr(p, "sent"): p.sent[max(p.sent) + 1] = line.encode()
        elif hasattr(p, "typed"): p.synchronise(me(p.qport)); p.type(line, 3)
        else: typed[p] = typed.get(p, 0) + 1; p.reliable = int(me(p.qport)["rel"]); [(p.sock.send(struct.pack("<IHBii", p.sequence, p.qport & 0xFFFF, p.server_id & 255, p.ack, p.confirmed()) + b"\0\x1a" + struct.pack("<i", typed[p]) + line.encode() + b"\0"), setattr(p, "sequence", p.sequence + 1), time.sleep(.02)) for _ in range(3)]
    def settle():  # they say which map they have loaded
        for p in players: p.server_id = ident()
        run(1)
        for p in players: p.server_id ^= 8
        run(.5)
        for p in players: p.server_id ^= 8
        run(1.5)

heard, logged, states, gone = [], [], [], {}; lane = AsProxy(AGENT, HOST, lane=ADMIN, since=(0, 0)); lane.stream.settimeout(None)
def listen():
    try:
        while True:
            m = lane.read()
            if m.type == "proxy.chat": heard.append((unzigzag(one(m.fields, 1)), text(m.fields, 2), one(m.fields, 3), one(m.fields, 4)))
            elif m.type == "log": logged.append(one(m.fields, 1, b"").decode("latin-1"))
            elif m.type == "proxy.typed": heard.append(("typed", text(m.fields, 2)))
            elif m.type == "player.left": gone[one(m.fields, 1)] = one(m.fields, 4)
            elif m.kind == STATE: states[:] = [unpack(m.body)]
    except OSError: pass
def stay():
    while True:
        try: lane.send(link.message(link.ALIVE, pack((1, 5))))
        except (OSError, ValueError): return
        time.sleep(3)
for work in (listen, stay): threading.Thread(target=work, daemon=True).start()

base = random.randrange(1000, 30000); a = b = None
try:
    ok, a = join(base, "Talker"); check(ok[0], f"one is in ({ok[1]})"); ok, b = join(base + 1, "Hearer"); check(ok[0], f"and another ({ok[1]})")
    early = ask("tell", str(number(base + 1)), b"early word"); before = me(base + 1); run(8); settle(); run(2); check(me(base).get("state") == me(base + 1).get("state") and early[0], f"what someone is told while they load is taken {early[:2]}, state {before.get('state')} then, {me(base + 1).get('state')} now")
    has = lambda p, word: any(word.encode() in (c if isinstance(c, bytes) else str(c).encode("latin-1", "replace")) for c in getattr(p, "commands", {}).values())
    reads = bool(getattr(b, "commands", None)); reads and check(has(b, "early word"), "and they see it once they are in")
    if not reads: run(8)  # until the game has said what it says to everyone who arrives
    counted, kept = {}, {}
    def phase(word, muted, command="say", team=0):
        """What somebody says, and who gets it."""
        # Where these players cannot read, by how many commands they are sent. The game has some of its own to send, so it is said three times.
        times = 1 if reads else 3
        def sent(what): before = [int(me(q)["rel"]) for q in (base, base + 1)]; [(what(), run(1.2)) for _ in range(times)]; return [int(me(q)["rel"]) - was for q, was in zip((base, base + 1), before)]
        usual = [0, 0] if reads else sent(lambda: None); n, l = len(heard), len(logged); da, db = (x - y for x, y in zip(sent(lambda: say(a, f"{command} {word}")), usual))
        lines = [x for x in logged[l:] if word in x]; chat = [h for h in heard[n:] if word in h[1]]; seen = has(b, word) if reads else db >= 2
        # A copy of somebody has the last commands that they were sent, as text. That says it for certain, where a game sends many of its own.
        if not reads: kept[word] = [(ask("export", str(number(q)))[2] or b"").count(word.encode()) for q in (base, base + 1)]; kept[word][0] = max(0, kept[word][0] - 1); print(f"     that often in the copies of both, without what the first typed last: {kept[word]}")
        got = [c for p in (a, b) for c in getattr(p, "commands", {}).values() if word.encode() in (c if isinstance(c, bytes) else str(c).encode("latin-1", "replace"))]
        print(f"     {command} {word}: {got} sent {da} more to the one who said it and {db} more to the other than usual ({usual}), log {lines}, proxy told {chat}")
        counted[word] = db; seen = seen or not reads and not muted  # those are compared in the end
        if not muted: check(seen and lines and chat and not chat[0][3], f"{word}: the other gets it, and the log" if reads else f"{word}: the log has it, and the proxy")
        else: check(not seen and not has(a, word) if reads else not any(kept[word]) if all(kept["openly"]) else db < 2 and da < times, f"{word}: nobody gets it"); check(len(lines) == times, f"{word}: the log has it once"); check(len(chat) == times and chat[0][3] == 1, f"{word}: the proxy is told, and that nobody saw it")
        return lines
    check("mute" in [str(c, "ascii") for c in lane.hello.get(5, [])], "the server says that it can mute"); first = phase("openly", False); check(ask("mute", str(number(base)), b"1")[0], "muted"); second = phase("silently", True); os.environ.get("STACK_GAME") in ("t4sp", "t5sp") or phase("teamwise", True, "say_team")  # those have no team chat
    same = lambda lines, word: re.sub(r"^[\s\d:]+", "", lines[0]).replace(word, "WORD") if lines else None
    check(same(first, "openly") == same(second, "silently"), f"both lines look the same in the log: {same(first, 'openly')!r}, {same(second, 'silently')!r}")
    run(.5); check(any(one(unpack(p), 13) and text(unpack(p), 3) == "Talker" for p in states[0].get(5, [])), "the state says who is muted"); n = len(heard); ask("register", "probe"); say(a, "say /probe x"); run(1); check(("typed", "probe x") in heard[n:], "commands in the chat still work")
    w = me(base + 1); say(b, "say other"); run(1.5); check(any(h[1].endswith("other") and not h[3] for h in heard) and (not reads or has(a, "other")), "and others are not muted"); ask("mute", str(number(base)), b"0"); phase("again", False)
    # A game can hold some of them back, so how many it is does not matter, but that there are more.
    if all(kept.get("openly", [0])): check(all(kept.pop("openly")) and all(kept.pop("again")) and not any(any(k) for k in kept.values()), "both are only sent what is not muted")
    else: reads or check(min(counted["openly"], counted["again"]) > max(n for w, n in counted.items() if w not in ("openly", "again")), f"the other is only sent what is not muted {counted}")
    # As a plugin has it done. Admin tools are to hear that it was no wish of theirs.
    visit = {text(v, 3): one(v, 1) for v in map(unpack, states[0].get(5, []))}; answer = ask("kick", str(number(base)), b"enough"); run(3); check(answer[0] and gone.get(visit.get("Talker")) == 2 and visit.get("Hearer") not in gone, f"whoever is removed leaves as kicked {answer[:2]}, {gone}, {visit}")
finally:
    for q in (base, base + 1): ask("release", str(number(q)))
sys.exit(bool(failed))
