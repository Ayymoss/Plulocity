"""The half of scripts/try-update that runs on the test machine, in a folder of its own: new/try_update.py plutonium|boiii|GAME [...]

Each game gets a network of its own, as one container that all others of it share. So everything in there is at 127.0.0.1, nobody from
outside can reach it, and it is in nobody's way. The servers run with -lan and a made-up key. Logs are kept in logs/, by time.
"""
import concurrent.futures, hashlib, json, os, re, secrets, shutil, signal, subprocess, sys, threading, time, traceback

HERE = os.path.dirname(os.path.abspath(__file__)); TOP = os.path.dirname(HERE); os.chdir(TOP); sys.path.insert(0, HERE)
import check_game_updates as updates

PREFIX = "plutry"; IMAGE = os.environ.get("IMAGE") or "ghcr.io/ayymoss/plutainer:latest"; BUILDER = os.environ.get("BUILDER") or "plulocity-build"; RUNTIME = "mcr.microsoft.com/dotnet/runtime:11.0"
SERVERS = int(os.environ.get("SERVERS") or 4); LOGS = time.strftime("logs/%Y%m%d-%H%M%S"); T = HERE + "/integration"
MEMORY, LOAD = 3000, 8  # MB that stay free for others, and how busy the machine may be before more servers start
PROGRAMS = {"plutonium": "plutonium", "boiii": "gamefiles"}  # where in a server's runtime/ the files are that BUILDS names

# For each game: where its files are, its settings file, the folder for scripts, the first server's port and the proxy's, the folders that
# tests need, and its servers with their maps. The ports are those that the tests have.
GAMES = {
    "t4mp": ("T4", "server.cfg", "scripts", 28961, 28950, "", {"alpha": "gametype dm map mp_castle", "bravo": "gametype dm map mp_airfield", "charlie": "gametype dm map mp_makin"}),
    "t4sp": ("T4", "server_zm.cfg", "runtime/plutonium/storage/t4/raw/scripts/sp", 28961, 28950, "", {"derriese": "map nazi_zombie_factory", "nacht": "map nazi_zombie_prototype"}),
    "t5mp": ("T5", "dedicated.cfg", "scripts/mp", 29761, 29755, "t5", {"alpha": "gametype dm map mp_nuked", "bravo": "gametype dm map mp_array"}),
    "t5sp": ("T5", "dedicated_sp.cfg", "scripts/sp", 28961, 28950, "t5", {"kino": "map zombie_theater", "five": "map zombie_pentagon"}),
    "t6mp": ("T6", "dedicated.cfg", "scripts/mp", 29861, 29850, "t6", {"alpha": "gametype tdm map mp_nuketown_2020", "bravo": "gametype tdm map mp_hijacked"}),
    "t6zm": ("T6", "dedicated_zm.cfg", "scripts/zm", 30061, 30050, "t6", {"alpha": "execgts zm_standard_nuked.cfg map zm_nuked", "bravo": "execgts zm_standard_town.cfg map zm_transit"}),
    "iw5mp": ("IW5", "server.cfg", "scripts", 30161, 30150, "iw5 t6", {"alpha": "dsr TDM_default map mp_dome", "bravo": "dsr TDM_default map mp_hardhat"}),
    "boiii": ("T7x", "server.cfg", "runtime/gamefiles/boiii/custom_scripts/mp", 30461, 30450, "boiii t6", {"alpha": "gametype tdm map mp_biodome", "bravo": "gametype tdm map mp_sector"}),
}
SEEDS = {"T7x": "boiii/zone"}  # where Plutainer has the settings files, if not by the name
TICKETS = ["test_tickets.py", "{agent}"]
# What a game's own tests are, after the quick check.
FULL = {
    "t4mp": [TICKETS, ["test_console.py", "map", "mp_makin"], ["run_all.py"]],
    "t4sp": [TICKETS, ["test_console.py", "map_rotate"], ["zombies/test_zombies.py"]],
    "t5mp": [TICKETS, ["test_console.py", "map_rotate"], ["t5/test_proxy.py"], ["t5/test_moves.py"]],
    "t5sp": [TICKETS, ["test_console.py", "map_rotate"], ["t5/test_proxy.py"], ["t5/test_moves.py"]],
    "t6mp": [TICKETS, ["test_console.py", "map_rotate"], ["t6/test_proxy.py"], ["t6/test_loading.py"], ["t6/test_takeover.py"]],
    "t6zm": [TICKETS, ["test_console.py", "map_rotate"], ["t6/test_proxy.py"], ["t6/test_loading.py"], ["t6/test_takeover.py"]],
    "iw5mp": [TICKETS, ["test_console.py", "map_rotate"], ["iw5/run.py", "test_proxy"], ["iw5/run.py", "test_loading"], ["iw5/test_takeover.py"]],
    # Not test_console.py: its question to scripts that have yet to start gets no answer on a server of this game.
    "boiii": [["boiii/run.py", "test_proxy"], ["boiii/run.py", "test_loading"], ["boiii/run.py", "test_count"], ["boiii/test_takeover.py"]],
}


