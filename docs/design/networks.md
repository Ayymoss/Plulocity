# Several networks in one proxy

A proposal, nothing of it is built. Today a proxy carries one game and one group of servers.

## Words

| | |
|---|---|
| **Proxy** | The program. Runs any number of networks, of any mix of games |
| **Network** | A closed group of servers that players can move between. One game, one public port, at most one listing |
| **Listing** | The network's entry in the game's server browser |
| **Listed server** | The game server whose entry it is. It holds the key, if the game needs one, and nobody has to play on it |

A network is a house with one front door. You come in by its door, and to be somewhere else you leave and go in there. So **no player is ever moved between networks**, not even of the same game. Their connection would still run through the first one's door, and neither listing could rightly count them.

To decide between one network and two, ask: should players be able to walk between these without reconnecting? If so, it is one.

One proxy is enough for everything one owner runs. A second one is for someone else's networks, or to keep a crash or an update of one from touching the other.

## Files

```
proxy.json                    the local control port, and little else
plugins/                      the plugins themselves, installed once
shared/plugins/*.json         plugins that every network gets, with their settings
networks/
  nukejacked/
    network.json
    plugins/*.json            this network's own plugins, with their settings
  competitive/
    network.json
    plugins/*.json
```

```json
{
  "game": "t6mp",
  "listen": "0.0.0.0:28958",
  "listedServer": "172.16.249.20:29873",
  "default": "hub",
  "servers": {
    "hub":   { "game": "172.16.249.11:28960", "agent": "172.16.249.11:28970" },
    "nuke1": { "game": "172.16.249.12:28960", "agent": "172.16.249.12:28970" }
  }
}
```

- The folder's name is the network's. Copying, moving or deleting the folder does that to the network, also to another proxy.
- **A plugin runs in a network if there is a settings file for it**, in the network's folder or in `shared`. There is no second list to keep in step. An empty `{}` will do.
- A network's file replaces the shared one of the same name as a whole. Nothing is merged. `"enabled": false` in it leaves a shared plugin out.
- Keys are never in these files. The listed server has them.

### What may be a setting

Only what the proxy cannot find out for itself: the game, ports, addresses, and which plugins. The rest is decided, or up to plugins.

| Decided | Up to plugins |
|---|---|
| Slots are the sum of the real servers, up to what the list takes | Who starts where, balancing, matchmaking |
| Only real people are counted | Hubs, lobbies, parties, ranks |
| Players of a server that dies are moved | Starting and stopping servers |
| Remote control is closed to the public | What the listing says |

So `slotLimit`, `networkTotals`, `forwardRcon` and the listing's `map` and `mode` go. `adminView` stays, as part of the network. If an idea seems to need another setting, the plugin API is probably missing something.

## Plugins

**Of a network.** What there is today, with the same API. Each network has its own copy, with its own settings and commands, that knows only that network's players and servers. Balancer in two networks is two Balancers.

A plugin can say which games it is for. The proxy then says so and does not start that network, rather than let it misbehave.

**Of the proxy.** A second, smaller kind that sees all networks, for bans, statistics or Discord. It can do in each network what a plugin there could, but there is no call to move someone between them. To be built with the first plugin that needs it.

People have different ids in different games' accounts, so knowing them again everywhere takes something like a `/link` plugin.

## Hubs

A hub is a server like any other, and the proxy does not know the word. With what the API has now:

1. `ChoosingServer` sends new players to it.
2. A script on its map lets them choose, and says so with `plulocity_send`.
3. The plugin gets `ScriptMessage` and calls `MoveToAsync` or `MoveGroupAsync`.
4. `MatchEnded` or a command brings them back.

All of it is within one network. What a hub leads to shares that network's listing and plugins, so a plugin for only some of the servers needs a setting that says which.

## When something goes wrong

- A network that cannot start, or fails, is stopped, reported and started again by itself. The others go on. Today any failure stops the whole proxy, which stays right for what they share.
- Mistakes in one network's files keep only that one from starting.
- Two networks with the same port, or the same server, are refused.
- It is still one program. A plugin that crashes it or uses up its memory takes everything down, for as long as a restart takes.

## Order of work

1. After trying CoD4x, IW4x and Black Ops III with real clients, and their server lists. Those may change what a listing needs.
2. Networks in one proxy, with the plugins and settings of each. First T6 multiplayer and zombies together, then two networks of T6 multiplayer.
3. One network failing without the others.
4. Plugins of the proxy, when there is a use for one.

## Not decided

- **Lists of CoD4x, IW4x and Black Ops III.** If a list remembers where an announcement came from, the proxy may have to announce the network itself. For CoD4x it would then need the token, by the name of an environment variable.
- **Where players go when their server dies.** Today that is the default server, then any other that takes them, unless a plugin answers `ChoosingRescue`. That is an assumption, and which server is right depends on the game mode: someone from a Search and Destroy server may not want to end up in Gun Game. It could be said per network, such as `"rescue": ["hub", "nuke1"]` tried in that order, perhaps with a way to spread people over several. Or per server, or left to a plugin.
- **Passwords.** The agents' secret and the password of the admin view are one each for the whole proxy today. The view's should probably be per network.
- **Adding and removing networks while the proxy runs.** Not at first.
