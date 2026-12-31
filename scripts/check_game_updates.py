"""Compares what games are updated to with src/agents/BUILDS: check_game_updates.py [--report]

With --report it opens an issue for each difference that has none yet, using GitHub's own tool, gh.
"""
import collections, json, os, subprocess, sys, urllib.request

BUILDS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "agents", "BUILDS")
WHAT = {"need": "The agent does not work with this build. Its servers run, but people can only be let onto them, not moved. Plutainer holds Plutonium's updates back for servers behind a proxy.",
        "try": "The agent may well work with it, but that has to be tried."}
# Not a game of its own: servers take an update of it at once, and the agent looks for what it needs in it.
WHAT_PLUTONIUM = "All of Plutonium's games use this file, and servers behind a proxy have the update already. The agent may well work with it, but that has to be tried. What it does not find is in the server's log."


def fetch(url):
    headers = {"User-Agent": "Plulocity"}
    if "api.github.com" in url and (token := os.environ.get("GH_TOKEN")): headers["Authorization"] = f"Bearer {token}"
    with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=30) as reply: return json.load(reply)


def plutonium(files): news = fetch("https://cdn.plutoniummod.com/updater/prod/info.json"); return {f["name"]: f["hash"] for f in news["files"]}, f"revision {news['revision']}"
def boiii(files): return {name: digest for name, size, digest in fetch("https://r2.ezz.lol/boiii.json")}, ""
def github(files): return {f: fetch(f"https://api.github.com/repos/{f}/releases/latest")["tag_name"] for f in files}, ""


def read(path):
    """What each source should have: {source: {file: [game, word, {values}]}}"""
    known = collections.defaultdict(dict)
    for line in open(path, encoding="utf-8"):
        if line.strip() and not line.startswith("#"):
            word, game, source, file, value = line.split()
            known[source].setdefault(file, [game, word, set()])[2].add(value.lower())
    return known


def main():
    changed, failed = [], False
    for source, files in read(BUILDS).items():
        try:
            now, revision = globals()[source](files)
            for file, (game, word, values) in files.items():
                value = now.get(file) or "gone"; same = value.lower() in values
                print("same   " if same else "CHANGED", game, file, value, revision)
                if not same: changed.append((f"New build of {game}: {file}", f"`{file}` is now `{value}` {revision}\n\n{WHAT_PLUTONIUM if game == 'plutonium' else WHAT[word]}\n\nOnce the agent is known to work with it, add it to `src/agents/BUILDS`."))
        # One source that is away must not hide what the others say.
        except (OSError, ValueError, KeyError, TypeError) as e: print("FAILED ", source, repr(e)); failed = True
    if "--report" in sys.argv and changed:
        gh = lambda *words: subprocess.run(["gh", *words], check=True, capture_output=True, text=True).stdout
        already = {issue["title"] for issue in json.loads(gh("issue", "list", "--state", "open", "--limit", "200", "--json", "title"))}
        for title, body in changed:
            if title not in already: print(gh("issue", "create", "--title", title, "--body", body).strip())
    sys.exit(failed)


if __name__ == "__main__": main()