class Failed(Exception): pass


def run(*command, **more):
    r = subprocess.run(command, capture_output=True, text=True, errors="replace", stdin=subprocess.DEVNULL if "input" not in more else None, **more)
    if r.returncode: raise Failed(f"{' '.join(command[:3])}: {(r.stderr or r.stdout).strip()[-600:]}")
    return r.stdout
def docker(*command, **more): return run("docker", *command, **more)
def say(*what): print(time.strftime("%H:%M:%S"), *what, flush=True)
def put(text, to): run("sudo", "install", "-D", "-o", "1000", "-g", "1000", "-m", "644", "/dev/stdin", to, input=text)
def clean(text):
    """Without colours, and without what nobody needs to read in a log: this site's address, and what servers know their proxy by."""
    return re.sub(r"(Public IP: |PLULOCITY_PROXY=)[^\s,'\"]+", r"\1...", re.sub(r"\x1b\[[0-9;?]*[A-Za-z]|\r", "", text))
def log_of(container): r = subprocess.run(["docker", "logs", container], capture_output=True, text=True, errors="replace"); return clean(r.stdout + r.stderr)
def remove_all():
    """Only what this made, by the label that only it gives."""
    if ours := docker("ps", "-aq", "--filter", f"label={PREFIX}").split(): docker("rm", "-f", *ours)
    subprocess.run(["sudo", "rm", "-rf", f"{TOP}/nets", f"{TOP}/newest"], check=True)


def newest(source):
    """Downloads it once, as Plutainer would, into newest/ for all servers to have a copy."""
    to = f"{TOP}/newest/{source}"; run("sudo", "install", "-d", "-o", "1000", "-g", "1000", f"{TOP}/newest", to); began = time.time(); tool = "/home/plutainer/.plutainer/"
    if source == "plutonium": command = [tool + "plutonium-updater", "--directory", "/to/plutonium"]; run("sudo", "install", "-d", "-o", "1000", "-g", "1000", to + "/plutonium")
    else: command = ["python3", tool + "sync-boiii.py", "/to/boiii", "--channel", "stable", "--exe-dir", "/to/gamefiles"]; run("sudo", "install", "-d", "-o", "1000", "-g", "1000", to + "/boiii", to + "/gamefiles")
    docker("run", "--rm", "--label", PREFIX, "-v", f"{to}:/to", "-w", "/tmp", "--entrypoint", command[0], IMAGE, *command[1:]); say(f"downloaded {updates.TRIES[source]} in {time.time() - began:.0f} s"); return to


def sha1(path): return hashlib.sha1(run_bytes("sudo", "cat", path)).hexdigest()
def run_bytes(*command): return subprocess.run(command, capture_output=True, check=True).stdout


def build(games):
    """All at once would be too much for a machine that others use."""
    def one(game): docker("run", "--rm", "--label", PREFIX, "--cpus", "2", "-u", f"{os.getuid()}:{os.getgid()}", "-v", f"{HERE}/agents:/work", "-e", f"AGENT_VERSION={os.environ.get('VERSION', 'dev')}", BUILDER, "sh", "/work/common/build.sh", game)
    with concurrent.futures.ThreadPoolExecutor(3) as pool: list(pool.map(one, games))


