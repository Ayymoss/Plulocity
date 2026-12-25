# Adding a game

A game has two halves. The core knows neither, only the interface to each.

| | Where | What it does |
|---|---|---|
| Adapter | `src/Plulocity.Games/<Game>`, implements `IGame` | Reads the game's packets, and tells clients to change maps |
| Agent | `src/agents/<game>` | Runs inside each server. Hands players over and takes them in. Mostly shared code: a game supplies `engine.h` |

Emulated players accept things a real game would not. Before asking someone to try a game, compare what the proxy sends with what a server sends itself: put an emulated player on, change the map by rcon, and look at the `loadingnewmap` they get. Black Ops II zombies turned out to say which part of the map, too (`more_about_level`).

Then add the adapter to `src/Plulocity.Proxy/Program.cs`. If something in `Plulocity.Core` has to change for a game, the interface is wrong: fix that, not the core.

## The adapter

`IGame` documents each member. The one to be careful with is `ReadClient`. Servers may know players by nothing but a connection id, so it must name the id on every packet that has one, and refuse packets a server could read differently.

Some games' clients only connect to a server in the public list, and wrap everything for it from then on. `IEnvelope` is for those: the listed server becomes the proxy's `frontDoor`, which greets clients and has no players of its own. See `T5`. Other games leave `NewEnvelope` out.

`Quake3` has what games of that family share. Move something there once a second game needs it, not before.

## The agent

Servers that do not run on Plutonium need something else to load the agent, and `common/own_host.h` for the few things the shared code asks of Plutonium. See `cod4x`, a plugin for Linux, and `iw4x`, which is 64-bit and takes the place of a library the game loads anyway.

The work is in `engine.h`: where the game keeps things, and how to copy a player out of one server and into another. `src/agents/common/engine-interface.md` lists what it must define, and the parts an agent can add once that works. A game that cannot use the shared code at all can still speak the protocol below.

It listens on a TCP port, for one request per connection:

```
-> <secret> <command> <argument, or -> <payload length>\n<payload>
<- ok|err <payload length> <text>\n<payload>
```

`<id>` is the connection id: the number the adapter reads from packets. Text is Latin-1.

| Command | Argument | Answer |
|---|---|---|
| `roster` | | Text: `<slots> <start stamp> <map> <mode> <match number> <1 if over> <free slots> <bots>`. Payload, a line per player: `<player id> <ping> <id> <1 if emulated> <score> <1 if not here yet> <real address or -> <name>` |
| `events` | | What happened since the last time, a line each: `<id> <command> <arguments>` for a typed command, `! <id> all\|team <text>` for chat, `@ <id or -> <channel> <text>` from a script, `> <id> <level>` for someone on their way in when the next game started |
| `export` | `<id>` | Payload: everything the next server needs. Only read by the same game's agent. Refused while the player loads |
| `import` | `-`, or for a rescue what `IProgress.Describe` gave | Takes the payload in. Text: passed to `IGame.ChangeMap` |
| `release` | `<id>` | Forgets a player who has moved on |
| `arrival` | `<id>` | Text: what `import` answered, for someone still on their way in. Refused for anyone else |
| `announced` | `<id>` | They have been told to expect the map in the `>` event. The agent holds it back until then, or for 1.5 seconds |
| `kick` | `<id>` | Removes a player. Payload: the reason |
| `tell` | `<id>` | Shows a player the payload. Refused while they load |
| `address` | `<id>,<address>:<port>` | Where a player really connects from |
| `register` | `<name>` | From now on, report this console command |
| `script` | `<id or ->,<channel>` | Leaves the payload for a script to collect |
| `log` | `<position, or -1 for the end>` | Payload: the game log from there. Text: the new position |
| `listing` | `<slots>` | What to put in the server list. Payload: map, mode, then `<player id> <ping> <name>` lines |
| `session` | | Only for a front door. Payload: passed to `IEnvelope.FromClient` |
| `status` | | For people |

Moving a player goes: `export` from the old server, `import` on the new one, `ChangeMap` to the client, `release` on the old. If `import` fails, the player has noticed nothing.

## Looked at, not done

**Black Ops III (Ezz BOIII).** Its servers have a folder for plugins, and players connect much as in the older games: a challenge, a signed `connect`, then map and game by number. But the server program is encrypted on disk and only decrypts itself in memory. BOIII's source gives the players' structure in part, and names the functions for logging in, dropping and commands. It does not have those for setting up a connection, letting someone into the game or sending the map. Without them an agent would need the decrypted program taken from memory, which we have not done. BOIII's developers may be able to help instead: a function in BOIII that hands a player over would be better than an agent.
