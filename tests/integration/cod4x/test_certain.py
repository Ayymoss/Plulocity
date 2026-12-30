"""Whose id counts as confirmed by Steam: run.py test_certain. As the others here on a stack whose servers have no Steam, so what it would have said comes with the player."""
import struct, subprocess, time
import player as t
from link import ADMIN, STATE, AsProxy, state

failed = []; real, other = 76561190000000001, 2310346613000009999
def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failed.append(what)
def person(q, steam, known):
    blob = t.blob(q, 7, f"P{q}"); was = struct.pack("<5Q3i", 0, 0, 0, 0, 2310346613000000000 + q, 0, 0, 0); assert blob.count(was) == 1
    said = t.ask(t.ALPHA[1], "import", "-", blob.replace(was, struct.pack("<5Q3i", steam, 0, 0, 0, known, 0, 0, 0))); assert said[0], said
def told():
    lane = AsProxy(28970, t.game_address(t.ALPHA)[0], ADMIN)
    try:
        while (m := lane.read()).kind != STATE: pass
    finally: lane.close()
    return {p["name"]: (p["id"], bool(p["confirmed"])) for p in state(m.body)["players"]}
def legacy(on): subprocess.run(["docker", "exec", f"{t.STACK}-alpha", "rcon-cli", f"set sv_legacyguidmode {on}"], capture_output=True)

for q, steam, known in (4001, real, real), (4002, real + 1, other), (4003, 0, other + 1): person(q, steam, known)
time.sleep(1.5); who = told(); print("  ", who)
check(who["P4001"] == (str(real), True), "somebody whom Steam has confirmed"); check(who["P4002"] == (str(other), False), "not one whose id is another than Steam's"); check(who["P4003"] == (str(other + 1), False), "nor one of whom Steam has said nothing")
legacy(1); time.sleep(1.5); who = told(); print("  ", who); check(not any(sure for _, sure in who.values()), "nor anybody while the server knows them by the older kind of id"); legacy(0)
for q in (4001, 4002, 4003): t.ask(t.ALPHA[1], "release", str(q))
print("PASS" if not failed else f"FAIL {len(failed)}")
