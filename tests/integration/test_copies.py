"""Copies of players that no server which runs as it should would send: test_copies.py GAME PORT [HOST], with the game's folder in PYTHONPATH.

A copy comes from another server, which may be in somebody else's hands. The agent has to refuse what the game would use as an
index, a length or a pointer, without touching a slot, and the server goes on.
"""
import os, random, struct, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
import link; link.only_for = lambda *_: None  # nothing in here is of a certain stack
GAME, PORT, HOST = sys.argv[1], int(sys.argv[2]), sys.argv[3] if len(sys.argv) > 3 else "127.0.0.1"
if GAME[:2] == "t4": import bot_player as t
else: import player as t
failed = []
def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)
def ask(command, arg="-", payload=b"", **k): return link.ask(PORT, command, arg, payload, host=HOST, **k)

# Where things are in a copy: the head, the numbers before the address, the address and its kind, and what comes between that and the player's
# structure. Then in that structure: its start, the number of the last command, how many are kept, and for games that keep them in one
# room, where that room and the places in it are, and how far apart those are. Last, single numbers that are only used by this game.
T5, T6 = dict(ring=(0xB18, 0x4B1C, 12)), dict(ring=(0xB30, 0x4B34, 12))
GAMES = {
    "cod1": dict(numbers=6, address=20, start=0xC, said=0x1060C, kept=64), "cod2": dict(numbers=6, address=20, start=0xC, said=0x2080C),
    "cod4x": dict(numbers=5, address=32, between=12 + 8 * 1204 + 12 + 52 + 52, start=0x384, said=0x20B84),
    "iw4x": dict(numbers=5, address=20, start=0x670, said=0x20E70), "iw5mp": dict(numbers=5, address=24, start=0x670, said=0x20E70),
    "t4mp": dict(numbers=6, address=24, start=0x6EC, said=0x20EEC), "t4sp": dict(numbers=6, address=24, start=0x6F0, said=0x110F0),
    "t5mp": dict(numbers=6, address=16, start=0x718, said=0x511C, **T5), "t5sp": dict(numbers=6, address=16, start=0x71C, said=0x10F1C),
    "t6mp": dict(numbers=5, address=20, kind=8, start=0x730, said=0x5134, **T6),
    "boiii": dict(numbers=6, address=16, kind=8, start=0x828, said=0x5030, ring=(0x828, 0x4830, 16)),
}
GAMES.update(coduo=GAMES["cod1"], cod2x=GAMES["cod2"], t6zm=GAMES["t6mp"]); g = {"head": 36, "between": 0, "kept": 128, "kind": 0, "ring": None, **GAMES[GAME]}
ADDRESS = g["head"] + 4 * g["numbers"]; PLAYER = ADDRESS + g["address"] + g["between"]
def inside(offset): return PLAYER + offset - g["start"]
def with_numbers(*pairs):
    b = bytearray(good)
    for at, n in pairs: struct.pack_into("<i", b, at, n)
    return bytes(b)

NUMBER = random.choice(getattr(t, "HIGH", range(-30000, -20000))) if GAME != "boiii" else random.randrange(20000, 30000)  # as half of all players have
good = t.blob(NUMBER, 7, HOST, name="Copied") if GAME[:2] == "t4" else t.blob(NUMBER, 7, "Copied"); ACCOUNT = t.account(NUMBER) if GAME == "boiii" else NUMBER  # what the server knows their connection by
said = inside(g["said"]); confirmed, sent, seen = said + 4, said + 8, said + 12; kept = g["kept"]; low, high = -(1 << 31), (1 << 31) - 1
harmful = {
    "no messages sent yet": [(g["head"], 0)], "a negative message number": [(g["head"], -5)], "one that is far too high": [(g["head"], high)],
    "a negative number of commands": [(said, -1), (confirmed, -1), (sent, -1)], "more commands than are kept": [(said, kept + 1)], "very many commands": [(said, high)], "more confirmed than said": [(confirmed, 5)],
    "a negative number of confirmed ones": [(confirmed, low)], "many more sent than said": [(sent, high)], "far fewer sent than said": [(said, 1000), (confirmed, 1000)], "a negative number of the last message seen": [(seen, -1)], "one that was never sent": [(seen, 100000)],
    "the address of a bot": [(ADDRESS + g["kind"], 0)], "the server's own address": [(ADDRESS + g["kind"], 2)], "an address of an unknown kind": [(ADDRESS + g["kind"], 77)],
}
if g["ring"]:
    room, places, apart = g["ring"]
    harmful |= {"a place for the next command before the room": [(inside(room + 0x4000), -100)], "one after it": [(inside(room + 0x4000), 0x4001)], "a command that is not in the room": [(inside(places), 0x7F000000)], "the last one just after it": [(inside(places + 127 * apart), 0x4001)]}
