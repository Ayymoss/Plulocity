# Setting up networks

One proxy can carry several networks, of any mix of games. Each has its own folder, and what happens to one does not matter to the others.

If you have not run it yet, start with the [quickstart](quickstart.md). This page has the rest.

## Words

| | |
|---|---|
| **Proxy** | The program. Runs any number of networks, of any mix of games |
| **Network** | A closed group of servers that players can move between. One game, one public port, at most one listing |
| **Listing** | The network's entry in the game's server browser |
| **Standalone server** | A network of one. The proxy only relays it. In the files it is like any other network |

A network is a house with one front door. You come in by its door, and to be somewhere else you leave and go in there. So **no player is ever moved between networks**, not even of the same game. Their connection would still run through the first one's door, and neither listing could rightly count them.

### Nobody joins a server directly

**Players join through the proxy, always.** Only the proxy may reach the `game` and `agent` ports of the servers behind it. The proxy does not know someone who comes past it:

- They cannot be moved, and are not rescued if the server dies.
- Plugins do not know of them, and the proxy does not know where they come from.
- They take slots from players who come through the proxy.
- Plutonium's servers with `-lan` do not check who joins.

Most servers turn them away by themselves, with "Join through the network's own address.". One that is without its agent does not, so a server with `PLULOCITY_PROXY` stops if its agent cannot work, and says why. Behind some port mappings everyone seems to come from the same address, and then those of the older games cannot tell either. So close the ports all the same.

