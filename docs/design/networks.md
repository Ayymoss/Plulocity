# Several networks in one proxy

A proposal, nothing of it is built. Today a proxy carries one game and one group of servers.

Reviewed on 2026-12-26 against the code and the tests with real players. [What the review changed](#what-the-review-changed) is at the end, and [To decide](#to-decide) has the four questions that need an answer before building.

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

A network has at most 16 servers. Their numbers, 0 to 15, are how a player's game tells one server's map from another's.

One proxy is enough for everything one owner runs. A second one is for someone else's networks, or to keep a crash or an update of one from touching the other.

## Files

```
proxy.json                    the local control port
plugins/                      the plugins themselves, installed once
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

### What may be a setting

Only what the proxy cannot find out for itself: the game, names, ports, addresses, and which plugins. The rest is decided, or up to plugins.

| Decided | Up to plugins |
|---|---|
| Slots are the sum of the real servers, up to what the list takes | Who starts where, balancing, matchmaking |
| Only real people are counted | Hubs, lobbies, parties, ranks |
| Players of a server that dies are moved | Which server they are moved to, if the usual one is not right |
| Remote control is closed to the public | Starting and stopping servers |
| The listing shows the default server's map and mode | Showing something else there |

So `slotLimit`, `networkTotals`, `forwardRcon` and the listing's `map` and `mode` go. `adminView` stays, for each network. If an idea seems to need another setting, the plugin API is probably missing something.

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
- **A listing is full only when the network is.** With more people on than it can show, it says one less than its maximum for as long as there is room, because games do not even try to join a full server. The proxy does that where it announces a network. Listed servers still have to learn it.
- **The name** is `name` where the proxy announces, or else the listed server's own. Today it is whichever server newcomers are being sent to, so it can change when one fills up.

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
- **To be tried first:** that a server with a key can be listed and played on at once. So far those were always two servers. It has to use the port number of `listen`, as above. Black Ops multiplayer is the hardest, as its clients greet the listed server before they play.
- **Also to be tried:** taking players back into the only server there is. The code is meant to do it, but every test so far had another server to go to.

## Plugins

**A plugin runs in a network if there is a settings file for it**, in the network's folder or in `shared`. There is no second list to keep in step.

- The file has the plugin's name: `plugins/Balancer.cs`, `plugins/Balancer/` and `Balancer.json` belong together.
- **What a file leaves out is the plugin's default**, so an empty `{}` turns it on. The proxy does not do that yet: today `{}` gives zeros and nothing instead, on which QuickJoin fails.
- A network's file replaces the shared one of the same name as a whole. Nothing is merged between the two. `"enabled": false` in it leaves a shared plugin out.
- The proxy comes with `shared/plugins` for `ServerCommand`, `QuickJoin` and `Permissions`, or a new network would not even have `/server`.
- A settings file without a plugin is reported, and so is a plugin that no network uses.

**Each network has its own copy**, loaded separately, with its own settings, state and commands. It knows only that network's players and servers. Balancer in two networks is two Balancers, and even what one keeps in `static` fields is not shared.

**A plugin can say which games it is for.** From `shared`, it is then left out of the other networks. In a network's own folder that is a mistake, which is reported.

**No plugin keeps its network from starting.** If one is missing, does not compile or fails, it is reported and the network goes on without it. That is safe for permissions: without an answer, the answer is no.

**The API gets its right name.** What plugins call `Proxy` is their network, so `IProxy` becomes `INetwork`, and `context.Proxy` becomes `context.Network`. That is easy now, while nobody else has plugins, and leaves the name free for what follows.

**Plugins of the proxy** are a second, smaller kind that sees all networks, for bans, statistics or Discord. They can do in each network what a plugin there could, but there is no call to move someone between them. To be built with the first one that needs it. People have different ids in different games, so knowing them again everywhere takes something like a `/link` plugin.

## When a server dies

Which server is right for its players depends on the game mode: someone from Search and Destroy may not want to end up in Gun Game. The proxy knows what every server is playing, so it can do better than today's "the default, then any":

1. What a plugin says, with `ChoosingRescue`
2. The servers in `"rescue": ["hub", "nuke2"]`, if the network has that, in that order
3. Servers playing the same mode, the emptiest first, which also spreads people out
4. The default server, then any other

Always only servers with room. Everyone is told what happened and where they are.

The second is a setting because only the owner knows it, as when a network has a hub to go back to. Most will not need it.

## IW4MAdmin

Today the admin view is the whole proxy as one server. With several networks that would mix them up, so **each network has its own view, and the proxy as a whole has none**. IW4MAdmin cannot tell the difference: to it, each is a server with an address, a password and a log.

```json
"adminView": "172.31.0.1:28952"
```

| To watch | Add to IW4MAdmin |
|---|---|
| A network as a whole | Its view, as one server |
| The servers of a network, each for itself | Those servers, as if there were no proxy |
| A standalone server | That server |

- One IW4MAdmin can have all of these at once, of different games.
- **For each network, choose the view or its servers.** With both in one IW4MAdmin, every command would run twice and everyone would count twice. Two instances with different command prefixes work, as today.
- A ban holds wherever that IW4MAdmin sees the player under the same id, which in general means in the same game.
- The view uses the network's `name`, and its log is always `admin/games_mp.log` in the network's folder.
- Each view has its own password, in an environment variable with the folder's name: `PLULOCITY_ADMIN_PASSWORD_NUKEJACKED`, with `_` for a dash. Whoever helps run one network then has no say in the others. Without it the view does not open, and the log says so.
- Leaving `adminView` out means there is no view of that network.

**Later: support for Plulocity in IW4MAdmin itself.** A view has to pass for a single game server, so IW4MAdmin shows one map, one list of players and nothing of what is behind it. If it knew what a network is, it could show its servers with their maps and who is on which, and offer moving players and commands for one server. The view would have to say that it is one, and tell it those things. We can make that change in IW4MAdmin ourselves. Until then, and for older versions, the view stays as it is.

## Hubs

A hub is a server like any other, and the proxy does not know the word. With what the API has now:

1. `ChoosingServer` sends new players to it.
2. A script on its map lets them choose, and says so with `plulocity_send`.
3. The plugin gets `ScriptMessage` and calls `MoveToAsync` or `MoveGroupAsync`.
4. `MatchEnded` or a command brings them back.

All of it is within one network. What a hub leads to shares that network's listing and plugins, so a plugin for only some of the servers needs a setting that says which.

## Running it

Every network is a program within the program, with its own sockets, players, plugins and timers. They share the process, the control port and the agents' secret.

**Starting.** Networks start side by side, so a slow plugin holds up only its own. This matters, as players of all networks wait while the proxy restarts, which today takes about 0.3 seconds.

**Control port.** The commands of today, after the network's name: `nukejacked sessions`, `nukejacked switch 4 hub`. New are `networks`, and `nukejacked restart`, which reads its files again. Players stay on, as when the proxy restarts. So **changed settings and plugins take effect without touching the other networks**. Adding or removing a network takes a restart of the proxy at first.

**When something goes wrong**

- A network that cannot start, or fails, is stopped, reported and started again by itself: at once, then after longer and longer waits, up to 30 seconds. The others go on. Today any failure stops the whole proxy, which stays right for what they share.
- Mistakes in one network's files keep only that one from starting.
- Networks that would use the same port, the same server or the same password variable are refused, both of them, as the proxy cannot know which is meant.
- Two servers of a network with the same number are refused too. Today nothing notices, and players get stuck when they move. For that the agents have to report their number.
- It is still one program. A plugin that crashes it, uses up its memory or keeps all its threads busy takes everything down, for as long as a restart takes.

## Moving over

Nobody but us runs this yet, so there is no support for the old single `proxy.json`. Each of our stacks gets its file turned into `networks/<name>/network.json`, with `state` moved along so that players stay on. The live World at War stack comes last.

## Order of work

Each step ends with every game's tests passing, and is of use without the next.

1. **What is wrong today and does not depend on networks**: defaults for settings a file leaves out, "full only when full" for listed servers, server numbers the proxy can check, and the API's names.
2. **The new files, still with one network**, and all stacks moved over.
3. **Several networks**, each with its own plugins, settings, state, view and password. First T6 multiplayer and zombies in one proxy, then two networks of one game, then different games.
4. **Each on its own**: one failing or restarting without the others noticing.
5. **Rescue by game mode**, and the `rescue` setting.
6. **Standalone servers**: IW4x first, which needs no key, then one with a Plutonium key, then Black Ops.
7. Plugins of the proxy, when there is a use for one.
8. Support for networks in IW4MAdmin. Parked, but needed: see [IW4MAdmin](#iw4madmin).

With real players: a move, a proxy restart and a crash in one network while someone plays in another, and both listings with the right counts.

## To decide

Each has what this page assumes. Say so if you see it differently.

1. **Rescue:** same game mode first, with `rescue` for owners who want their own order. The alternative is only the setting, or only plugins.
2. **`IProxy` becomes `INetwork`** in the plugin API.
3. **A plugin that fails never stops its network.** Before, one for the wrong game would have, which would have let one shared plugin stop every network it was not made for.
4. **`QuickJoin` in the plugins that come turned on.** It sends newcomers to the busiest server with room rather than to the default one, which is not what a network with a hub wants. It could be installed but not turned on.

## Not now

- **Adding and removing networks while the proxy runs.** Players stay on through a restart, so little is lost.
- **A secret for each network's agents.** There is one for the whole proxy. Only the owner has it, and nobody but the proxy should reach the agents.
- **Checking mods and DLC before a move.** It would tell the owner of a mistake, but the rule above is simple enough to begin with.

## What the review changed

| Was | Problem | Now |
|---|---|---|
| One way to be listed, `listedServer` with one address | There are three, which the real-client tests showed. Some games also need two addresses | [Listings](#listings) |
| An empty `{}` turns a plugin on | It would, with zeros and nothing for settings | Defaults for what is left out |
| A plugin for another game stops the network | One shared plugin would stop all others | It is left out there |
| Nothing said about the bundled plugins | A new network would have had no `/server` | They come in `shared/plugins` |
| A standalone server's players always lose their connection when it dies | The proxy takes them back if it returns in time | Corrected, and to be tested |
| IW4x is the only game where the proxy announces | Black Ops III is too | Both, tested |
| A ban applies to every game | Ids differ between games | Corrected |
| No limit on servers in a network | There are 16 numbers, and nothing notices one used twice | Said, and checked |
| Nothing on where state is kept | Copying a folder would have copied who is playing | `state`, left out of a copy |
| Failing on its own came as step 4, after standalone servers | It follows from how networks are built, and restarting one gives new settings without a pause for all | Straight after networks |
| Where the dead server's players go was open | It needed an answer that fits game modes | [When a server dies](#when-a-server-dies) |
