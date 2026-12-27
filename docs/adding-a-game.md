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

Some games' clients only connect to a server in the public list, and wrap everything for it from then on. `IEnvelope` is for those: `ClientsGreet` is then true, the default server greets clients, and its agent has another way in for the proxy. See `T5` and `src/agents/t5mp/side_door.h`. Other games leave both out.

How a network gets into the game's list is up to `IAnnouncement`, if the list goes by the address it hears from, or `IRegistration`, if it asks for a key.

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
| `roster` | | Text: `<slots> <start stamp> <map> <mode> <match number> <1 if over> <free slots> <bots> <server number> <address the proxy asks from>`, and what else its level needs, if anything. Payload, a line per player: `<player id> <ping> <id> <1 if emulated> <score> <1 if not here yet> <real address or -> <name>` |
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
| `follow` | `<start stamp>:<line>`, or `-` for now | The game log, pushed as it is written. The connection stays open, see below |
| `listing` | `<slots>` | Only for a server that clients greet: what to put in the server list. Payload: map, mode, then `<player id> <ping> <name>` lines |
| `session` | | The same. Payload: passed to `IEnvelope.FromClient` |
| `status` | | For people |
| `version` | | Text: which version of the agent this is. Payload: which version of its platform it runs, such as `5417` for Plutonium, if the server list wants to know |

**Before the game runs**, whatever starts it can answer at the same port to be given the agent, as Plutainer does. The proxy asks servers that are down for it once a second. Anything but these it has to hang up on, so that the server still counts as down:

| Command | Argument | Answer |
|---|---|---|
| `agent` | | Text: for which game, by its `game` in `network.json` |
| `file` | `<name>` | Keeps the payload as this file: those of the game's folder in `agents`, and `BUILDS` |
| `done` | `<version>` | That was all of them |

After `follow` the agent answers `ok`, and then sends `<next> <missed> <length>\n` and that many bytes, again and again: whole lines, at once when the game writes them, or none every 5 seconds as a sign of life. `<next>` is what to ask for after a lost connection. The agent keeps lines for a minute, up to 1 MB, whether they have been fetched or not. `<missed>` counts those that were too old. The lines come from the function that writes the log (`engine::hook_log`), so no file is read, and there need not be one.

Moving a player goes: `export` from the old server, `import` on the new one, `ChangeMap` to the client, `release` on the old. If `import` fails, the player has noticed nothing.
