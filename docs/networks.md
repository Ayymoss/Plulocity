# Setting up networks

One proxy can carry several networks, of any mix of games. Each has its own folder, and what happens to one does not matter to the others.

If you have not run it yet, start with the [quickstart](quickstart.md). This page has the rest.

| | |
|---|---|
| **Proxy** | The program. One is enough for everything one owner runs |
| **Network** | A closed group of servers that players can move between. One game, one public port, at most one listing |
| **Listing** | The network's entry in the game's server browser |
| **Standalone server** | A network of one. The proxy only relays it |

## Files

```
proxy.json                    the local control port: { "admin": "127.0.0.1:28951" }
plugins/                      your own plugins, installed once
state/                        plugins the proxy has compiled, and control-token, which lets you use the control port
keys/proxy.pem                what servers and tools know this proxy by. Made on the first start. Back it up
shared/plugins/*.json         plugins that every network gets, with their settings
networks/
  nukejacked/
    network.json
    plugins/*.json            this network's own plugins, with their settings
    state/                    what the proxy remembers. Do not edit
  rust/
    network.json              a standalone server
```

```json
{
  "name": "NukeJacked",
  "game": "t6mp",
  "listen": "0.0.0.0:28958",
  "announce": true,
  "default": "hub",
  "servers": {
    "hub":   { "game": "10.77.0.11:28960", "agent": "10.77.0.11:28970" },
    "nuke1": { "game": "10.77.0.12:28960", "agent": "10.77.0.12:28970" }
  }
}
```

