"""Black Ops II multiplayer and zombies in one proxy, each with players on: moves, a restart, a crash and a changed plugin in one,
and nothing of it in the other. Run in the stack's folder like test_proxy, with the zombies stack next to it:

test_networks.py FOLDER_OF_THE_ZOMBIES_STACK
"""
import json, os, socket, subprocess, sys, time

if len(sys.argv) > 2:  # the players in zombies: a process of their own, as each knows one game
    from test_proxy import *
    crowd = Crowd(); [crowd.join(f"Zed{i}") for i in range(2)]; print(f"on {crowd.settle(ALPHA)}", flush=True)
    for p in crowd: p.heard = time.time(); p.longest = 0
    counts = {p: 0 for p in crowd}; end = time.time() + float(sys.argv[2]); start = [t.me(ALPHA, p.qport) for p in crowd]
    for p in crowd: p.log.clear()
    while time.time() < end and not os.path.exists("/tmp/plulocity-enough"):
        for p in crowd:
            before = p.states, getattr(p, "ack", 0); p.tick(); p.read()
            if p.ack != before[1]: p.longest = max(p.longest, time.time() - p.heard); p.heard = time.time()
        time.sleep(.02)
    last = [t.me(ALPHA, p.qport) for p in crowd]
    print(json.dumps({"longest": max(p.longest for p in crowd), "slots": [a and b and a["slot"] == b["slot"] for a, b in zip(start, last)], "told": [str(l[:40]) for p in crowd for l in p.log if b"loadingnewmap" in l or b"disconnect" in l]}), flush=True)
    for p in crowd: ask(ALPHA[1], "release", str(p.qport))
    sys.exit()

from test_proxy import *


def control(line):
    with socket.create_connection(("127.0.0.1", 29851), 20) as s: s.sendall(line.encode() + b"\n"); s.shutdown(socket.SHUT_WR); return s.makefile().read().strip()


def write(path, text): subprocess.run(["sudo", "install", "-D", "-o", "1000", "-g", "1000", "-m", "644", "/dev/stdin", path], input=text.encode(), check=True)


def main():
    crowd = Crowd(); [crowd.join(f"Tool{i}") for i in range(2)]; a, b = crowd; check(crowd.settle(ALPHA), "two in multiplayer")
    if os.path.exists("/tmp/plulocity-enough"): os.remove("/tmp/plulocity-enough")
    held = subprocess.Popen([sys.executable, "-u", __file__, sys.argv[1], "150"], env={**os.environ, "ZOMBIES": "1"}, stdout=subprocess.PIPE, text=True); crowd.run(60, lambda: "2 players" in control("networks").split("zombies ")[-1]); crowd.run(8)
    said = control("networks"); print("  ", said.replace("\n", "\n   ")); check("main t6mp" in said and "zombies t6zm" in said and said.count(" 2 players") == 2, "two in zombies, through the same proxy")
    for p in crowd: p.log.clear(); crowd.type(p, "server bravo")
    check(crowd.settle(BRAVO), "a move in multiplayer")
    slot = t.me(BRAVO, a.qport)["slot"]; check(control("main restart") == "ok", "multiplayer restarts by itself"); crowd.run(6); check(crowd.playing(BRAVO) and t.me(BRAVO, a.qport)["slot"] == slot, "its players stay on")
    hot = lambda word: f'''using Microsoft.Extensions.Logging;
using Plulocity.Api.Plugins;
public sealed class HotPlugin : Plugin
{{
    public override string Name => "Hot";
    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {{
        context.Network.RegisterCommand("hot", "test", (call, ct) => {{ context.Logger.LogInformation("{{Text}}", "{word} for " + call.Player.Name + " in " + context.Network.Name); return ValueTask.CompletedTask; }});
        return ValueTask.CompletedTask;
    }}
}}'''
    def types(word): crowd.type(a, "hot"); crowd.run(1.5); r = docker("logs", "--since", "30s", f"{STACK}-proxy"); return f"{word} for Tool0 in Black Ops II Test Network".encode() in r.stdout + r.stderr
    try:
        write("config/networks/main/plugins/Hot.json", "{}"); write("config/plugins/Hot.cs", hot("first")); check(any(types("first") for _ in range(8)), "a plugin that is added while people play")
        write("config/plugins/Hot.cs", hot("second")); check(any(types("second") for _ in range(8)), "and changed")
    finally: subprocess.run(["sudo", "rm", "-f", "config/plugins/Hot.cs", "config/networks/main/plugins/Hot.json"])
    for p in crowd: p.log.clear()
    docker("kill", f"{STACK}-bravo"); crowd.run(9, crowd.told(MAPS["alpha"])); check(crowd.told(MAPS["alpha"])() and crowd.settle(ALPHA), "a crash in multiplayer: rescued"); docker("start", f"{STACK}-bravo")
    crowd.run(3); open("/tmp/plulocity-enough", "w").close(); out = held.communicate(timeout=40)[0].strip().split("\n"); print("  ", *out); os.remove("/tmp/plulocity-enough"); result = json.loads(out[-1])
    check(result["longest"] < 1 and all(result["slots"]) and not result["told"], f"those in zombies noticed nothing: {result['longest']:.2f} s without a packet at most")
    for p in crowd:
        for s in (ALPHA, BRAVO):
            try: ask(s[1], "release", str(p.qport))
            except (OSError, ValueError): pass
    print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
