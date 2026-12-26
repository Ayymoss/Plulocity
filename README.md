# Plulocity

A proxy for Call of Duty servers, in the spirit of Velocity for Minecraft. Players join one address and move between the servers behind it without disconnecting: to them it looks like a map change. If a server dies, its players are moved to another.

The proxy itself stays small. Lobbies, matchmaking, balancing and the like are plugins, written in C#.

| | Tried with |
|---|---|
| Plutonium World at War (T4), Black Ops (T5) and Black Ops II (T6), multiplayer and zombies | Real players |
| Plutonium Modern Warfare 3 (IW5), CoD4x and IW4x multiplayer | A real player, from the public server list |
| Ezz BOIII (Black Ops III), multiplayer and zombies | A real player, from the public server list |

## Layout

| | |
|---|---|
| `src/Plulocity.Core` | The proxy itself. Knows no game |
| `src/Plulocity.Games` | What each game needs, behind `IGame` |
| `src/Plulocity.Proxy` | The program: lists the games and starts the core |
| `src/Plulocity.Api` | What plugins are written against |
| `src/agents` | Runs inside each game server, and hands players over. `common` is shared, and each game has its own `engine.h` |
| `plugins` | Plugins that come with the proxy |
| `deploy/stack` | Game servers and proxy as containers |
| `deploy/iw4madmin` | IW4MAdmin, watching each server or the network as one |
| `deploy/test` | Separate stacks for tests. `t4zm` and `t5zm` are for zombies, see `zombies/push` |
| `tests/integration` | Tests with emulated players on real game servers |
| `tests/Fuzz` | Damaged packets for what reads each game's |
| `tests/ApiProbe` | A plugin and game script that let those tests use the plugin API |
| `tools` | Looking at servers and traffic; `tools/reverse` is for the game itself |
| `scripts` | Building, testing and going live |

In the core: `Networks` runs each network on its own, `Games` defines what a game provides, `Networking` passes packets on, `Servers` knows the servers and talks to their agents, `Players` tracks and moves people, `Plugins` runs plugins, and `Admin` is for the host and admin tools.

## Working on it

```bash
scripts/build.sh            # proxy and plugins, to artifacts/proxy
scripts/test                # builds, then runs every test on the test stacks
scripts/test rejoin groups  # only some
python tests/integration/test_plugins.py   # plugins and settings, here, with simulated servers
python tests/integration/test_networks.py  # networks, the same way
python tests/integration/simulated_network.py  # keeps one running, to try admin tools against
scripts/push-live           # what is committed, without dropping players
```

Needs the .NET 11 SDK, and a Linux host with Docker, the game files and the compilers for the agents: `docker build -t plulocity-build tools/agent-builder`. `deploy/test/make-test-stack 1` makes a test stack there; more of them make the tests faster.

- [Overview](docs/overview.md), for people who have not heard of it
- [Setting up networks](docs/networks.md)
- [Writing a plugin](docs/plugins.md)
- [Using IW4MAdmin](docs/iw4madmin.md)
- [Setting up each game](docs/games.md)
- [Attacks on the proxy](docs/attacks.md)
- [Adding a game](docs/adding-a-game.md)
- [Zombies and co-op](docs/co-op.md)

## Licence

The proxy and the agents are under the AGPL, version 3 or later. The plugin API and the bundled plugins are under the MIT licence, and **plugins you write can have any licence**, published or not. See [LICENSING.md](LICENSING.md).
