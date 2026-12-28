"""IW4MAdmin with the oldest games: who is on, chat, a new name, its commands and a kick. Over the link and, if there is one, over RCON too.

Run in the stack's folder like test_proxy: run.py test_iw4madmin. One IW4MAdmin is at address .110 of the stack's network,
and watches it through the proxy. One at .111 has the servers' own addresses, RCON password and logs. Both with no owner yet.
"""
import glob, json, random, shutil, sqlite3, subprocess, tempfile, time, urllib.request
import player as t
from test_proxy import ALPHA, BRAVO, Crowd, check, failures


def names(address):
    servers = json.load(urllib.request.urlopen(f"http://{address}/api/server", timeout=5)); return sorted(sorted(p["name"].removesuffix("^7") for p in s["players"]) for s in servers)  # which a status ends names with


def saved(folder, query):
    """From a copy of its database, which it goes on writing to."""
    with tempfile.TemporaryDirectory() as to:
        for f in glob.glob(f"{folder}/Database/Database.db*"): shutil.copy(f, to)
        with sqlite3.connect(f"{to}/Database.db") as db: return [r[0] for r in db.execute(query)]


def main():
    watching = {}
    for what, last, folder in ("link", 110, "iw4m"), ("RCON", 111, "iw4mr"):
        try: names(f"{t.NET}.{last}:1624"); watching[what] = f"{t.NET}.{last}:1624", folder
        except OSError: print("SKIP none over", what)
    crowd = Crowd(); number = random.randrange(1000); old, new, other = f"Anna{number}", f"Berta{number}", f"Other{number}"
    a, b = crowd.join(old), crowd.join(other); check(crowd.settle(ALPHA), "both in the game")
    def shown(address, want): crowd.run(25, lambda: int(time.time() * 2) % 4 == 0 and names(address) == want); return names(address) == want
    def heard(p, *words): return lambda: any(all(w in c.lower() for w in words) for c in p.commands.values())
    for what, (address, folder) in watching.items(): check(shown(address, [[], [old, other]]), f"{what}: shows both {names(address)}")
    crowd.type(a, "say good morning"); crowd.run(2); crowd.type(a, f'userinfo "\\name\\{new}\\rate\\25000\\snaps\\20"')
    for what, (address, folder) in watching.items():
        began = time.time(); check(shown(address, [[], sorted((new, other))]), f"{what}: shows the new name {names(address)} after {time.time() - began:.0f}s more")
    crowd.type(a, "say it is me"); crowd.run(4)
    for what, (address, folder) in watching.items():
        check({old, new} <= {n.removesuffix("^7") for n in saved(folder, "SELECT Name FROM EFAlias")}, f"{what}: both names are kept"); check(len(saved(folder, f"SELECT DISTINCT c.ClientId FROM EFClients c JOIN EFAlias a ON a.LinkId = c.AliasLinkId WHERE replace(a.Name, '^7', '') IN ('{old}', '{new}')")) == 1, f"{what}: for one person")
        said = saved(folder, "SELECT Message FROM EFClientMessages"); check("good morning" in said and "it is me" in said, f"{what}: chat is kept, without what the game puts before it {said[-4:]}")
    # Both answer, as both read the chat.
    crowd.type(a, "say !owner"); crowd.run(6); crowd.type(a, "say !ping"); crowd.run(12, heard(a, b"ping")); check(heard(a, b"ping")(), f"commands are answered {list(a.commands.values())[-3:]}")
    crowd.run(1); crowd.type(a, "server bravo"); crowd.run(1); crowd.type(b, "server bravo"); check(crowd.settle(BRAVO), "both moved")
    for what, (address, folder) in watching.items(): check(shown(address, [[], sorted((new, other))]), f"{what}: shows them on the other server {names(address)}")
    crowd.type(a, f"say !kick {other} testing this"); crowd.run(15, lambda: not (m := t.me(BRAVO, b.qport)) or m["state"] == "1"); m = t.me(BRAVO, b.qport); check(not m or m["state"] == "1", "a kick works, on whichever server they are"); crowd.remove(b)
    for what, (address, folder) in watching.items(): check(shown(address, [[], [new]]), f"{what}: and it shows that {names(address)}")
    for p in (a, b):
        for s in (ALPHA, BRAVO): t.ask(s[1], "release", str(p.qport))
    print("PASS" if not failures else f"FAIL {len(failures)}")


if __name__ == "__main__": main()
