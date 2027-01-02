# Plulocity

**A proxy that turns a group of Call of Duty servers into one network**, in the spirit of Velocity for Minecraft. Players join one address and move between the servers behind it without disconnecting. To them it looks like a map change, and they install nothing.

- **One address, one entry in the server list**, with the real players of all servers and never more slots than there are.
- **Players survive crashes and updates.** If a server dies, its players are moved to another. The proxy itself restarts without dropping anyone.
- **Many networks in one proxy**, of any mix of games, and single servers too.
- **Plugins in C#**, for lobbies, matchmaking, balancing or whatever you come up with. They can be changed while people play.
- **[IW4MAdmin](docs/iw4madmin.md)** watches and controls every server through the proxy, without RCON or log files. One IW4MAdmin can have networks [all over the world](docs/networks.md#servers-on-other-machines).

This is the first release. It works with real players on real servers of every game below, but there are few plugins yet, and things may still change.

## Games

| Game | Runs on | Modes |
|---|---|---|
| World at War | Plutonium | Multiplayer, zombies |
| Black Ops | Plutonium | Multiplayer, zombies |
| Black Ops II | Plutonium | Multiplayer, zombies |
| Modern Warfare 3 | Plutonium | Multiplayer |
| Call of Duty 4 | CoD4x | Multiplayer |
| Call of Duty 2 | The game's own server, with zk_libcod or CoD2x | Multiplayer |
| Call of Duty, United Offensive | The game's own server | Multiplayer |
| Modern Warfare 2 | IW4x | Multiplayer |
| Black Ops III | Ezz BOIII | Multiplayer, zombies |

A real player has joined each of them and moved between servers, and networks of each have been in the game's public server list.

## Getting started

**[Quickstart](docs/quickstart.md)**: two game servers behind one address and IW4MAdmin, with one settings file and one command.

The proxy is the image `ghcr.io/ayymoss/plulocity`. Each game server also runs a small agent, which the proxy hands to servers run with [Plutainer](https://github.com/Ayymoss/Plutainer). Without Docker, see [Setting up each game](docs/games.md).

## Documentation

| To | Read |
|---|---|
| Find out what it is for and how it works | [Overview](docs/overview.md) |
| Set up networks, server lists, plugins | [Setting up networks](docs/networks.md) |
| Know what your game needs | [Setting up each game](docs/games.md) |
| Run zombies | [Zombies and co-op](docs/co-op.md) |
| Use IW4MAdmin | [Using IW4MAdmin](docs/iw4madmin.md) |
| Start servers when they are needed | [Scaling](docs/scaling.md) |
| Be ready for attacks | [Attacks on the proxy](docs/attacks.md) |
| Write a plugin | [Writing a plugin](docs/plugins.md) |
| Work on Plulocity itself | [Development](docs/development.md), [Adding a game](docs/adding-a-game.md) |

`deploy/demo` is a complete example: two networks, two single servers and IW4MAdmin.

## Licence

The proxy and the agents are under the AGPL, version 3 or later. The plugin API and the bundled plugins are under the MIT licence, and **plugins you write can have any licence**, published or not. See [LICENSING.md](LICENSING.md).

Plulocity is not affiliated with Activision, Plutonium, or the other projects named here.
