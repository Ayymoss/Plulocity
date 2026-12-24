"""Summarise a proxy capture without printing payloads.

capture.py FILE SESSION [FROM TO]   FROM/TO are UTC HH:MM:SS
Without a window: every out-of-band packet plus sequence jumps.
With a window: every packet in it.
"""
import re, struct, sys
from datetime import datetime, timezone

def records(path):
    data = open(path, "rb").read()
    at = 0
    while at + 14 <= len(data):
        ms, session = struct.unpack_from("<qi", data, at)
        direction, n = chr(data[at + 12]), data[at + 13]
        at += 14
        server = data[at:at + n].decode()
        at += n
        if at + 4 > len(data): return
        (size,) = struct.unpack_from("<i", data, at)
        at += 4
        if at + size > len(data): return
        yield ms, session, direction, server, data[at:at + size]
        at += size

SAFE = (b"loadingnewmap", b"disconnect", b"error", b"requeststats", b"XX", b"print")

def main():
    path, want = sys.argv[1], int(sys.argv[2])
    window = sys.argv[3:5] if len(sys.argv) > 4 else None
    last = {}
    for ms, session, d, server, p in records(path):
        if session != want: continue
        t = datetime.fromtimestamp(ms / 1000, timezone.utc).strftime("%H:%M:%S.%f")[:-3]
        inside = window is None or window[0] <= t <= window[1]
        if p[:4] == b"\xff" * 4:
            name = re.match(rb"[A-Za-z0-9_]*", p[4:28]).group()
            body = repr(p[4:]) if name.startswith(SAFE) else ""
            if inside: print(t, d, server, "OOB", name.decode("latin-1"), len(p), body)
            continue
        raw = struct.unpack_from("<I", p)[0]
        frag, seq = raw >> 31, raw & 0x7FFFFFFF
        prev = last.get(d)
        last[d] = seq
        jump = prev is not None and not (seq == prev + 1 or (frag and seq == prev))
        if inside and (window or jump or prev is None):
            print(t, d, server, "seq", seq, "frag" if frag else "", len(p), "JUMP from %s" % prev if jump else "", p[4:12].hex() if d == "S" and frag else "")

if __name__ == "__main__":
    main()
