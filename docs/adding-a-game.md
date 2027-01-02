# Adding a game

A game has two halves. The core knows neither, only the interface to each.

| | Where | What it does |
|---|---|---|
| Adapter | `src/Plulocity.Games/<Game>`, implements `IGame` | Reads the game's packets, and tells clients to change maps |
| Agent | `src/agents/<game>` | Runs inside each server. Hands players over and takes them in. Mostly shared code: a game supplies `engine.h` |

Add the adapter to `src/Plulocity.Proxy/Program.cs`. If something in `Plulocity.Core` has to change for a game, the interface is wrong: fix that, not the core.

Emulated players accept things a real game would not. Before asking someone to try a game, compare what the proxy sends with what a server sends itself: put an emulated player on, change the map by RCON, and look at the `loadingnewmap` they get.

## The adapter

`IGame` documents each member. The one to be careful with is `ReadClient`. Servers may know players by nothing but a connection id, so it must name the id on every packet that has one, and refuse packets a server could read differently.

Some games' clients only connect to a server in the public list, and wrap everything for it from then on. `IEnvelope` is for those: `ClientsGreet` is then true, the default server greets clients, and its agent has another way in for the proxy. See `T5` and `src/agents/t5mp/side_door.h`. Other games leave both out.

What a client does when it is moved to a map or mod it lacks differs from game to game, so watch a real one with `capture`:

| The client | |
|---|---|
| Leaves, asks and joins again | `ClientsFetchMaps` or `ClientsFetchMods` has the proxy take it back to that server. See `T4Game` |
| Takes on another mod only when it joins | `Rejoin` |
| Stays connected and downloads, as in Call of Duty | Nothing is needed |
| Stays connected, but cannot take on another mod or other files that way | `HasToRejoin` has the agent of the server they are on make it leave and come back: see `src/agents/common/rejoin.h`, which CoD4x and Call of Duty 2 use |

What it asks before it logs in decides which mod it loads: name that `BeforeLogin`, or someone who left a server with a mod and joins again keeps it.

How a network gets into the game's list is up to `IAnnouncement`, if the list goes by the address it hears from, or `IRegistration`, if it asks for a key.

`Quake3` has what games of that family share. Move something there once a second game needs it, not before.

## The agent

The work is in `engine.h`: where the game keeps things, and how to copy a player out of one server and into another. `src/agents/common/engine-interface.md` lists what it must define, and the parts an agent can add once that works. Servers that do not run on Plutonium need something else to load the agent, and `common/own_host.h` for the few things the shared code asks of Plutonium. See `cod1` and `cod2`, which the server is started with, `cod4x`, a plugin for Linux, and `iw4x`, which is 64-bit and takes the place of a library the game loads anyway.

The agent speaks [`src/contract/link.proto`](../src/contract/link.proto): messages on TCP connections with TLS. The proxy opens two and keeps them open, one for what happens and for commands, and one for handing players over, so that nothing can hold those up. What tools can ask of a server is described there. The proxy alone asks for more, in commands that begin with `agent.` and have an `Ask` in them, except for `agent.restart`. `<id>` is the number the adapter reads from packets. A refusal says why in words for people, and in a `Cause` if the proxy has to act on it:

| Command | Argument | Answer |
|---|---|---|
| `agent.copy` | `<id>` | A `Copy`: everything the next server needs, or only what has changed since the last one. Only read by the same game's agent. Refused while the player loads |
| `agent.import` | `-`, or for a rescue what `IProgress.Describe` gave | Takes the payload in. Reason: passed to `IGame.ChangeMap` |
| `agent.release` | `<id>` | Forgets a player who has moved on |
| `agent.arrival` | `<id>` | Reason: what `agent.import` answered, for someone still on their way in. Refused for anyone else |
| `agent.rejoin` | `<id>` | Only for games with `HasToRejoin`: has a player leave and log in again after the next map. Refuses with `NOT_YET` until their game knows, and is asked again. They only get the map once `announced` follows: without it, they play on. Reason: that map, passed to `IGame.ChangeMap` |
| `agent.announced` | `<id>` | They have been told to expect the map in `proxy.level`. The agent holds it back until then, or for 1.5 seconds |
| `agent.kick` | `<id>` | Removes a player. Payload: the reason |
| `agent.tell` | `<id>` | Shows a player the payload. Up to 16 wait for someone who is still loading |
| `agent.login.check` | | Only Plutonium's: whether a ticket is genuine. Payload: `CheckTicket`. Output: `CheckedTicket` |
| `agent.login.expect` | | Somebody is about to log in, who are refused otherwise. Payload: `ExpectLogin`. Only if `can` has `login.expect` |
| `agent.address` | `<id>,<address>:<port>` | Where a player really connects from |
| `agent.register` | `<name>` | From now on, report this console command as `proxy.typed` |
| `agent.script` | `<id or ->,<channel>[,<number>,<milliseconds>]` | Leaves the payload for a script to collect. With a number it is a question, which counts for that long. The answer comes as `proxy.answer` |
| `agent.script.forget` | `<id or ->` | Nobody waits for the question any more whose number is the payload |
| `agent.mute` | `<id>` | Payload 1: what they say is kept from the others, and only logged. 0: not any more. Only if `can` has `mute` |
| `agent.listing` | `<slots>` | Only for a server that clients greet: what to put in the server list. Payload: map, mode, then `<player id> <ping> <name>` lines |
| `agent.session` | | The same. Output: passed to `IEnvelope.FromClient` |
| `agent.restart` | | The game stops, to start again with the agent that this proxy hands out. Refused while anyone is on or on their way. Only if `can` has `agent.restart` |
| `agent.status` | | For people |

**Before the game runs**, whatever starts it can wait at the same port to be given the agent, as Plutainer does. Its `Hello` has `wants_agent`, and `game`. It is then sent `agent.file` for each file, with its name as the argument, and `agent.done` with the version.

The lines of the log come from the function that writes it (`engine::hook_log`), so no file is read, and there need not be one.

Moving a player goes: `agent.copy` from the old server, `agent.import` on the new one, `ChangeMap` to the client, `agent.release` on the old. If `agent.import` fails, the player has noticed nothing.
