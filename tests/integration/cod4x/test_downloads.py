"""Downloads in Call of Duty 4 (CoD4x), which go over its second channel: see support/downloading.py.

rejoin: moves to another mod, for which the game has to leave and join again. Emulated players cannot log in, so this goes as far as that.
same: a move between two servers that both have charlie's mod.
"""
import re, socket, struct, threading, time
import downloading as d
from downloading import Downloading, check, control, join, on, run

DOWNLOAD, PIECE = 5, 1 << 20


def files(info):
    """As FS_CompareFFs has it, a custom map's own file is named without its folder."""
    for name in info.get("sv_referencedIwdNames", "").split():
        if name.startswith(("mods/", "usermaps/")): yield name + ".iwd"
    for name in info.get("sv_referencedFFNames", "").split():
        if name.startswith("mods/"): yield name + ".ff"
        if name.startswith("usermaps/"): map = name[9:]; yield f"usermaps/{map.removesuffix('_load')}/{map}.ff"


class Downloader(Downloading):
    def tell(s, what, more=b""): s.to_send.append(struct.pack("<iiB", 5 + len(more), DOWNLOAD, what) + more)
    def begin(s): s.feed = None; s.tell(0, s.name.encode() + b"\0")
    def all_done(s): s.tell(1)
    def complete(s): s.tell(5)
    def redirected(s): pass

    def large(s, body):
        super().large(body); kind, = struct.unpack_from("<i", body)
        if kind == 1:
            s.new_map(body, files)
            if not s.name: s.say(f"cp @ L0 {s.map_id} {s.feed}")  # that it uses no files that the server does not have. Some mods insist on sv_pure
        if kind == DOWNLOAD and s.name: s.take(body[4], body[5:])

    def take(s, what, body):
        if what == 3: s.log.append(b"refused: " + body.split(b"\0")[0]); s.name = None
        elif what == 2: end = body.index(b"\0"); s.redirect(body[:end].decode(), *struct.unpack_from("<ii", body, end + 1))
        elif what == 1: s.size, = struct.unpack_from("<i", body); s.ask()
        elif what == 0 and not s.www:
            at, length = struct.unpack_from("<iH", body)
            if at == len(s.data) and length: s.data += body[6:6 + length]
            elif not length: s.done() if len(s.data) == s.size else s.ask()

    def ask(s): s.tell(3, struct.pack("<ii", len(s.data), PIECE))


def rejoin(kind):
    p = join(kind, 7000 + int(time.time()) % 900); at = lambda: re.search(r":%d on (\w+)" % p.sock.getsockname()[1], control("main sessions"))
    states = p.states; number = p.reliable; threading.Thread(target=d.send, args=(p, 2)).start(); check(p.play(20, lambda: p.states > states and p.is_in(0)), "loads the map of alpha once more, and is in the game there")
    order = [c for n, c in sorted(p.commands.items()) if n > number and c[:1] in b"vl"]; check([c[:1] for c in order] == [b"v", b"l"] and order[0] == b'v activeAction "disconnect; wait 250; reconnect"', f"was told what to do then, before the map ({order})"); check(p.info.get("fs_game") == "" and p.surprises == 0, "with the same mod")
    check(on(0, p.qport) == 4 and at()[1] == "alpha" and not on(2, p.qport), "charlie knows nothing of them"); p.play(3); check(on(0, p.qport) == 4, "whoever does not leave plays on")
    p.say("disconnect"); p.play(.3); time.sleep(2); p.read(); p.log.clear(); check((on(0, p.qport) or 0) < 2, "alpha has let go of them while their game waits")
    for _ in range(3): p.sock.send(d.t.OOB + b"getchallenge 0"); time.sleep(2); p.read()
    check((at() or [0, 0])[1] == "charlie", "logs in on charlie"); check(any(x.lower().startswith(b"challengeresponse") for x in p.log), f"which answers ({[x[:20] for x in p.log]})")


def same(kind):
    """Between two servers with the same mod, for which bravo and charlie both need it. As ever, without leaving."""
    p = join(kind, 8000 + int(time.time()) % 900, server=1); p.has = [*p.has, *p.asked]; number = p.reliable; d.move(p, 2, 60); check(not any(c[:1] == b"v" and b"activeAction" in c for n, c in p.commands.items() if n > number), "was not told to leave"); p.say("disconnect"); p.play(1)


d.rejoin, d.same = rejoin, same  # by name, as the others
run(Downloader)
