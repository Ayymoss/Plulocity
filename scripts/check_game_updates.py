"""Compares what games are updated to with src/agents/BUILDS: check_game_updates.py [--report]

With --report it opens an issue for each update that has had none yet, using GitHub's own tool, gh. scripts/try-update uses this too.
"""
import collections, json, os, subprocess, sys, urllib.request

BUILDS = os.environ.get("BUILDS") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "agents", "BUILDS")
PLUTONIUM = "t4mp", "t4sp", "t5mp", "t5sp", "t6mp", "t6zm", "iw5mp"  # the games that share its program, which BUILDS calls "plutonium"
TRIES = {"plutonium": "Plutonium", "boiii": "Ezz BOIII"}  # what scripts/try-update can get by itself

# What an update takes goes by the files that changed, whatever is said about it.
QUICK = "**The quick check**, one pair of servers for each of Plutonium's seven games. Only the program that they share changed. Plutainer does not hold that back, so servers behind a proxy have it already."
FULL = "**{games}: all of its tests**, as its own program changed, and what the agent looks for in there may have moved."
HELD = " Plutainer holds Plutonium's updates back for servers of this game behind a proxy, until the new build is in the list."
PERSON = "If the agent's self-check does not find the login check or the entry in the server list, or if the agent's code for those has to change, somebody also has to join once with a real game."


def fetch(url):
    headers = {"User-Agent": "Plulocity"}
    if "api.github.com" in url and (token := os.environ.get("GH_TOKEN")): headers["Authorization"] = f"Bearer {token}"
    with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=30) as reply: return json.load(reply)


def plutonium(files): news = fetch("https://cdn.plutoniummod.com/updater/prod/info.json"); return {f["name"]: f["hash"] for f in news["files"]}, f"revision {news['revision']}"
def boiii(files): return {name: digest for name, size, digest in fetch("https://r2.ezz.lol/boiii.json")}, ""
def github(files): return {f: fetch(f"https://api.github.com/repos/{f}/releases/latest")["tag_name"] for f in files}, ""


def read(path=BUILDS):
    """What each source should have: {source: {file: [game, word, {values}]}}"""
    known = collections.defaultdict(dict)
    for line in open(path, encoding="utf-8"):
        if line.strip() and not line.startswith("#"):
            word, game, source, file, value = line.split()
            known[source].setdefault(file, [game, word, set()])[2].add(value.lower())
    return known


def compare(source, files):
    """What it has now: [(whether that is new, word, game, file, value)], and what it calls that."""
    now, revision = globals()[source](files)
    return [((value := now.get(file) or "gone").lower() not in values, word, game, file, value) for file, (game, word, values) in files.items()], revision


def takes(changed):
    """Which games need which tests: {game: "quick" or "full"}"""
    games = {game for _, _, game, _, _ in changed}
    return {**dict.fromkeys(PLUTONIUM if "plutonium" in games else (), "quick"), **dict.fromkeys(sorted(games - {"plutonium"}), "full")}


def issue(source, changed, revision):
    """The title has the builds in it, so that each update gets one, however often this looks."""
    title = "New build of " + ", ".join(f"{game} {value[:8]}" for _, _, game, _, value in changed); tests = takes(changed); full = [game for game, how in tests.items() if how == "full"]
    text = [f"{TRIES.get(source, 'A game')} has an update{', ' + revision if revision else ''}. What the agents use of it and changed:", "\n".join(f"- `{file}` is now `{value}`" for _, _, _, file, value in changed), "What it takes:"]
    if full: text.append("- " + FULL.format(games=", ".join(full)) + HELD * (source == "plutonium"))
    if "quick" in tests.values(): text.append("- " + QUICK)
    if source == "plutonium": text.append("- " + PERSON)
    text.append(f"To do that: `scripts/try-update {source}`. If all is well, it ends with what to add to `src/agents/BUILDS`." if source in TRIES else
                "`scripts/try-update` cannot do that for this game. Run its tests in `tests/integration` on its stack in `deploy/test`, then add the build to `src/agents/BUILDS`.")
    return title, "\n\n".join(text)


def main():
    issues, failed = [], False
    for source, files in read().items():
        try:
            found, revision = compare(source, files)
            for is_new, _, game, file, value in found: print("CHANGED" if is_new else "same   ", game, file, value, revision)
            changed = [f for f in found if f[0]]
            # Files of Plutonium's and BOIII's come together. The others have nothing to do with each other.
            issues += [issue(source, group, revision) for group in ([changed] if source in TRIES else [[f] for f in changed]) if group]
        # One source that is away must not hide what the others say.
        except (OSError, ValueError, KeyError, TypeError) as e: print("FAILED ", source, repr(e)); failed = True
    for title, body in issues if "--report" not in sys.argv else (): print(f"\n{title}\n\n{body}")
    if "--report" in sys.argv and issues:
        gh = lambda *words: subprocess.run(["gh", *words], check=True, capture_output=True, text=True).stdout
        already = {issue["title"] for issue in json.loads(gh("issue", "list", "--state", "all", "--limit", "1000", "--json", "title"))}
        for title, body in issues:
            if title not in already: print(gh("issue", "create", "--title", title, "--body", body).strip())
    sys.exit(failed)


if __name__ == "__main__": main()
