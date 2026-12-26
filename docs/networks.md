# Setting up networks

One proxy can carry several networks, of any mix of games. Each has its own folder, and what happens to one does not matter to the others.

## Words

| | |
|---|---|
| **Proxy** | The program. Runs any number of networks, of any mix of games |
| **Network** | A closed group of servers that players can move between. One game, one public port, at most one listing |
| **Listing** | The network's entry in the game's server browser |
| **Listed server** | For games whose list needs one: the game server whose entry it is. It holds the key, and nobody plays on it |
| **Standalone server** | A network of one. The proxy only relays it. In the files it is like any other network |

A network is a house with one front door. You come in by its door, and to be somewhere else you leave and go in there. So **no player is ever moved between networks**, not even of the same game. Their connection would still run through the first one's door, and neither listing could rightly count them.

### One network or two?

Ask: should players be able to walk between these without reconnecting? If so, it is one. But only if they can. Everything in a network has to have the same

- **game and mode of play.** Multiplayer and zombies are two networks, also in Black Ops III, where both are the same program.
- **mod**, if there is one. Clients load it when they join, not when they are moved.
- **maps the players own.** A game checks for a map's DLC before it joins, but not when it is moved.

A network has at most 16 servers. Their numbers, 0 to 15 (`PLULOCITY_SERVER_NUMBER`), are how a player's game tells one server's map from another's.

One proxy is enough for everything one owner runs. A second one is for someone else's networks, or to keep a crash or an update of one from touching the other.

## Files

```
proxy.json                    the local control port: { "admin": "127.0.0.1:28951" }
plugins/                      the plugins themselves, installed once
state/                        plugins the proxy has compiled
shared/plugins/*.json         plugins that every network gets, with their settings
networks/
  nukejacked/
    network.json
    plugins/*.json            this network's own plugins, with their settings
    state/                    what the proxy remembers. Do not edit
    admin/games_mp.log        for IW4MAdmin, if it watches the network
  rust/
    network.json              a standalone server
```

```json
{
  "name": "NukeJacked",
  "game": "t6mp",
  "listen": "0.0.0.0:28958",
  "listedServer": { "game": "172.16.249.20:28958", "agent": "172.16.249.20:28970" },
  "default": "hub",
  "servers": {
    "hub":   { "game": "172.16.249.11:28960", "agent": "172.16.249.11:28970" },
    "nuke1": { "game": "172.16.249.12:28960", "agent": "172.16.249.12:28970" }
  }
}
```

- **The folder's name is the network's**, for the control port, the log and its password: small letters, digits and dashes. `name` is what people see.
- To copy a network, copy its folder without `state`. To move it to another proxy, take `state` along, and players who are on stay on.
- Keys are never in these files. The listed server has them.
- A setting that does not exist is an error, not ignored, so that a typing mistake shows.
- `rescue`, `adminView`, `announce` and `listedServer` are explained below. `capture` names a file to record raw packets to when looking for a fault. It contains login material.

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

Trying every game with a real client showed that there are three ways onto a list. The game decides which, and the proxy says so if the file has the wrong one.

| Way | Games | In `network.json` | Most slots shown |
|---|---|---|---|
| A listed server with a key, which the proxy tells what to say | The Plutonium games | `listedServer` | 64 |
| A listed server with a token, which only announces | CoD4x | nothing. It has to state all the slots itself | 64 |
| The proxy announces the network | IW4x, Black Ops III | `"announce": true` | 18 for IW4x, else 64 |

- **Without any of these the network is not listed**, and players need its address.
- **A listed server has to use the same port number as `listen`**, as lists take the number from it. It runs at another address of the machine, such as a container's, where only the proxy reaches it.
- **Servers behind the proxy must not announce themselves**: no key or token, `sv_lanOnly 1` on IW4x, `-master-servers` on Black Ops III.
- **A listing is full only when the network is.** With more people on than it can show, it says one less than its maximum for as long as there is room, because games do not even try to join a full server.
- **The name** is `name`, in everything the proxy answers. A listed server reports its own name to the list, so give it the same one.
- **The map and mode** are the default server's. With a listed server that reports to Plutonium, a plugin can show something else.

Two networks of one game are two listings, so on Plutonium that takes two keys. How Plutonium counts servers behind an entry towards its hosting limits is still an open question to them.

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
| **Listing** | Its own name, map, players and slots, unchanged. With a key or token of its own it announces itself, and `network.json` says nothing of it. On IW4x and Black Ops III the proxy announces it |
| **Plugins** | As in a network, shared ones too. Those that move players find no other server |
| **When it dies** | If it is back before their games give up, players are taken back in. Otherwise they lose their connection, as they would without a proxy |
| **When the proxy restarts** | Nobody is disconnected |
| **IW4MAdmin** | Watches the server itself, over a private address |