| In `network.json` | If left out | |
|---|---|---|
| `game` | Required | Which game: see [the list](games.md) |
| `listen` | Required | The public address and port, UDP |
| `servers` | Required | For each server, by a name of your choice: `game` and `agent`, its two addresses. `copySeconds` is explained [below](#servers-on-other-machines) |
| `default` | | Where new players start. Required with more than one server |
| `name` | The servers' own names | What people see. Up to 64 characters |
| `announce` | `false` | Puts the network in the game's server list: see [Listings](#listings) |
| `description` | The default server's | Only the browser of Black Ops III shows it. Up to 128 characters |
| `modded` | What the default server says | Whether the entry says that it is modded: see [Listings](#listings) |
| `rescue` | | Where players go [when a server dies](#when-a-server-dies), in order |
| `tools`, `toolsAddress` | No tool can connect | Where [IW4MAdmin](#iw4madmin) connects |
| `onlineMode` | `true` | `false` lets everyone in unchecked: see [Who players are](#who-players-are) |
| `withoutAgent` | `true` | Whether people may join a server that runs [without its agent](games.md#after-an-update-of-the-game) |
| `updateAgents` | `true` | Whether empty servers restart to get [newer agents](#newer-agents) |
| `capture` | | A file to record raw packets to, when looking for a fault. It contains login material |

- **The folder's name is the network's**, for commands and the log: small letters, digits and dashes.
- **Addresses are numbers with a port**, not names. Only `toolsAddress` can have a name.
- A setting that does not exist is an error, so that a typing mistake shows.
- Changes count once the [command](#running-it) `<network> restart` has been given, or the proxy has restarted. Players stay on.
- To copy a network, copy its folder without `state`. To move it to another proxy, take `state` along, and players who are on stay on.
- **A plugin can add and remove servers here**, if it says that it is for good. The file is then written anew, so do not keep comments in it.

## Nobody joins a server directly

**Players join through the proxy, always.** Only the proxy may reach the `game` and `agent` ports of the servers behind it, so [close them to everyone else](#servers-on-other-machines). Someone who comes past it cannot be moved or rescued, plugins do not see them, and they take slots from others. Plutonium's servers with `-lan` do not check who they are, either.

Most servers turn such people away by themselves, with "Join through the network's own address.". One without its agent does not, and behind some port mappings the older games cannot tell.

If people should join a server directly, leave the proxy out for that server. If it should only stand alone, it can still be behind the proxy: see [Standalone servers](#standalone-servers).

## One network or two?

Should players be able to walk between these servers without reconnecting? Then it is one network. **No player is ever moved between networks**, not even of the same game. Everything in a network has to have the same

- **game and mode of play.** Multiplayer and zombies are two networks, also in Black Ops III, where both are the same program.
- **mod**, in Black Ops III: see [below](#custom-maps-and-mods). A mod of scripts for the server alone may differ.
- **maps the players own.** A game checks for a map's DLC before it joins, but not when it is moved, and the proxy cannot see what files a player has.

A network has no fixed limit of servers.

## Listings

**The proxy puts the network in the game's server list.** Set `"announce": true`, and give the proxy the key if the game asks for one. Without this, players need the network's address.

| Games | Key, in the proxy's environment | Most slots shown |
|---|---|---|
| World at War, Black Ops zombies, Black Ops II, Modern Warfare 3 | `PLULOCITY_LISTING_KEY_<NETWORK>`: a [server key](https://platform.plutonium.pw/serverkeys) | 64 |
| CoD4x | The same: a [token](http://cod4master.cod4x.ovh) | 64 |
| IW4x | None | 18 |
| Black Ops III, Call of Duty, United Offensive, Call of Duty 2, CoD2x | None | 64 |
| Black Ops multiplayer | [On its default server](quickstart.md#black-ops-multiplayer). `announce` is a mistake here | 64 |

`<NETWORK>` is the folder's name in capitals, with `_` for `-`: `PLULOCITY_LISTING_KEY_MY_ZOMBIES` for `my-zombies`. Each network needs a key of its own.

- **Servers behind the proxy must not announce themselves**: no key or token, `sv_lanOnly 1` on IW4x, `-master-servers` on Black Ops III. For the oldest games, see [Setting up each game](games.md#call-of-duty-united-offensive-call-of-duty-2).
- **With none of its servers up**, the network is taken out of the list.
- **Slots are the sum of the servers**, up to what the list takes, and only real people are counted. With more on than it can show, the entry says one less than its maximum for as long as there is room, because games do not try to join a full server.
- **The name** is `name`. Plutonium's list shows the one its key was given instead.
- **The map and mode** are the default server's, unless a plugin says something else.
- **Modded or not** is what the default server says. Many games call a server modded for scripts alone, which players need nothing of. `"modded": false` has the entry not say so. Leave it out if players do need something. Black Ops and Black Ops II have no such thing.

Plutonium has not told us yet how servers behind an entry count towards its hosting limits.

### A map and mode of your own

A plugin can set what the entry shows, with `Network.Listing.Map` and `.Mode`. Players and slots are always the real ones. Not every game takes any text:

| Games | Map | Mode |
|---|---|---|
| World at War, Black Ops, Black Ops II, Modern Warfare 3, CoD4x | Any text | Any text |
| Call of Duty, United Offensive, Call of Duty 2, CoD2x | Any text | Any text, but about 10 characters fit |
| World at War zombies | Any text | Always the real one |
| Black Ops zombies | Any text | Its browser shows none, for any server |
| IW4x, Black Ops III | Always the real one | Any text |

- IW4x and Black Ops III look for the map on the player's disk before they join, so a text of your own would keep people out. Put it in the name instead: `"name": "Lobby | My Network"`.
- The zombies browsers show a round, too. Without `Network.Listing.Round` it is what an empty server shows.
- A player who filters the browser by mode does not see an entry with a mode of your own.

## Custom maps and mods

Servers of one network can have different custom maps and mods. A player's game gets what it lacks when they are moved, and the proxy takes them back to the server they were going to.

| Game | Custom map | Another mod, or none |
|---|---|---|
| World at War, Black Ops, Black Ops II, Modern Warfare 3 | Part of a mod | Leaves, downloads it if needed, and joins again |
| Black Ops III | Loads it. Without the files it leaves, offers the download, and joins again | Takes it on only when it joins, and is not made to. So give all its servers the same mod |
| IW4x | Loads it. Without the files it leaves, downloads it, and joins again | Leaves, downloads it if needed, and joins again |
| Call of Duty, United Offensive | Stays connected, downloads what is missing, and plays on | The same |
| Call of Duty 2, CoD2x | As Call of Duty. With `sv_pure 1`, it leaves and joins again if the servers have other files | The same |
| CoD4x | Stays connected and downloads, and only with a mod | Loads the map it is on once more, leaves, and joins again, with the download if needed |

**On the server with the mod**

- **Plutonium's games:** `sv_allowDownload 1`, `sv_wwwDownload 1`, and `sv_wwwBaseURL` with the address of a web server that has the `mods` folder. In World at War by HTTP, not HTTPS. A mod's loose `scripts` folder is not downloaded, and without it some mods end in "EXE_CLIENT_FIELD_MISMATCH": players have to install those by hand.
- **World at War and CoD4x:** leave `sv_pure` at 0, unless the server has all of the game's files. With 1, players cannot use files of their own that it lacks, and World at War kicks them. Some mods, such as Promod, turn it on by themselves.
- **Modern Warfare 3:** the mod has to be in Plutonium's `storage/iw5/mods` as well, and named in `fs_game` in the settings file, which else empties it.
- **The games up to Call of Duty 4:** `sv_allowDownload 1`. For anything large also `sv_wwwDownload 1` and `sv_wwwBaseURL`, as over the connection it is 15 to 20 KB a second.
- **Call of Duty and United Offensive:** put the mod in a folder of its own next to `main`, not in `mods/`, and name that in `fs_game`. Call of Duty refuses downloads from `mods/` ("unsafe name"). On a player's computer the two games share their folder, so use different names in both. United Offensive keeps an outdated file of the same name: give each version of a mod a new file name.
- **IW4x:** players download over TCP at the network's own port, so open it for TCP as well as UDP. The proxy listens there while a server has a custom map or a mod. It takes 16 downloads at once from players it has moved, 16 from others, and 4 for each address, and ends those slower than 32 KB a second. For large files, set `sv_wwwDownload` and `sv_wwwBaseUrl` on the server. Only the list of files then comes through the proxy.
- **CoD4x:** custom maps need a mod. With one, a server reads its weapons from the `.iwd` files of the full game. If they are missing, players are thrown out with "Weapon index mismatch".
- **A mod's own settings**, such as `zm_gamemode` of Black Ops Reimagined, belong in the server's settings file. They do not come with the mod.

**Good to know**

- **Call of Duty 2 and CoD2x have `sv_pure 1` by default.** Players then leave and join again whenever the `.iwd` files of two servers differ. For moves without that, put the same files on every server, or set `sv_pure 0` on all of them.
- **When a server dies**, CoD4x players are only moved to one with the same mod, and those of Call of Duty 2 with `sv_pure 1` to one with the same files.
- **A player is taken back to that server** for an hour, and three times. After that, or if it is full or down, they join where new players start. So whoever does not want a download gets out by joining again a few times. In CoD4x and Call of Duty 2 it is once, and whoever does not come back within 30 seconds starts where new players do.
- **A change of mod is a new login.** For plugins and admin tools the player leaves and joins. Their game may say for a moment that it does not have the map `plulocity_other_mod`: that is how it is told to join again.
- **Black Ops III** joins again by itself only once for each address. The next time a map is missing it says "Missing map!", and the player has to connect again. They then get the download, and land on the right server.
- **A mod of the player's own** is unloaded when they join a server without one, in Call of Duty, United Offensive, Call of Duty 2 and CoD2x.
- **A player who has turned downloads off** (`cl_allowDownload 0`) does not get what they lack. Call of Duty then says "Couldn't load maps/mp/...".

## Plugins

**A plugin runs in a network if there is a settings file for it**, in the network's folder or in `shared`. The file has the plugin's name: `Balancer.json` turns on `plugins/Balancer.cs` or `plugins/Balancer/`.

- **What a file leaves out is the plugin's default**, so an empty `{}` turns it on.
- A network's file replaces the shared one of the same name as a whole. `"enabled": false` in it leaves a shared plugin out.
- Plugins of your own go in `plugins` next to `proxy.json`. One there comes before one of the same name that came with the proxy.
- **Each network has its own copy**, with its own settings, state and commands, which knows only that network.
- **Plugins in source can be changed while the network runs**, and their settings too: see [Writing a plugin](plugins.md#plugins-in-source).
- If a plugin is missing, does not compile or fails, the log says so and the network goes on without it. Without an answer about a permission, the answer is no.

| Comes with the proxy | On | |
|---|---|---|
| `ServerCommand` | Yes | `/server list` and `/server <name>` |
| `Permissions` | Yes | Who may do what: see [Permissions](plugins.md#permissions) |
| `QuickJoin` | No | Sends newcomers to the busiest server with room, and adds `/play`. Settings: `KeepFree`, 2 slots, and `Exclude`, servers never to choose |
| `Party` | No | Friends stay together: `/party <name>` invites, and where the leader goes, the others follow. `/p <text>` writes to them. Settings: `Most`, 4 players, `InviteSeconds`, 60, and `AwaySeconds`, 120, how long somebody who left keeps their place |
| `Queue` | No | `/queue <server>` holds a place in line for a full server, while you play on elsewhere. `/server` on a full one does the same. Permission `queue.priority` goes first. Setting: `MostWaiting`, 20 for each server |
| `Maintenance` | No | `/drain <server>` closes a server once its match is over, until `/open <server>`. `/restart <server>` also restarts it, and `/restart all` one after the other. Add `now` to not wait. For the permission `maintenance.use`. Settings: `RestartAt`, such as `"05:00"` for each day, `LongestWaitMinutes`, 45, and `WarnText` |
| `Duel` | No | `/duel <name> [map]`: a server starts for two players, who go there for a match, and then back to their slots. Settings: `Template`, [what to start for it](scaling.md), or `Servers`, permanent ones just for duels, `Maps`, such as `{ "dome": "mp_dome" }`, by default some small ones, and `MostMinutes`, 20. Not in zombies |
| `Scaler` | No | Starts and stops servers as needed: see [Servers that start when they are needed](scaling.md) |

**Without any plugin**, there are `/help`, which only shows what somebody may use, and `/version`. For the permission `plulocity.plugins`, `/plugins` lists the plugins, and `/version <plugin>` tells more about one.

What is on is in `shared/plugins`. If your files are somewhere else than the proxy's, copy that folder there, or there is no `/server`. The image does that for an empty `/config`.

## When a server dies

Its players are moved to another, and told what happened and where they are. The proxy tries in this order:

1. What a plugin says, with `ChoosingRescue`
2. The same server, if it is back already
3. The servers in `"rescue": ["hub", "nuke2"]`, in that order
4. Servers playing the same mode, those with the most room first
5. The default server, then any other

Those without room come last. If there is nowhere to go, players wait for as long as their games do, and a server that is back by then takes them in again.

**A server that is told to `quit`** is the same to its players, except in Black Ops III, where it sends them to the main menu. A map that is ended with `killserver` throws everyone out, as it always has.

## IW4MAdmin

**Give each network an address for admin tools**, where IW4MAdmin connects:

```json
"tools": "10.77.0.1:28952"
```

- The [command](#running-it) `<network> tools` shows the line to paste into IW4MAdmin. It is for this network alone. A second line is for tools that may only watch. They see the addresses of players as well, so give it only to those who may know them.
- The connection is encrypted, and both sides know each other by the line. So the address may be a public one. If tools reach it by another than in `tools`, say which: `"toolsAddress": "eu.example.com:28952"`.

IW4MAdmin then finds the network's servers by itself. See [Using IW4MAdmin](iw4madmin.md).

## Standalone servers

A server that stands alone goes in the same way, as a folder with one server in it. The proxy lists and relays it:

```json
{
  "game": "iw4x",
  "listen": "0.0.0.0:28960",
  "announce": true,
  "servers": { "rust": { "game": "10.77.0.20:28960", "agent": "10.77.0.20:28970" } }
}
```

- It needs no `default`, and without a `name` it keeps its own. Plugins and IW4MAdmin work as in a network.
- **It needs the agent too.** Without it the server sees everyone at the proxy's address, so one ban by address would keep everybody out.
- **When it dies**, players are taken back in if it is up again before their games give up.
- **To make it a network**, add a second server and `default`.

## Servers on other machines

The proxy, its servers and IW4MAdmin can each be somewhere else, and one IW4MAdmin can watch several proxies, such as one for each region.

```
IW4MAdmin ──► proxy in Europe ──► servers in Europe
          └─► proxy in America ──► servers in America
```

**What to open in the firewalls:**

| On the machine of | Port | Open it to | Who connects |
|---|---|---|---|
| The proxy | `listen`, UDP | Everyone | Players |
| The proxy | `listen`, TCP. Only IW4x, for [downloads](#custom-maps-and-mods) | Everyone | Players |
| The proxy | `tools`, TCP | IW4MAdmin's address | IW4MAdmin |
| A game server | Its `game` port, UDP | **Only the proxy's address** | The proxy, with the players' packets |
| A game server | Its `agent` port, TCP | **Only the proxy's address** | The proxy |

- Black Ops multiplayer also needs the default server's `agent` port over UDP, again only for the proxy.
- Nothing connects the other way, and IW4MAdmin never connects to a game server.
- **The connections for control are encrypted**, and nobody is let in without the right line. The players' packets between proxy and server are the game's own, and not encrypted by the proxy.
- **Give servers their outside addresses** in `network.json`, as IW4MAdmin tells them apart by that. If two proxies both have a server at `10.0.0.5:28960`, it leaves the second one out and says so. Statistics belong to the address, so choose it once.
- **Put a proxy where the servers are.** A server far from its proxy makes everything a player does take the longer way. In tests, a move took 0.2 s with 20 ms there and back, and 1.9 s with 300 ms. At 500 ms one sometimes fails, and the player stays where they are.
- **When a connection breaks**, both sides go on where they were once it is back. After about 10 seconds the server counts as down, and its players are moved. While a tool is away, the proxy keeps 10 minutes or 4 MB of events for each server. While the proxy is away, a server keeps 1 minute or 2 MB.
- **Copies for rescues** are sent every 3 seconds, and only what has changed. `"copySeconds": 10` in a server's entry makes them less frequent, from 1 to 300. After a crash, players go on from a copy that is up to that old.

### A new key

If someone may have seen a line, make a new key. Nobody is disconnected:

1. The [command](#running-it) `agents new` shows a line with both keys. Put it into every server's `PLULOCITY_PROXY`, and start them again one at a time.
2. Do the same for tools, with the lines of `<network> tools`.
3. `agents change` goes over to the new key. Tools connect again by themselves, and whoever has only the old line is turned away.

There is one line for all servers of a proxy.

## Running it

**In Docker.** The proxy is the image `ghcr.io/ayymoss/plulocity`. All there is to mount is `/config`, with `proxy.json` and `networks/`. It has to belong to user 1000. Use the machine's own network (`network_mode: host`), as otherwise every player can seem to come from Docker's address.

- `docker compose pull` and `docker compose up -d` update it. Players stay on, as with any restart: they hear nothing for about half a second.
- It is healthy while the proxy answers and all networks run. Their game servers do not count. `docker inspect` shows which network does not run.

**Commands.** In the image, `control` sends one to the running proxy:

```bash
docker compose exec proxy control networks
```

Without Docker, use the `control` in the proxy's folder, as the user that the proxy runs as: `PLULOCITY_CONFIG=proxy.json bash control networks`.

| | |
|---|---|
| `networks` | Lists them, and how many servers and players each has |
| `agents` | The line for the game servers' `PLULOCITY_PROXY` |
| `agents new`, `agents change` | [A new key](#a-new-key) |
| `<network> tools` | The lines for admin tools |
| `<network> servers`, `<network> status` | Its servers, and what each says of itself |
| `<network> sessions` | Who is on, with a number for each |
| `<network> switch <number> <server>` | Moves someone |
| `<network> drain <server>` | Moves everyone off it, and lets nobody new in. For an update, say |
| `<network> resume <server>` | Opens it again |
| `<network> restart` | Reads the network's files again. Players stay on, and the other networks notice nothing |

Adding or removing a network takes a restart of the proxy.

A script of your own sends the token first, and then its commands, to the address in `proxy.json`. Only the user that the proxy runs as can read it, and there is a new one at each start:

```bash
{ cat state/control-token; echo networks; } | nc 127.0.0.1 28951
```

**When something goes wrong**

- A network that fails is started again by itself: at once, then after longer and longer waits, up to 30 seconds. The others go on.
- Mistakes in one network's files keep only that one from starting. With mistakes in them, `restart` says so and leaves the network running as it is.
- Networks that would use the same port or the same server are refused, both of them.
- It is still one program. A plugin that crashes it or uses up its memory takes everything down, for as long as a restart takes.

**How many players.** In a test on Linux, one proxy carried 2000 simulated players in four networks on 3.3 processor cores. Use Linux for large networks: there, several threads share the public port, and on Windows there is one.

### Newer agents

After an update of the proxy, servers still run the agents of the last one. What is new may not work with those yet. So the proxy has such servers restart, and they get the new agent as they start:

- **Only empty ones**, once nobody has been on for a minute and no plugin [keeps slots](plugins.md#parties-and-matchmaking) there. Bots do not count.
- **One after the other**, and the default server last if it can be. Each has to run with its new agent for two and a half minutes before the next one follows. With several servers, one only restarts while another takes players.
- **Once for each agent.** If a server comes back with its last agent, or not within 10 minutes, the log says so, and no other server of the network is restarted for that agent.
- **Only where the server is sure to start again.** Plutainer does that by itself, and goes back to the last agent if the game does not run with the new one. It leaves out servers with an agent that you put there yourself.
- **The game stays the version it is**, except that Plutonium is updated as at any start, if the new agent works with that.

`"updateAgents": false` in `network.json` turns it off. The log then only names the servers with another agent.

With several proxies in front of a server, it keeps its agent for as long as a proxy that hands out the same one is connected.

**Without Plutainer**, whatever runs the game has to start it again when it ends, with the agent that the proxy hands out. Then set `PLULOCITY_RESTART` for the game to the name of a file that does not exist yet. The agent makes files by that name:

| File | When |
|---|---|
| The name itself | Just before it stops the game for this, so that it can be told from a crash. Remove it before each start |
| With `.refused` after it | The agent cannot work in this game, and stops it. The reason is in the file. Wait a while before you start it again |
| With `.runs` after it | Touched every 5 seconds while the game runs, so that you can tell whether it hangs |

## Who players are

Plutonium gives each player's game a ticket when it starts, which says who they are. **The proxy has one of the servers' agents ask Plutonium whether it is genuine, and lets nobody in without.** If nobody can check, nobody new gets in. Those who are on play on, and can still move.

In other games the servers find out by themselves:

| Game | An id is |
|---|---|
| Call of Duty, United Offensive, Call of Duty 2 | What the makers of the game say of the player's address |
| Call of Duty 4 (CoD4x) | Certain if Steam has confirmed it. Otherwise it is made of what the player's game says |
| Modern Warfare 2 (IW4x) | Certain: it belongs to a key that only the player's game has |
| Black Ops III (Ezz BOIII) | Of the same kind, but not relied on yet |
| CoD2x | What the player's game says, as on a server without a proxy |

Plugins and admin tools are told which ids are certain. What one server of a network says of its players counts on all of them, so [only take in servers that you trust like an admin tool](attacks.md#a-game-server-in-somebody-elses-hands).

**IW4x believes everyone who comes from 127.0.0.1.** If the proxy reaches a server there, nobody can join it, and the log says so. Give the server another address of the machine in `network.json`. For servers in containers with a published port, 127.0.0.1 is fine.

**What players read if they are not let in**

| | Why |
|---|---|
| `You are in LAN mode. Start Plutonium online to play here.` | Their game has no ticket |
| `Your login has run out. Join again.` | Tickets are good for some minutes. The game gets another when it starts |
| `Your login could not be checked. Restart Plutonium and join again.` | The ticket is not genuine, is somebody else's, or was used at another address |
| `Your game is outdated. Update Plutonium.` | It is older than the server's. A newer one gets in |
| `You are already on this network.` | The same account is playing |
| `This network cannot check logins right now. Try again in a minute.` | No agent can ask, and the proxy's log says why |
| `Many people are joining right now. Join again.` | Far more logins than usual arrive. [The second time they are let through first](attacks.md) |
| `Join through the network's own address.` | They came to a server itself |

After each of these but the last, players read a number, such as `(#12)`. **Search the proxy's log for it if someone tells you that they cannot join**: `#12 203.0.113.7:3074 was not let in: LAN mode`. The numbers start over when the proxy does, so ask for the time as well. If the next line has `the form of that login, for a report`, and it happened to someone with an ordinary game, send us that line: there is no ticket and no name in it. The log has at most 5 such refusals a minute for each address and 30 in all.

**Offline mode**, `"onlineMode": false`, lets everyone in as whoever they say. It is for a LAN without internet, and for tests with games in LAN mode. Such a network cannot be in a server list, and bans, permissions and admins in IW4MAdmin mean nothing there, as anyone can claim any id. In Black Ops multiplayer all servers then run with `-lan`, the default one too, and only games in LAN mode can join. When a network goes back to online mode, those who are on have to join again.