class Network:
    """A proxy and its servers."""
    def __init__(self, game, source, servers):
        self.game, self.source = game, source; self.files, self.config, self.scripts, first, self.port, folders, maps = GAMES[game]; self.maps = dict(list(maps.items())[:servers]); self.at, self.name = f"{TOP}/nets/{game}", f"{PREFIX}-{game}"; self.logs = f"{TOP}/{LOGS}/{game}"
        self.tools = self.port + 3 if game == "t5mp" else self.port + 2
        # Black Ops multiplayer takes the next port as well. In one network, a second server right there would have to go elsewhere, and looks mute.
        self.ports = {s: (first + i * (3 if game == "t5mp" else 1), first + (10, 11, 14)[i]) for i, s in enumerate(self.maps)}
        self.environment = {**os.environ, "THROWAWAY": self.name, "PLULOCITY_KEYS": self.at + "/keys", "STACK_OFFSET": "0", "STACK_PREFIX": self.name, "STACK_GATEWAY": "127.0.0.1", "STACK_SERVERS": " ".join(self.maps), **({"STACK_GAME": game} if game[:2] in ("t4", "t5") else {}), "ZOMBIES": str(int(game == "t6zm")),
                            "IW4MADMIN": "http://127.0.0.1:9", "RCON_PASSWORD": secrets.token_hex(12), "PYTHONDONTWRITEBYTECODE": "1", "PYTHONPATH": ":".join([T + "/support", *(f"{T}/{f}" for f in folders.split())])}

    def make(self, newest):
        os.makedirs(self.at); os.makedirs(self.logs); seed = docker("run", "--rm", "--entrypoint", "cat", IMAGE, f"/home/plutainer/.plutainer/seed-configs/{SEEDS.get(self.files, self.files.lower())}/{self.config}")
        # Without what ends a game or throws out players who stand still.
        ours = ("sv_maprotation", "sv_maprotationcurrent", "g_inactivity", "g_inactivityspectator", "scr_kick_time", "scr_kick_mintime", "live_steam_server_name", "map_rotate")
        kept = [l for l in seed.splitlines() if not (w := re.sub(r"^\s*seta?\s+", "", l.lower()).split()) or w[0].strip('"') not in ours]
        probe = open(f"{HERE}/api_probe.gsc").read(); without = lambda words: "\n".join(l for l in probe.splitlines() if not re.search(words, l)) + "\n"
        # Zombies has no bots for scripts, and another word for a player's name. The scripts of Black Ops III have to say what starts by itself.
        if self.game[2:] in ("sp", "zm"): probe = without(r'"bot_(add|kick)"').replace("self.name", "self.playername")
        if self.game == "boiii": probe = without(r'"bot_(add|kick)"|probe_teams') + "autoexec function start() { level thread init(); }\n"
        for s, rotation in self.maps.items():
            run("sudo", "install", "-d", "-o", "1000", "-g", "1000", f"{self.at}/{s}"); run("sudo", "cp", "-a", "--reflink=auto", newest, f"{self.at}/{s}/runtime")
            more = ["set g_inactivity 0", "set g_inactivitySpectator 0", "set scr_dm_timelimit 0", "set scr_tdm_timelimit 0", "set scr_war_timelimit 0", f'set sv_mapRotation "{rotation}"', *(["set scr_kick_time 100000", "set scr_kick_mintime 100000", f'set live_steam_server_name "Try {s}"'] if self.game == "boiii" else [])]
            put("\n".join(kept + more) + "\n", f"{self.at}/{s}/configs/{self.config}"); put(probe, f"{self.at}/{s}/{self.scripts}/api_probe.gsc")
            run("sudo", "install", "-D", "-o", "1000", "-g", "1000", f"{HERE}/agents/{self.game}/plulocity-agent.dll", f"{self.at}/{s}/runtime/{'gamefiles/boiii' if self.game == 'boiii' else 'plutonium'}/plugins/plulocity-agent.dll"); run("sudo", "chown", "-R", "1000:1000", f"{self.at}/{s}")
        local = lambda port: f"127.0.0.1:{port}"; servers = {s: {"game": local(g), "agent": local(a)} for s, (g, a) in self.ports.items()}
        # The test stands in for the one that would be logged in to the game's online service.
        if self.game == "t5mp": servers["alpha"] = {"game": local(29756), "agent": local(29773)}
        names = {"t5mp": "Black Ops Test Network", "t5sp": "Black Ops Zombies Test Network"}
        network = {"name": names.get(self.game, "Test Network"), "game": self.game, "listen": local(self.port), "default": next(iter(servers)), "tools": local(self.tools), "servers": servers}
        if self.source == "plutonium" and self.game != "t5mp": network["onlineMode"] = False
        for name, what in ("network.json", network), ("proxy.json", {"admin": local(self.port + (2 if self.game == "t5mp" else 1))}): json.dump(what, open(f"{self.at}/{name}", "w"), indent=2)
        with open(os.open(f"{self.at}/.env", os.O_WRONLY | os.O_CREAT, 0o600), "w") as f: f.write("".join(f"{k}={v}\n" for k, v in self.environment.items() if k.startswith("STACK_") or k == "RCON_PASSWORD"))
        if self.game == "t4mp": os.symlink(self.at, f"{HERE}/test1")  # where run_all.py looks
        os.symlink(f"{HERE}/proxy", f"{self.at}/proxy")
        run("bash", f"{HERE}/configure", "ApiProbe", "QuickJoin", cwd=self.at)
        with use_line: run("bash", f"{HERE}/use-line", cwd=self.at)

    def start(self):
        container = lambda name, *more: docker("run", "-d", "--label", PREFIX, "--name", f"{self.name}-{name}", *more)
        # BOIII servers announce themselves by more than one way. None of them leads anywhere.
        container("net", *(x for h in ("master.ezz.lol", "m.ezz.lol") if self.game == "boiii" for x in ("--add-host", f"{h}:127.0.0.1")), "--no-healthcheck", "--entrypoint", "sleep", IMAGE, "infinity")
        share = ("--network", f"container:{self.name}-net"); own = ("-noratelimit -master-servers 127.0.0.1:9",) if self.game == "boiii" else ("-lan",)
        for s, (g, a) in self.ports.items():
            settings = {"PLUTAINER_GAME": self.game, "PLUTAINER_CONFIG_FILE": self.config, "PLUTAINER_EXTRA_ARGS": own[0], "PLUTAINER_PORT": g, "PLUTAINER_AUTO_UPDATE": "false", "PLUTAINER_RCON_WHITELIST": "127.0.0.1", "PLUTAINER_RCON_PASSWORD": self.environment["RCON_PASSWORD"], "PLULOCITY_AGENT_PORT": a, "PLUTO_SERVER_KEY": "plulocity-placeholder"}
            container(s, *share, "--restart", "unless-stopped", "--env-file", f"{self.at}/.env", *(x for k, v in settings.items() for x in ("-e", f"{k}={v}")), "-v", f"/mnt/gamefiles/{self.files}ServerFiles:/home/plutainer/gamefiles:ro", "-v", f"{self.at}/{s}:/home/plutainer/app", IMAGE)
        container("proxy", *share, "--user", "1000:1000", "-w", "/proxy", "-v", f"{HERE}/proxy:/proxy:ro", "-v", f"{self.at}/config:/config", RUNTIME, "dotnet", "Plulocity.Proxy.dll", "/config/proxy.json")
        with open(f"{self.at}/start-server", "w") as f: f.write(f'#!/bin/bash\ndocker start {self.name}-"$1" && sleep 20\n')  # for tests that kill one
        os.chmod(f"{self.at}/start-server", 0o755)

    def check_itself(self):
        """What the agents say they did not find, by server. Waits for them to say something."""
        said, end = {}, time.time() + 240
        while len(said) < len(self.maps):
            for s in self.maps.keys() - said.keys():
                log = log_of(f"{self.name}-{s}")
                if found := re.findall(r"plulocity: self-check: (.+)", log): said[s] = found[-1].strip()
                elif "Holding container running" in log: raise Failed(f"{s} does not start: {' '.join(re.findall(r'^\[ERROR\] (.+)', log, re.M))[:500]}")
            if time.time() > end: raise Failed(f"{', '.join(self.maps.keys() - said.keys())} did not come up in 4 minutes, or its agent said nothing. See its log")
            time.sleep(1)
        return [f"{s}: the agent did not find {what.removeprefix('not found: ')}" for s, what in sorted(said.items()) if what != "all found"]

    def test(self, test, *arguments):
        """Runs one in this network, and returns what failed."""
        arguments = [a.format(agent=next(iter(self.ports.values()))[1]) for a in arguments]
        inside = docker("inspect", "-f", "{{.State.Pid}}", f"{self.name}-net").strip(); name = "-".join([test.removesuffix(".py").replace("/", "-"), *arguments]); began = time.time(); log = f"{self.logs}/{name}.log"
        keep = ",".join(k for k in self.environment if k not in os.environ or self.environment[k] != os.environ[k])
        with open(log, "w") as out:
            r = subprocess.run(["sudo", f"--preserve-env={keep}", "nsenter", "-t", inside, "-n", "setpriv", f"--reuid={os.getuid()}", f"--regid={os.getgid()}", "--init-groups", "env", f"HOME={os.environ['HOME']}", "timeout", "5400", "python3", "-u", f"{T}/{test}", *arguments],
                               cwd=self.at, env=self.environment, stdout=out, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
        with open(log, errors="replace") as f: text = clean(f.read())
        with open(log, "w") as f: f.write(text)
        lines = text.splitlines(); failed = [l for l in lines if re.match(r"\s*FAIL (?!\d+$)", l)]
        if not failed and (r.returncode or not any(l.startswith("PASS") for l in lines)): failed = [f"FAIL it broke off: {(lines or ['it said nothing'])[-1]}"]
        say(f"{self.game}: {name} {'FAILED' if failed else 'passed'}, {sum(l.lstrip().startswith('PASS ') for l in lines)} checks in {time.time() - began:.0f} s"); return [f"{name}: {l.strip()[5:][:300]}" for l in failed]

    def look_at_logs(self):
        """What nobody should see in them. Plutonium's own errors are not among that: it has some on good days."""
        known = r"plulocity: (agent ready|self-check|listing for)"; failed = []
        for s in self.maps: failed += [f"{s}'s log: {l}" for l in dict.fromkeys(re.findall(r"plulocity: .+", log_of(f"{self.name}-{s}"))) if not re.match(known, l)]
        return failed + [f"the proxy's log: {l[13:]}" for l in dict.fromkeys(re.findall(r"^[\d:.]+ (?:fail|crit): .+", log_of(f"{self.name}-proxy"), re.M)) if "did not find all that it needs" not in l]  # which the servers have said

    def keep_logs(self):
        for s in ("proxy", *self.maps):
            with open(f"{self.logs}/{s}.log", "w") as f: f.write(log_of(f"{self.name}-{s}"))

    def stop(self):
        names = docker("ps", "-a", "--filter", f"label={PREFIX}", "--filter", f"name=^{self.name}-", "--format", "{{.Names}}").split()
        if names: docker("rm", "-f", *names)
        run("sudo", "rm", "-rf", self.at)


use_line, room, taken = threading.Lock(), threading.Condition(), 0


def wait_for_room(game, servers):
    global taken
    with room: room.wait_for(lambda: taken + servers <= SERVERS or not taken); taken += servers
    end, told = time.time() + 1200, False
    while True:
        free = int(next(l for l in open("/proc/meminfo") if l.startswith("MemAvailable")).split()[1]) // 1024; busy = os.getloadavg()[0]
        if free > MEMORY + 1000 * servers and busy < LOAD: return
        if time.time() > end: raise Failed(f"no room on this machine for 20 minutes: {free} MB free, load {busy:.1f}")
        if not told: say(f"{game}: waits for the machine to be less busy: {free} MB free, load {busy:.1f}"); told = True
        time.sleep(5)


def give_back(servers):
    global taken
    with room: taken -= servers; room.notify_all()


def try_game(game, source, how, at):
    """Returns what failed."""
    servers = len(GAMES[game][-1]) if how == "full" else 2; network = Network(game, source, servers); failed = []; began = time.time(); wait = 0
    try:
        wait_for_room(game, servers); wait = time.time() - began; say(f"{game}: {servers} servers start")
        try:
            network.make(at); network.start(); failed = network.check_itself()
            if not failed or how == "quick": failed += network.test("test_quick.py")
            # Each is of use by itself, but not if the servers cannot do even that.
            for test in FULL[game] if how == "full" and not failed else (): failed += network.test(*test)
            failed += network.look_at_logs() if how == "quick" else []  # the others make servers and proxies fail on purpose
        except (Failed, OSError, subprocess.SubprocessError) as e: failed.append(str(e))
        network.keep_logs() if os.path.isdir(network.logs) else None; network.stop()
    except Failed as e: failed.append(str(e))
    finally: give_back(servers)
    say(f"{game}: {'FAILED' if failed else 'passed'} after {time.time() - began - wait:.0f} s"); return failed


def main():
    asked = sys.argv[1:]; wrong = [g for g in asked if g not in (*updates.TRIES, *GAMES)]
    if wrong or not asked: sys.exit(f"{' '.join(wrong) or 'nothing'}: this knows {', '.join(dict.fromkeys((*updates.TRIES, *GAMES)))}")
    began = time.time(); remove_all(); os.makedirs(LOGS); known = updates.read(); failed, lines, tests, folders = {}, [], {}, {}
    for source in updates.TRIES:
        mine = [g for g in asked if g == source or source == "plutonium" and g in updates.PLUTONIUM]
        if not mine: continue
        found, revision = updates.compare(source, known[source]); print(f"\n{updates.TRIES[source]} {revision}")
        for is_new, _, game, file, value in found: print("  changed  " if is_new else "  the same ", file, value)
        takes = updates.takes(changed := [f for f in found if f[0]]); takes = takes if source in mine else {g: how for g, how in takes.items() if g in mine}
        if "gone" in [value for *_, value in changed]: failed[source] = ["a file that the agents need is gone"]; continue
        if not takes: print("  Nothing changed that the agents use, so there is nothing to test."); continue
        for how in "quick", "full":
            if games := [g for g in takes if takes[g] == how]: print(f"  {'The quick check' if how == 'quick' else 'All tests'} for {', '.join(games)}")
        lines += [f"{word} {game} {source} {file} {value}" for _, word, game, file, value in changed if game in takes or game == "plutonium" and source in mine]; tests.update({g: (source, how) for g, how in takes.items()})
        folders[source] = newest(source)
        for _, _, _, file, value in found:
            if sha1(f"{folders[source]}/{PROGRAMS[source]}/{file}") != value.lower(): failed[source] = [f"{file} is not the one that was announced. It may be changing right now: try again"]
    if tests and not failed:
        build(tests); say("built the agents")
        shutil.copytree(f"{HERE}/ApiProbe", f"{HERE}/proxy/plugins/ApiProbe")
        with concurrent.futures.ThreadPoolExecutor(len(tests)) as pool:
            jobs = {g: pool.submit(try_game, g, source, how, folders[source]) for g, (source, how) in sorted(tests.items(), key=lambda t: t[1][1] == "quick")}
            failed.update({g: what for g, j in jobs.items() if (what := j.result())})
    print(f"\n{'FAILED' if failed else 'PASS'}, after {(time.time() - began) / 60:.1f} minutes{f'. The logs are in {TOP}/{LOGS}' if tests else ''}")
    for game, what in failed.items(): print(f"\n{game}:", *(f"\n  {w}" for w in what))
    about_people = any(re.search("login check|server list|logins", w) for what in failed.values() for w in what)
    if lines and not failed: print(f"\nAdd to src/agents/BUILDS{', once a real client was in' if os.environ.get('PERSON') and any(l.startswith('need plutonium') for l in lines) else ''}:\n" + "\n".join(lines))
    if not set(asked) & set(updates.TRIES): print("\nOnly the games that were named were looked at.")
    if about_people: print("\nA real client is needed, once the agent is mended: this was about who players are, or the entry in the server list. Emulated players show neither.")
    elif tests and any(source == "plutonium" for source, _ in tests.values()):
        print("\nA real client is needed: the agent's code for who players are or for the server list is new since the last build in BUILDS. Somebody joins once, and looks for the network in the list." if os.environ.get("PERSON") else "\nNo real client is needed: the agent's code for who players are and for the server list is the same as before.")
    return 1 if failed else 0


def leave(*_):
    """At once if it is told to stop, whatever its threads are at."""
    remove_all(); subprocess.run(["sudo", "rm", "-rf", HERE, "busy"]); sys.stdout.flush(); os._exit(result)


if __name__ == "__main__":
    result = 1
    for how in signal.SIGTERM, signal.SIGINT, signal.SIGHUP: signal.signal(how, leave)
    with open("busy", "w") as f: f.write(str(os.getpid()))
    try: result = main()
    except SystemExit as e: print(e)
    except Failed as e: print(f"\nFAILED, before anything was tried: {e}")
    except Exception: traceback.print_exc(); print("\nFAILED, by a fault of its own or of this machine")
    leave()