if GAME == "boiii": harmful["one far away, in the upper half"] = [(inside(g["ring"][1]) + 4, 1)]
else: harmful["a connection number that is none"] = [(g["head"] + 12, 1 << 20)]
if GAME == "cod4x":
    at = ADDRESS + 32; pieces = at + 12
    harmful |= {"a second channel that begins below zero": [(at + 4, -5)], "one that ends before it begins": [(at, 1), (at + 4, 5)], "one with more pieces than there are": [(at, 9)], "one with very many": [(at, 0x100000)], "a piece that is too long": [(pieces, 1201)], "one with a negative length": [(pieces + 1204, -1)], "a negative number of the next piece": [(at + 8, -1)]}
if GAME == "cod4x": harmful |= {"a second channel that is far too high": [(at, high), (at + 4, high - 1)], "one that expects far too much": [(at + 8, high)]}
if g["ring"]: harmful["a command without a text that they have yet to confirm"] = [(said, 3)]
STATISTICS = {"t5mp": (0x7C26C, 0x5CE49, 0x556C), "t5sp": (0x3EE58, 0x3E9D5, 0x11370), "t6mp": (0x4E044, 0x40298, 0x558C + 0x48), "t6zm": (0x4E044, 0x40298, 0x558C + 0x48)}
if GAME in STATISTICS: at, begin, end = STATISTICS[GAME]; harmful |= {"statistics told up to before their start": [(inside(end) + at - begin, -4)], "and up to far after their end": [(inside(end) + at - begin, 0x7000000)]}

before = ask("status")[1]; check(before != "", f"the server answers: {before[:60]}")
for what, numbers in harmful.items():
    ok, why, _ = ask("import", payload=with_numbers(*numbers)); check(not ok and why.startswith("the copy's"), f"{what}: {'taken' if ok else why}")
    if ok: ask("release", str(ACCOUNT)); time.sleep(1)
check(f"qport={ACCOUNT} " not in ask("status")[1] and ask("status")[1].count("slot=") == before.count("slot="), "none of them took a slot")
if not g["ring"]:  # the commands' texts, up to the times and types behind each
    b = bytearray(good); b[inside(g["start"]) + 1200:said] = bytes(x or 65 for x in good[inside(g["start"]) + 1200:said])
    ok, why, _ = ask("import", payload=bytes(b)); check(ok, f"texts without an end get one: {why}"); time.sleep(2); check(ask("status")[0], "and the server goes on"); ask("release", str(ACCOUNT)); time.sleep(1)
def imported(*more, progress="-"):
    lane = link.AsProxy(PORT, HOST)
    try: return lane.ask("agent.import", link.pack((1, progress), (2, good), (3, 5000), *more))[:2]
    finally: lane.close()
# How far they had got when their server died. The player can have written any of it, and it takes the place of what the copy says.
rest = {"cod4x": ("0,0", (f"{high},0", f"0,{high}", "-7,0", "70000,0")), "boiii": ("1", ("70000", "-1"))}.get(GAME, ("", ()))
def with_rest(first, last=rest[0]): return first + ("," + last if last else "")
for progress in [with_rest(p) for p in (f"{high},0", "2000000,0", f"501,{high}", "501,70000", "501,-7", "-5,0")] + [with_rest("501,0", r) for r in rest[1]] + ["x", "501"]:
    outcome, why = imported(progress=progress)
    # What is behind the copy is only as old as a proxy that has just started, and the copy counts then.
    mended = any(n.startswith("-") for n in progress.split(",")) and not (GAME == "boiii" and progress.endswith("-1"))
    check((outcome == 0) if mended else (outcome == 1 and why.startswith("how far they had got")), f"a rescue at {progress}: {why}")
    if outcome == 0:
        status = ask("status")[1]; mine = next(p for p in status.split(" | ") if "arriving=1" in p); check("out=-" not in mine and "reliable=-" not in mine, f"goes on from the copy: {mine[:110]}"); ask("release", str(ACCOUNT)); time.sleep(.6)
outcome, why = imported(progress=with_rest("620,40")); check(outcome == 0, f"a rescue some way after the copy: {why}"); ask("release", str(ACCOUNT)); time.sleep(.6)
for what, more, taken in (("as 5", [(6, "5")], False), ("with another connection number", [(8, link.zigzag(ACCOUNT + 1))], False), ("with 0 as that", [(8, 0, True)], False), ("with theirs", [(8, link.zigzag(ACCOUNT))], True)):
    outcome, why = imported(*more); check((outcome == 0) == taken and (taken or why in ("the copy is of somebody else", "the copy is of another connection")), f"{what}: {why}"); time.sleep(.5)
check(f"qport={ACCOUNT} " in ask("status")[1], "a copy as it should be is taken"); ask("release", str(ACCOUNT))
print("PASS" if not failed else f"FAIL {len(failed)}"); sys.exit(bool(failed))