[What to open in the firewalls](#servers-on-other-machines) has the ports. If people should join a server directly, leave the proxy out for that server. If it is only that a server should stand alone, it can still be behind the proxy, which lists it and relays it: see [Standalone servers](#standalone-servers).

### Who players are

Plutonium gives each player's game a ticket when it starts, which says who they are. **The proxy has one of the servers' agents ask Plutonium whether a ticket is genuine, and lets nobody in without.** Then it announces the player to the server they go to, which takes nobody else. In other games the servers find out by themselves, and the proxy has no part in it:

| Game | An id is |
|---|---|
| Call of Duty, United Offensive, Call of Duty 2 | What the makers of the game say of the player's address |
| Call of Duty 4 (CoD4x) | Certain if Steam has confirmed it. Otherwise it is made of what the player's game says |
| Modern Warfare 2 (IW4x) | Certain: it belongs to a key that only the player's game has |
| Black Ops III (Ezz BOIII) | Of the same kind, but not relied on yet |
| CoD2x | What the player's game says, as on a server without a proxy |

Plugins and admin tools are told which ids are certain. What one server of a network says of its players counts on all of them, so [only take in servers that you trust like an admin tool](attacks.md#a-game-server-in-somebody-elses-hands).

**IW4x believes everyone who comes from 127.0.0.1.** If the proxy reaches a server there, nobody can join it, and the proxy's log says so. Give the server another address of the machine in `network.json`, such as its own in the local network. Servers in containers see another address, so 127.0.0.1 is fine for those with a port published there.

| Players read | Why |
|---|---|
| `You are in LAN mode. Start Plutonium online to play here.` | Their game has no ticket |
| `Your login has run out. Join again.` | Tickets are good for some minutes. The game gets another when it starts |
| `Your login could not be checked. Restart Plutonium and join again.` | The ticket is not genuine, is somebody else's, or was used at another address |
| `Your game is outdated. Update Plutonium.` | It is older than the server's. A newer one gets in |
| `You are already on this network.` | The same account is playing |
| `This network cannot check logins right now. Try again in a minute.` | No agent can ask, and the proxy's log says why |
| `Many people are joining right now. Join again.` | Far more logins than usual arrive. [The second time they are let through first](attacks.md) |
| `Join through the network's own address.` | They came to a server itself |

After each of these but the last, players read a number, such as `(#12)`. **Search the proxy's log for it if someone tells you that they cannot join**: `#12 203.0.113.7:3074 was not let in: LAN mode`. The log says more than the player is told, and for a login that it could not make sense of the next line has its form. Send us that one if it happens to someone with an ordinary game: there is no ticket and no name in it. The log says why also for those whom a plugin turns away or who have to join again after a change to online mode. Someone who tries again within 10 seconds, for the same reason, reads the same number. The log has at most 5 such lines a minute for each address and 30 in all, and then how many more there were. The numbers start over when the proxy does, so ask for the time as well.

If nobody can check, nobody new gets in. Those who are on play on, and can still move.

**Offline mode**, `"onlineMode": false`, lets everyone in as whoever they say. It is for a LAN without internet, and for tests with games in LAN mode. Such a network cannot be in a server list. Bans, permissions and admins in IW4MAdmin go by id, and anyone can claim any, so rely on none of them there. In Black Ops multiplayer all servers then run with `-lan`, the default one too, and only games in LAN mode can join. When a network goes back to online mode, those who are on have to join again.

### One network or two?

Ask: should players be able to walk between these without reconnecting? If so, it is one. But only if they can. Everything in a network has to have the same

- **game and mode of play.** Multiplayer and zombies are two networks, also in Black Ops III, where both are the same program.
- **mod**, in games whose players cannot get another one on the way: see [below](#custom-maps-and-mods). A mod of scripts for the server alone may differ.
- **maps the players own.** A game checks for a map's DLC before it joins, but not when it is moved.

A network has no fixed limit of servers, only what the hardware can carry.

### Custom maps and mods

Servers of one network can have different custom maps and mods. A player's game gets what it lacks when they are moved, and the proxy takes them back to the server they were going to.

| Game | Custom map | Another mod, or none | Tried with a real player |
|---|---|---|---|
| World at War | Part of a mod | Leaves, downloads it if needed, and joins again | Yes |
| Black Ops zombies, Black Ops II, Modern Warfare 3 | Part of a mod | As World at War | Yes |
| Black Ops multiplayer | Part of a mod | As World at War | Yes |
| Black Ops III | Loads it. Without the files it leaves, offers the download, and joins again | Takes it on only when it joins, and is not made to. So give all its servers the same mod | Custom maps, also in zombies, yes |
| IW4x | Loads it. Without the files it leaves, downloads it, and joins again | Leaves, downloads it if needed, and joins again | Yes |
| Call of Duty, United Offensive | Stays connected, downloads what is missing, and plays on | The same | Yes |
| Call of Duty 2, CoD2x | As Call of Duty. With `sv_pure 1`, it leaves and joins again if the servers have other files | The same | Yes |
| CoD4x | Stays connected and downloads, and only with a mod | Loads the map it is on once more, leaves, and joins again, with the download if needed | Yes |

**On the server with the mod**

- **Plutonium's games:** `sv_allowDownload 1`, `sv_wwwDownload 1`, and `sv_wwwBaseURL` with the address of a web server that has the `mods` folder. In World at War by HTTP, not HTTPS. The game server lists the files by itself. A mod's loose `scripts` folder is not downloaded, and without it some mods end in "EXE_CLIENT_FIELD_MISMATCH": players have to install those by hand.
- **World at War and CoD4x:** leave `sv_pure` at 0, unless the server has all of the game's files. With 1, it keeps players from using their own files that it lacks, and World at War kicks them. Some mods, such as Promod, turn it on by themselves.
- **Modern Warfare 3:** the mod has to be in Plutonium's `storage/iw5/mods` as well, and named in `fs_game` in the settings file, which else empties it.
- **The games up to Call of Duty 4:** `sv_allowDownload 1`. For anything large also `sv_wwwDownload 1` and `sv_wwwBaseURL`, as over the connection it is 15 to 20 KB a second. The agent turns `sv_wwwDlDisconnected` off when someone is moved to its server, as they would leave for the download and come back on the default server.
- **Call of Duty and United Offensive:** put the mod in a folder of its own next to `main`, not in `mods/`, and name that in `fs_game`, as Call of Duty refuses downloads from `mods/` ("unsafe name"). On a player's computer the two games share their folder, so a mod with the same folder and file names in both clashes. United Offensive keeps an outdated file of the same name, also without a proxy: give each version of a mod a new file name.
- **IW4x:** players download over TCP at the network's own port, so forward it for TCP as well as UDP. The proxy only listens there while a server has a custom map or a mod, and only passes on the files of those. It takes 16 downloads at once from players it has moved, 16 from others, and 4 for each address, and ends those slower than 32 KB a second. How much of the line they take together has no limit, and restarting the proxy cuts them off. So for large files, set `sv_wwwDownload` and `sv_wwwBaseUrl` on the server. Only the list of files then comes through the proxy.
- **CoD4x:** custom maps need a mod. With one, a server reads its weapons from the `.iwd` files of the full game. If they are missing, players are thrown out with "Weapon index mismatch".
- **A mod's own settings**, such as `zm_gamemode` of Black Ops Reimagined, belong in the server's settings file. Neither the server nor the players get them with the mod.

**Good to know**

- **CoD4x hangs if its mod changes while it stays connected,** so its server has it leave and come back. When a server dies, its players are only moved to one with the same mod.
- **Call of Duty 2 and CoD2x with `sv_pure 1`,** which is the default, do the same whenever the `.iwd` files of the two servers differ, not only the mod. So a rescue only goes to a server with the same files. For moves without leaving, put the same files on every server of the network, or set `sv_pure 0` on all of them.
- **For how long:** a player is taken back to that server for an hour, and three times. After that, or if it is full or down, they join where new players start. So whoever does not want a download gets out by joining again a few times. Where the server has them leave, as in CoD4x and Call of Duty 2, it is once, and they have five minutes for the map they load before it. If they quit instead of coming back at once, they join where new players start after 30 seconds.
- **A change of mod is a new login.** For plugins and admin tools the player leaves and joins. Their game may show for a moment that it does not have the map `plulocity_other_mod`: that is how it is told to join again, and nothing of that name is saved.
- **Black Ops III** joins again by itself only once for each address, which all servers of a network share. The next time a map is missing it says "Missing map!", and the player has to connect again. They then get the download, and land on the right server.
- **A mod of the player's own** is unloaded when they join a server without one, in Call of Duty, United Offensive, Call of Duty 2 and CoD2x. Without the proxy these games keep it. That is because a server cannot tell who comes from one with a mod, as many leave and join again on the way.
- **A player who has turned downloads off** (`cl_allowDownload 0`) does not get what they lack. Call of Duty then says "Couldn't load maps/mp/...".
- **Some custom maps do not start over** once everyone has left, and whoever comes next sees the end of the last game. That is so without a proxy too. Restarting the map helps.

One proxy is enough for everything one owner runs. A second one is for someone else's networks, or to keep a crash or an update of one from touching the other.

## Files

```
proxy.json                    the local control port: { "admin": "127.0.0.1:28951" }
plugins/                      the plugins themselves, installed once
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
    "hub":   { "game": "172.16.249.11:28960", "agent": "172.16.249.11:28970" },
    "nuke1": { "game": "172.16.249.12:28960", "agent": "172.16.249.12:28970" }
  }
}
```

- **The folder's name is the network's**, for the control port and the log: small letters, digits and dashes. `name` is what people see.
- To copy a network, copy its folder without `state`. To move it to another proxy, take `state` along, and players who are on stay on.
- Keys for server lists are never in these files, but in the proxy's environment.
- A setting that does not exist is an error, not ignored, so that a typing mistake shows.
- **A plugin can add and remove servers here**, if it says that it is for good. Your other settings stay, but the file is written anew, so do not keep comments in it. Those that come and go are in `state/servers.json` instead.
- `rescue`, `tools` and `announce` are explained below, `onlineMode` [above](#who-players-are), `withoutAgent` in [Setting up each game](games.md#after-an-update-of-the-game), `updateAgents` in [Newer agents](#newer-agents), and `copySeconds` with [servers on other machines](#servers-on-other-machines). `capture` names a file to record raw packets to when looking for a fault. It contains login material.

### What may be a setting

Only what the proxy cannot find out for itself: the game, names, ports, addresses, and which plugins. The rest is decided, or up to plugins.

| Decided | Up to plugins |
|---|---|
| Slots are the sum of the real servers, up to what the list takes | Who starts where, balancing, matchmaking |
| Only real people are counted | Hubs, lobbies, parties, ranks |
| Players of a server that dies are moved | Which server they are moved to, if the usual one is not right |
| Remote control is closed to the public | Starting and stopping servers |
| The listing shows the default server's map and mode | Showing something else there |

If an idea seems to need another setting, the plugin API is probably missing something.

## Listings

**The proxy puts the network in the game's server list.** Set `"announce": true`, and give the proxy the key if the game asks for one. The servers behind it are just servers, and have none.

| Games | Key, in the proxy's environment | Most slots shown |
|---|---|---|
| World at War, Black Ops zombies, Black Ops II, Modern Warfare 3 | `PLULOCITY_LISTING_KEY_<NETWORK>`: a [server key](https://platform.plutonium.pw/serverkeys) | 64 |
| CoD4x | The same: a [token](http://cod4master.cod4x.ovh) | 64 |
| IW4x, Black Ops III, Call of Duty, United Offensive, Call of Duty 2, CoD2x | None | 18 for IW4x, else 64 |
| Black Ops multiplayer | [On its default server](quickstart.md#black-ops-multiplayer), and no `announce` | 64 |

`<NETWORK>` is the folder's name in capitals, with `_` for `-`: `PLULOCITY_LISTING_KEY_MY_ZOMBIES` for `my-zombies`.

- **Without this the network is not listed**, and players need its address.
- **Servers behind the proxy must not announce themselves**: no key or token, `sv_lanOnly 1` on IW4x, `-master-servers` on Black Ops III. For the oldest games, see [Setting up each game](games.md#call-of-duty-united-offensive-call-of-duty-2).
- **With none of its servers up**, the network is taken out of the list.
- **A listing is full only when the network is.** With more people on than it can show, it says one less than its maximum for as long as there is room, because games do not even try to join a full server.
- **The name** is `name`, in everything the proxy answers. Plutonium's list shows the one its key was given instead.
- **The map and mode** are the default server's. A plugin can show something else, such as "Lobby": see [below](#a-map-and-mode-of-your-own).
- **The description**, which only the browser of Black Ops III shows, is `description` next to `name`: up to 128 characters. Without it, it is the default server's `live_steam_server_description`. A plugin can change it with `Network.Listing.Description`.

- **Modded or not** is what the default server says. Many games call a server modded for scripts alone, which players need nothing of. `"modded": false` in `network.json` has the entry not say so, in every game whose browser asks. Leave it out if players do need something, or they only find out when they join. Black Ops and Black Ops II have no such thing.

Two networks of one game are two listings, so on Plutonium that takes two keys. How Plutonium counts servers behind an entry towards its hosting limits is still an open question to them.

### A map and mode of your own

A plugin can set what the entry shows as map and mode, with `Network.Listing.Map` and `.Mode`. Players and slots are always the real ones. Not every game takes any text:

| Games | Map | Mode |
|---|---|---|
| World at War, Black Ops, Black Ops II, Modern Warfare 3, CoD4x | Any text | Any text |
| Call of Duty, United Offensive, Call of Duty 2, CoD2x | Any text | Any text, but about 10 characters fit |
| World at War zombies | Any text | Always the real one |
| Black Ops zombies | Any text | Its browser shows none, for any server |
| IW4x, Black Ops III | Always the real one | Any text |

**Why does my text show up in other games, but not as the map in IW4x and Black Ops III?** When someone clicks "Join", IW4x asks the server once more what map it is on, and only goes on if that map is on the player's disk. "Lobby" is not, so it would say `Missing map file Lobby` and go back to the menu. Black Ops III does the same, and calls it a missing usermap. They ask this in the same way as the browser does, so the proxy cannot tell the two apart and answer them differently. The name of the network can be anything, so put the text there: `"name": "Lobby | My Network"`.

- The browser of World at War zombies leaves the mode empty if it does not know it, so the proxy keeps the real one there.
- The zombies browsers show a round, too. What it should be for a network is for a plugin to say, with `Network.Listing.Round`: that of one server, say, or the highest. Without one, it is what an empty server shows. `server.Round` has the round of each server, and `RoundStarted` tells when the next one begins.
- Where a game has pictures of its maps, there is none for a text of your own. Modern Warfare 3 shows it in red. Both do no harm.
- A player who filters the browser by mode does not see an entry with a mode of your own.

## Standalone servers

Someone with a network and three separate servers should have all of them in one place, not some behind the proxy and others to remember. So a standalone server goes in the same way, as a folder with one server in it:

```json
{
  "game": "iw4x",
  "listen": "0.0.0.0:28960",
  "announce": true,
  "servers": { "rust": { "game": "172.16.254.20:28960", "agent": "172.16.254.20:28970" } }
}
```

There is no `standalone` setting, and hardly any code of its own: with one server there is no `default` to name, and nowhere to move to. Without a `name` it keeps its own.

| | |
|---|---|
| **Listing** | Its own name, map, players and slots, unchanged. The proxy announces it, as above |
| **Plugins** | As in a network, shared ones too. Those that move players find no other server |
| **When it dies** | If it is back before their games give up, players are taken back in. Otherwise they lose their connection, as they would without a proxy |
| **When the proxy restarts** | Nobody is disconnected |
| **IW4MAdmin** | As for a network, with `tools` |

- **It needs the agent too.** Without it the server sees everyone at the proxy's address, so one ban by address would keep everybody out. And the proxy could not tell who is who after a restart.
- **Adding a second server makes it a network.** Only `default` has to be added.
- IW4x has been tried with emulated players: a lone server that crashed took 16 seconds to be back, and its players with it.

## Plugins

**A plugin runs in a network if there is a settings file for it**, in the network's folder or in `shared`. There is no second list to keep in step.

- The file has the plugin's name: `plugins/Balancer.cs`, `plugins/Balancer/` and `Balancer.json` belong together.
- **What a file leaves out is the plugin's default**, so an empty `{}` turns it on.
- A network's file replaces the shared one of the same name as a whole. Nothing is merged between the two. `"enabled": false` in it leaves a shared plugin out.
- The proxy comes with `shared/plugins` for `ServerCommand` and `Permissions`. If your files are somewhere else than the proxy's, copy that folder there, or there is no `/server`. `QuickJoin` comes along but is not turned on: it sends newcomers to the busiest server with room, which is not what a network with a hub wants.
- Plugins of your own go in `plugins` next to `proxy.json`. One there comes before one of the same name that came with the proxy.
- **Plugins in source can be changed while the network runs**, and their settings too: see [Writing a plugin](plugins.md#plugins-in-source).
- A settings file without a plugin is reported, and so is a plugin that no network uses.

**Each network has its own copy**, loaded separately, with its own settings, state and commands. It knows only that network's players and servers. Balancer in two networks is two Balancers, and even what one keeps in `static` fields is not shared.

**A plugin can say which games it is for.** From `shared`, it is then left out of the other networks. In a network's own folder that is a mistake, which is reported.

**No plugin keeps its network from starting.** If one is missing, does not compile or fails, it is reported and the network goes on without it. That is safe for permissions: without an answer, the answer is no.

**Later: plugins of the proxy**, a second, smaller kind that sees all networks, for bans, statistics or Discord. They could do in each network what a plugin there could, but there is no call to move someone between them. To be built with the first one that needs it. People have different ids in different games, so knowing them again everywhere takes something like a `/link` plugin.

## When a server dies

Which server is right for its players depends on the game mode: someone from Search and Destroy may not want to end up in Gun Game. The proxy tries them in this order:

1. What a plugin says, with `ChoosingRescue`
2. The servers in `"rescue": ["hub", "nuke2"]`, if the network has that, in that order
3. Servers playing the same mode, the emptiest first, which also spreads people out
4. The default server, then any other

Those without room come last. Everyone is told what happened and where they are. The second is a setting because only the owner knows it, as when a network has a hub to go back to. Most will not need it.

If there is nowhere else to go, players wait for as long as their games do. A server that is back by then takes them in again.

**A server that is told to `quit`** is the same to its players, however it was told. They do not see its goodbye, which would send them to the main menu. Whoever is kicked still reads why, and a map that is ended with `killserver` throws everyone out as it always has. In Black Ops III, `quit` still does too.

## IW4MAdmin

**Give each network an address for admin tools**, where IW4MAdmin connects:

```json
"tools": "172.31.0.1:28952"
```

- The [command](#running-it) `<network> tools` shows the line to paste into IW4MAdmin. It is for this network alone, so whoever helps run one has no say in the others. A second line is for tools that may only watch. They see the addresses of players as well, so give it only to those who may know them.
- The connection is encrypted, and both sides know each other by the line. So the address may be a public one, if IW4MAdmin runs somewhere else. Name it as it is seen from there: `"toolsAddress": "eu.example.com:28952"`.
- Leaving `tools` out means that no tool can connect.

IW4MAdmin then finds the network's servers by itself. See [Using IW4MAdmin](iw4madmin.md).

## Servers on other machines

The proxy, its servers and IW4MAdmin can each be somewhere else, and one IW4MAdmin can watch several proxies, such as one for each region.

```
IW4MAdmin ──► proxy in Europe ──► servers in Europe
          └─► proxy in America ──► servers in America
```

- **The connections for control are encrypted**, and nobody is let in without the right line. There are no certificates to make or renew.
- **Give servers their outside addresses** in `network.json`, as IW4MAdmin tells them apart by that. If two proxies both have a server at `10.0.0.5:28960`, it leaves the second one out and says so. Statistics belong to the address, so choose it once.
- **A server far from its proxy** makes everything a player does take the longer way. Put a proxy where the servers are, and not one in the middle of the world.

**What to open in the firewalls:**

| On the machine of | Port | Open it to | Who connects |
|---|---|---|---|
| The proxy | `listen`, UDP | Everyone | Players |
| The proxy | `tools`, TCP | IW4MAdmin's address | IW4MAdmin |
| A game server | Its `game` port, UDP | **Only the proxy's address** | The proxy, with the players' packets |
| A game server | Its `agent` port, TCP | **Only the proxy's address** | The proxy |

- Black Ops multiplayer also needs the default server's `agent` port over UDP, again only for the proxy.
- Nothing connects the other way. IW4MAdmin needs no open port for this, and never connects to a game server.
- **Keep the game port closed to others**, as [nobody may join past the proxy](#nobody-joins-a-server-directly). Also, the traffic between proxy and server is the game's own, which this link does not encrypt.
- An agent turns strangers away by itself, but there is no reason to let them try.
- The control port in `proxy.json` stays on the proxy's own machine, and [only takes commands from the proxy's owner](#running-it).

What distance does, with emulated players and the same delay on both hops:

| There and back | A move holds the player for | A chat command is answered after |
|---|---|---|
| 20 ms | 0.2 s | 0.1 s |
| 100 ms | 0.6 s | 0.2 s |
| 180 ms, give or take 40 | 1.2 s | 0.3 s |
| 300 ms | 1.9 s | 0.4 s |

At 500 ms, a move sometimes fails, and the player stays where they are.

**When a connection breaks**, both sides go on where they were as soon as it is back. Nobody is moved for up to 10 seconds, or a little more for servers far away. After that the server counts as down, and its players are moved if they can be. What happens meanwhile is told afterwards: while a tool is away, the proxy keeps 10 minutes or 4 MB for each server, and while the proxy is away, a server keeps 1 minute or 2 MB.

**Copies for rescues** are sent every 3 seconds, and only what has changed. If that is too much for a server far away, `"copySeconds": 10` in its entry makes them less frequent. After a crash, players then go on from a copy that is up to that old.

### A new key

If someone may have seen a line, make a new key. Nobody is disconnected:

1. The [command](#running-it) `agents new` shows a line with both keys. Put it into every server's `PLULOCITY_PROXY`, and start them again one at a time.
2. Do the same for tools, with the lines of `<network> tools`.
3. `agents change` goes over to the new key. Tools have to connect again, which they do by themselves, and whoever has only the old line is turned away.

## Hubs

A hub is a server like any other, and the proxy does not know the word. With the plugin API:

1. `AddServerChooser` sends new players to it.
2. A script on its map lets them choose, and says so with `plulocity_send`.
3. The plugin gets `ScriptMessage` and calls `MoveToAsync` or `MoveGroupAsync`.
4. `MatchEnded` or a command brings them back.

All of it is within one network. What a hub leads to shares that network's listing and plugins, so a plugin for only some of the servers needs a setting that says which.

## Running it

Every network is a program within the program, with its own sockets, players, plugins and timers. They share the process, the control port and the proxy's key.

**Starting.** Networks start side by side, so a slow plugin holds up only its own. A restart of the proxy takes about 0.3 seconds, and players stay on.

**In Docker.** The proxy comes as an image, `ghcr.io/ayymoss/plulocity`, built from the `Dockerfile` here. It holds the program and its plugins, so all there is to mount is `/config`, with `proxy.json` and `networks/`. Use the machine's own network (`network_mode: host`), as otherwise every player can seem to come from Docker's address. `deploy/demo` is a complete example.

- `docker compose pull` and `docker compose up -d` update it. Players stay on, as with any restart: with four on, they heard nothing for 0.55 seconds.
- Newer agents come with it, and servers [restart by themselves](#newer-agents) to get theirs.
- `/config` has to belong to user 1000. An empty one gets a `proxy.json` and the shared plugins, but no network.
- It is healthy while the proxy answers and all networks run. Their game servers do not count, as restarting the proxy would not help them. `docker inspect` shows which network does not run.

### Newer agents

After an update of the proxy, servers still run the agents of the last one. Players notice nothing of that, but what is new may not work yet. So the proxy has those servers restart, and they get the new agent as they start:

- **Only empty ones.** Nobody has been on for a minute, nobody is on the way, and no plugin [keeps slots](plugins.md) there. Bots do not count. Until then people can join as always. The server itself looks once more before it stops.
- **One after the other**, the default server only if no other one is empty that has to restart as well. Each has to run with its new agent for two and a half minutes before the next one follows. With several servers, one only restarts while another takes players.
- **Once for each agent.** If a server comes back with its last agent, or not within 10 minutes, the proxy's log says so, and no other server of the network is restarted for that agent.
- **Only where the server is sure to start again.** Plutainer does that by itself, whatever the container's restart policy is. If the game does not run with the new agent, it goes back to the last one. It leaves out servers with an agent that you put there yourself.
- **The game stays the version it is**, except that Plutonium is updated as at any start, if the new agent works with that.

`"updateAgents": false` in `network.json` turns it off. The log then only names the servers with another agent.

**Without Plutainer**, set `PLULOCITY_RESTART` for the game to the name of a file that does not exist yet, if whatever runs it starts it again when it ends, with the agent that the proxy hands out. The agent makes that file just before it stops the game, so a stop like this can be told from a crash. Remove it before each start. If the agent cannot work in this game, it stops it too, and writes the reason to a file with `.refused` after that name: wait a while before you start it again. While the game runs, the agent touches a second file every 5 seconds, with `.runs` after that name, so that you can tell whether the game hangs.

**With several proxies in front of a server**, it keeps its agent for as long as a proxy that hands out the same one is connected.

**How many players.** One proxy passed on everything for 2000 simulated players in four networks, with their copies, logs and all encryption. That took 3.3 processor cores. At 4000, it lost 0.7% of what they sent on a machine that had other things to do. Use Linux for large networks: there, several threads share the public port, and Windows has only one for it. How many that one manages has not been measured. Copies of players for rescues come on top: see [servers on other machines](#servers-on-other-machines).

**Commands.** In the image, `control` sends one to the running proxy:

```bash
docker compose exec proxy control networks
```

Without Docker, use the `control` in the proxy's folder, on the same machine: `PLULOCITY_CONFIG=proxy.json bash control networks`.

It reads `state/control-token`, next to `proxy.json`. Only the user that the proxy runs as can read that file, so other users and other containers on the machine cannot send commands. The proxy makes a new one at each start, so it needs no backup. A script of your own sends it as the first line to the address in `proxy.json`, and then its commands:

```bash
{ cat state/control-token; echo networks; } | nc 127.0.0.1 28951
```

| | |
|---|---|
| `networks` | Lists them, and how many servers and players each has |
| `agents` | The line for the game servers' `PLULOCITY_PROXY` |
| `<network> tools` | The lines for admin tools |
| `<network> servers`, `<network> status` | Its servers, and what each says of itself |
| `<network> sessions` | Who is on, with a number for each |
| `<network> switch <number> <server>` | Moves someone |
| `<network> drain <server>` | Moves everyone off it, and lets nobody new in. For an update, say |
| `<network> resume <server>` | Opens it again |
| `<network> restart` | Reads the network's files again |

After `restart`, players stay on, as when the proxy restarts. So **changed settings and plugins take effect without touching the other networks**. Adding or removing a network takes a restart of the proxy.

**When something goes wrong**

- A network that cannot start, or fails, is stopped, reported and started again by itself: at once, then after longer and longer waits, up to 30 seconds. The others go on.
- Mistakes in one network's files keep only that one from starting. With mistakes in them, `restart` says so and leaves the network running as it is.
- Networks that would use the same port or the same server are refused, both of them, as the proxy cannot know which is meant.
- It is still one program. A plugin that crashes it, uses up its memory or keeps all its threads busy takes everything down, for as long as a restart takes.

## Not now

- **Adding and removing networks while the proxy runs.** Players stay on through a restart, so little is lost.
- **A line of its own for each network's servers.** There is one for the whole proxy. Only the owner has it, and nobody but the proxy should reach the agents.
- **Checking maps, mods and DLC before a move.** The proxy cannot see what files a player has.
