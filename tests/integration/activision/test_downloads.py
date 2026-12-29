"""Downloads in Call of Duty, United Offensive, Call of Duty 2 and CoD2x: see support/downloading.py.

pure: Call of Duty 2 and CoD2x with sv_pure 1, between servers with other files, for which the game has to leave and join again.
Emulated players answer the file check as a game that has used no file, and cannot log in, so this goes as far as that.
"""
import os, re, struct, subprocess, threading, time
import player as t
import downloading as d
from downloading import Downloading, check, control, join, on, run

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


class Checked(Downloader):
    proof = None  # else what they answer
    def message(s, seq, message):
        states = s.states; super().message(seq, message)
        if s.states == states: return
        body = t.inflate(t.scramble(message[4:], (seq ^ s.challenge) & 255, s.sent.get(s.server_ack, b""))); end = body.rstrip(b"\0").rfind(b"\7")
        s.say("cp @ " + (s.proof or str(struct.unpack_from("<i", body, end - 4)[0])))


def pure(_):
    said = lambda: subprocess.run(["docker", "logs", "--since", "20s", f"{os.environ['CONTAINERS']}-alpha"], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True).stdout
    p = join(Checked, 9000 + int(time.time()) % 900); at = lambda: (re.search(r":%d on (\w+)" % p.sock.getsockname()[1], control("main sessions")) or [0, ""])[1]; p.play(3)
    states, number = p.states, p.reliable; p.log.clear(); threading.Thread(target=d.send, args=(p, 1)).start(); ok = p.play(20, lambda: p.states > states); p.play(3)
    order = [c for n, c in sorted(p.commands.items()) if n > number and c.startswith(b"v activeAction")]; check(ok and order == [b'v activeAction "disconnect; wait 250; reconnect"'], f"is told what to do in the next map ({order})")
    check(any(b"loadingnewmap\nmp_carentan" in x for x in p.log) and p.map == "mp_carentan" and p.states == states + 1, f"and gets the map of alpha once more ({p.map}, {p.states - states})"); check(on(0, p.qport) == 4 and at() == "alpha" and not on(1, p.qport), "is in the game there, past the file check, and bravo knows nothing of them")
    p.say("disconnect"); p.play(.3); time.sleep(2); p.read(); p.log.clear(); check((on(0, p.qport) or 0) < 2, "alpha has let go of them")
    for _ in range(2): p.sock.send(t.OOB + b"getchallenge 0"); time.sleep(1.5); p.read()
    check(at() == "bravo" and any(x.lower().startswith(b"challengeresponse") for x in p.log), f"logs in on bravo, which answers ({at()}, {[x[:20] for x in p.log]})")
    Checked.proof = "12345 1"
    print("  ", t.ask(0, "import", payload=t.blob(9950, 7, "Impure"))[:2]); q = Checked(9950, 0, 7); q.play(8, lambda: any(b"UNPURE" in c for c in q.commands.values())); time.sleep(1); check("1 of the 1 .iwd files" in said(), "alpha says why it throws someone out who has other files")


d.pure = pure  # by name, as the others
run(Downloader)
