"""Downloads in Call of Duty, United Offensive, Call of Duty 2 and CoD2x: see support/downloading.py."""
import re, struct
import player as t
from downloading import Downloading, run

DOWNLOAD, KIND, NAMES = (5, ".iwd", "sv_referencedIwdNames") if t.SECOND else (6, ".pk3", "sv_referencedPakNames")


class Downloader(Downloading):
    def message(s, seq, message):
        states = s.states; super().message(seq, message)
        if len(message) < 5: return
        body = t.inflate(t.scramble(message[4:], (seq ^ s.challenge) & 255, s.sent.get(s.server_ack, b""))); at = 0
        if s.states != states: s.new_map(body, lambda info: [n + KIND for n in info.get(NAMES, "").split() if not re.match(r"(?i)(main|uo)/(pak|localized_|iw_)", n)]); s.moves = not s.name; return
        while body[at:at + 1] == bytes([DOWNLOAD]): at = s.block(body, at + 1)  # several in one message, if there is room

    def begin(s): s.say(f"download {s.name}")
    def redirected(s): s.say("wwwdl ack")
    def complete(s): s.say("wwwdl done")
    def all_done(s): s.say("donedl")

    def block(s, body, at):
        """Takes one, and returns where the next starts."""
        number, = struct.unpack_from("<h", body, at); at += 2
        if number == -1: end = body.index(b"\0", at); s.redirect(body[at:end].decode(), *struct.unpack_from("<ii", body, end + 1)); return end + 9
        if number == 0:
            size, = struct.unpack_from("<i", body, at); at += 4
            if size < 0: s.log.append(b"refused: " + body[at:body.index(b"\0", at)]); s.name = None; return len(body)
            s.size = size
        length, = struct.unpack_from("<h", body, at); at += 2
        if number == s.expected and s.name:
            s.data += body[at:at + length]; s.say(f"nextdl {number}"); s.expected += 1
            if not length: s.done()
        return at + length


run(Downloader)
