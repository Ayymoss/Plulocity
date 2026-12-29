"""Downloads in Call of Duty 4 (CoD4x), which go over its second channel: see support/downloading.py."""
import struct
from downloading import Downloading, run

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


run(Downloader)
