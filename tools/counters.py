"""How the two counters in players' packets go, from a proxy's capture: counters.py FILE. Prints numbers only, no packets and nobody's name or id.

What a player sends begins with its own number (4), who they are (2), the map (1) and the last message they have from the server (4).
For Call of Duty 1 to Modern Warfare 3 and Black Ops II, but not Black Ops III and CoD4x."""
import collections, struct, sys
from capture import records

last, sent, rate, steps, lags, breaks, odd = {}, {}, collections.Counter(), collections.Counter(), [], [], collections.Counter()
for ms, session, direction, server, p in records(sys.argv[1]):
    if len(p) < 11 or p[:4] == b"\xff" * 4: continue
    number, = struct.unpack_from("<I", p)
    if direction == "S": sent[session] = max(sent.get(session, 0), number & 0x1FFFFFFF); continue
    if number >> 29: odd["pieces"] += 1; continue
    ack, = struct.unpack_from("<i", p, 7); rate[session, ms // 1000] += 1
    if session in last:
        was, before, had = last[session]; steps[number - was if -3 < number - was < 6 else "more" if number > was else "less"] += 1
        if ms - before > 1000: breaks.append((ms - before, number - was, ack - had, sent.get(session, 0) - ack))
        if ack < had: odd["last message goes back"] += 1
    if session in sent:
        lags.append(sent[session] - ack)
        if ack > sent[session]: odd["has a message that was not sent"] += 1
    last[session] = number, ms, ack
lags.sort(); at = lambda q: lags[min(len(lags) - 1, int(len(lags) * q))] if lags else None
print(f"{len(last)} sessions, {sum(rate.values())} packets, at most {max(rate.values(), default=0)} in a second")
print("own number goes up by", dict(steps.most_common(8))); print("messages behind the server: half", at(.5), "| 99 of 100", at(.99), "| most", at(1), "| least", at(0)); print("odd:", dict(odd))
for ms, up, more, behind in sorted(breaks)[-12:]: print(f"  after {ms / 1000:.1f} s of silence: own number +{up}, last message +{more}, {behind} behind")