- **It needs the agent too.** Without it the server sees everyone at the proxy's address, so one ban by address would keep everybody out. And the proxy could not tell who is who after a restart.
- **Adding a second server makes it a network.** On Plutonium and CoD4x its key then has to move to a listed server.
- **Black Ops multiplayer takes two servers even so**: a `listedServer` with the key, and the one people play on. Its clients greet the first, and the second only hears the proxy with `-lan`.
- **With a key of its own, a server's port has to be that of `listen`**, as above. Being listed and played on at once has not been tried with a real key yet. IW4x has been tried with emulated players: a lone server that crashed took 16 seconds to be back, and its players with it.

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

## IW4MAdmin

**Each network can have its own view for IW4MAdmin, which shows it as one server.** IW4MAdmin cannot tell the difference: to it, each is a server with an address, a password and a log.

```json
"adminView": "172.31.0.1:28952"
```

| To watch | Add to IW4MAdmin |
|---|---|
| A network as a whole | Its view, as one server |
| The servers of a network, each for itself | Those servers, as if there were no proxy |
| A standalone server | That server |

- One IW4MAdmin can have all of these at once, of different games.
- **For each network, choose the view or its servers.** With both in one IW4MAdmin, every command would run twice and everyone would count twice. Two instances with different command prefixes work.
- A ban holds wherever that IW4MAdmin sees the player under the same id, which in general means in the same game.
- The view uses the network's `name`, and its log is always `admin/games_mp.log` in the network's folder.
- Each view has its own password, in an environment variable with the folder's name: `PLULOCITY_ADMIN_PASSWORD_NUKEJACKED`, with `_` for a dash. Whoever helps run one network then has no say in the others. Without it the view does not open, and the log says so.
- Leaving `adminView` out means there is no view of that network.

**Later: support for Plulocity in IW4MAdmin itself.** A view has to pass for a single game server, so IW4MAdmin shows one map, one list of players and nothing of what is behind it. If it knew what a network is, it could show its servers with their maps and who is on which, and offer moving players and commands for one server. The view would have to say that it is one, and tell it those things. We can make that change in IW4MAdmin ourselves. Until then, and for older versions, the view stays as it is.

## Hubs

A hub is a server like any other, and the proxy does not know the word. With the plugin API:

1. `ChoosingServer` sends new players to it.
2. A script on its map lets them choose, and says so with `plulocity_send`.
3. The plugin gets `ScriptMessage` and calls `MoveToAsync` or `MoveGroupAsync`.
4. `MatchEnded` or a command brings them back.

All of it is within one network. What a hub leads to shares that network's listing and plugins, so a plugin for only some of the servers needs a setting that says which.

## Running it

Every network is a program within the program, with its own sockets, players, plugins and timers. They share the process, the control port and the agents' secret.

**Starting.** Networks start side by side, so a slow plugin holds up only its own. A restart of the proxy takes about 0.3 seconds, and players stay on.

**In Docker.** The proxy comes as an image, `ghcr.io/ayymoss/plulocity`, built from the `Dockerfile` here. It holds the program and its plugins, so all there is to mount is `/config`, with `proxy.json` and `networks/`. Use the machine's own network (`network_mode: host`), as otherwise every player can seem to come from Docker's address. `deploy/demo` is a complete example.

- `docker compose pull` and `docker compose up -d` update it. Players stay on, as with any restart: with four on, they heard nothing for 0.55 seconds.
- `/config` has to belong to user 1000. A new one gets a `proxy.json` and the shared plugins, but no network.
- It is healthy while the proxy answers and all networks run. Their game servers do not count, as restarting the proxy would not help them. `docker inspect` shows which network does not run.

**Control port.** Send it lines, such as with `nc 127.0.0.1 28951`. `networks` lists them. Everything else starts with a network's name: `nukejacked sessions`, `nukejacked switch 4 hub`, `nukejacked drain nuke1`, and `nukejacked restart`, which reads its files again. Players stay on, as when the proxy restarts. So **changed settings and plugins take effect without touching the other networks**. Adding or removing a network takes a restart of the proxy.

**When something goes wrong**

- A network that cannot start, or fails, is stopped, reported and started again by itself: at once, then after longer and longer waits, up to 30 seconds. The others go on.
- Mistakes in one network's files keep only that one from starting. With mistakes in them, `restart` says so and leaves the network running as it is.
- Networks that would use the same port or the same server are refused, both of them, as the proxy cannot know which is meant.
- Of two servers in a network with the same number, only the first gets players. They would get stuck moving between them.
- It is still one program. A plugin that crashes it, uses up its memory or keeps all its threads busy takes everything down, for as long as a restart takes.

## Not now

- **Adding and removing networks while the proxy runs.** Players stay on through a restart, so little is lost.
- **A secret for each network's agents.** There is one for the whole proxy. Only the owner has it, and nobody but the proxy should reach the agents.
- **Checking mods and DLC before a move.** It would tell the owner of a mistake, but the rule above is simple enough to begin with.
