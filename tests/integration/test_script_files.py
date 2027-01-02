"""What an agent does with the scripts that the proxy gives it, on a real server of any game but Black Ops III, whose scripts have to be compiled:

test_script_files.py GAME TOOLS APP    with PLULOCITY_KEYS: where the proxy's tools can connect, such as 10.77.0.1:28952, and the app folder of the
                                       network's first server, alpha. Run as root, as it puts files there as an owner would. Nobody may be on.
"""
import os, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "support"))
import link

GAME, at, APP = sys.argv[1], sys.argv[2].split(":"), sys.argv[3]; failures = 0
PLACE, LOOK = {"t4mp": ("storage/t4/raw/scripts/mp", "storage/t4"), "t4sp": ("storage/t4/raw/scripts/sp", "storage/t4"), "t5mp": ("storage/t5/scripts/mp", "storage/t5"), "t5sp": ("storage/t5/scripts/sp/zom", "storage/t5"), "t6mp": ("storage/t6/scripts/mp", "storage/t6"),
               "t6zm": ("storage/t6/scripts/zm", "storage/t6"), "iw5mp": ("storage/iw5/scripts", "storage/iw5"), "iw4x": ("userraw/scripts", "userraw")}.get(GAME, ("main/scripts", "main/scripts"))
RUNS = PLACE == "main/scripts"  # the agent itself starts them
SET = "setCvar" if GAME in ("cod1", "coduo", "cod2", "cod2x") else "setDvar"
ROOT = os.path.join(APP, "runtime", "plutonium" if PLACE.startswith("storage/") else "gamefiles"); on_disk = lambda name, folder=PLACE: os.path.join(ROOT, folder, name); KIND = "gsx" if GAME == "cod4x" else "gsc"; NAME = f"plulocity_trial.{KIND}"
def check(ok, what): global failures; failures += not ok; print("PASS" if ok else "FAIL", what, flush=True); return ok
def until(condition, seconds=40):
    end = time.time() + seconds
    while not (r := condition()) and time.time() < end: time.sleep(.3)
    return r
def own(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True); open(path, "w").write(text); os.chown(path, 1000, 1000)
tool = link.Tool((at[0], int(at[1])), "main", key=link.Key(os.environ["PLULOCITY_KEYS"]), comes_back=True)
sets = lambda word, more="": f'init()\n{{\n    {SET}( "plu_trial", "{word}" );\n}}\n{more}'
def give(text, name="trial", rivals=()): return tool.command("", "scripts.set", link.pack((1, name), *([(2, link.pack((1, f"{PLACE}/{NAME}"), (2, text), (3, RUNS)), True)] if text else []), (3, LOOK), *((4, r) for r in rivals)))
def dvar(): r = tool.command("alpha", "dvar.get", link.pack((1, "plu_trial"))); return r[2].decode() if r[0] == 0 else None
def reset(): tool.exec("alpha", "set plu_trial none")
up = lambda: tool.states.get("alpha", {}).get("map")

try:
    check(until(up, 90), "a server"); give(""); time.sleep(3); reset()
    check(give(sets("one"))[0] == 0 and until(lambda: dvar() == "one"), f"a script runs soon after it was given, as nobody is on: {dvar()}"); check(os.path.exists(on_disk(NAME)), "it is where the game looks")
    proof = lambda: open(os.path.join(ROOT, "plulocity-scripts.txt")).read().splitlines()[0]; early = {time.sleep(.5) or proof() for _ in range(8)}; check(early == {"proof 0 -"}, f"the server is not sure of it at once: {early}")
    give(sets("two")); check(until(lambda: dvar() == "two"), "so does a changed one"); tool.exec("alpha", "map_rotate"); time.sleep(12); reset(); tool.exec("alpha", "map_rotate"); check(until(lambda: dvar() == "two"), "and with every map after that")
    time.sleep(17); record = open(os.path.join(ROOT, "plulocity-scripts.txt")).read(); check(record.startswith("proof -1 -"), f"after a while the server is sure of it: {record.splitlines()[0]}")
    # What an owner has themselves.
    old = on_disk(f"old_trial.{KIND}"); own(old, sets("owner")); give(sets("three"), rivals=[f"old_trial.{KIND}"]); check(until(lambda: not os.path.exists(on_disk(NAME))), "with an older copy of the owner's under another name, ours goes"); check(os.path.exists(old), "and theirs stays")
    RUNS or check(until(lambda: dvar() == "owner"), f"only theirs runs: {dvar()}"); os.remove(old); own(on_disk(NAME), sets("mine")); give(sets("four")); time.sleep(4); check("mine" in open(on_disk(NAME)).read(), "one in the very place is not written over"); os.remove(on_disk(NAME))
    give(sets("five")); check(until(lambda: dvar() == "five"), "without them, ours is there again"); own(on_disk(NAME), sets("edited")); give(sets("six")); time.sleep(4); check("edited" in open(on_disk(NAME)).read(), "one of ours that the owner changed is theirs"); os.remove(on_disk(NAME))
    give(sets("seven")); until(lambda: dvar() == "seven"); reset(); give(""); check(until(lambda: not os.path.exists(on_disk(NAME))), "what is taken back is gone"); time.sleep(8); check(dvar() in ("none", ""), f"and does not run any more: {dvar()}")
    # One that does not even load.
    give("init()\n{\n    this is no script(\n}\n"); time.sleep(5); print("after a broken one:", up(), dvar(), open(os.path.join(ROOT, "plulocity-scripts.txt")).read().splitlines()[:1]); ok = until(lambda: dvar() is not None, 240 if GAME in ("cod4x", "iw4x") else 120); check(ok, "a broken one does not keep the server down"); reset(); give(sets("eight")); check(until(lambda: dvar() == "eight", 90), "and a good one works after it")
finally: give(""); time.sleep(2); tool.leave()
print("PASS" if not failures else f"FAIL {failures}"); sys.exit(bool(failures))
