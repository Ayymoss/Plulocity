# Development

For working on Plulocity itself. To write a plugin you need none of this: see [Writing a plugin](plugins.md).

## Layout

| | |
|---|---|
| `src/Plulocity.Core` | The proxy itself. Knows no game |
| `src/Plulocity.Games` | What each game needs, behind `IGame` |
| `src/Plulocity.Proxy` | The program: lists the games and starts the core |
| `src/Plulocity.Api` | What plugins are written against |
| `src/agents` | Runs inside each game server, and hands players over. `common` is shared, and each game has its own `engine.h` |
| `plugins` | Plugins that come with the proxy |
| `deploy/demo` | A complete example: two networks, two single servers, IW4MAdmin |
| `deploy/stack` | Game servers and proxy as containers |
| `src/contract` | The messages between tools, the proxy and the agents. MIT licensed, for whoever wants to speak them |
| `deploy/iw4madmin` | Settings for an IW4MAdmin that watches a test stack |
| `deploy/test` | Separate stacks for tests. `t4zm` and `t5zm` are for zombies, see `zombies/push` |
| `tests/integration` | Tests with emulated players on real game servers |
| `tests/Fuzz` | Damaged packets for what reads each game's: `dotnet run -c Release --project tests/Fuzz [packets per game] [seed]` |
| `tests/ApiProbe` | A plugin and game script that let those tests use the plugin API |
| `Dockerfile` | The two images that GitHub publishes: the proxy, and just the agents |
| `tools` | Looking at servers and traffic; `tools/reverse` is for the game itself |
| `scripts` | Building, testing and going live |

In the core: `Networks` runs each network on its own, `Games` defines what a game provides, `Networking` passes packets on, `Links` holds the connections with agents and tools, `Servers` knows the servers and whether they are up, `Players` tracks and moves people, `Plugins` runs plugins, and `Admin` is for the host and admin tools.

## Working on it

```bash
scripts/build.sh            # proxy and plugins, to artifacts/proxy
scripts/test                # builds, then runs every test on the test stacks
scripts/test rejoin groups  # only some
python tests/integration/run_simulated.py  # plugins, networks and server lists, here, with simulated servers. Needs scripts/build.sh first
python tests/integration/run_simulated.py artifacts/proxy rescue mods  # only some
python tests/integration/simulated_network.py  # keeps one running, to try admin tools against
scripts/try-update plutonium  # the newest build of Plutonium or a game, see below
scripts/push-live           # what is committed, without dropping players
```

`tests/integration/test_limits.py` compares what the proxy, the agents and `link.proto` each have to say for themselves. It takes no time and needs nothing.

`tests/integration/test_muting.py` goes straight to one running server of any game, without a proxy: it says how. `tests/integration/test_console.py` has a plugin run commands, change the map and ask the scripts on a test stack of any game.

The simulated tests are `test_networks.py`, `test_plugin_api.py`, `test_plugins.py` and `test_registration.py`. The first three have parts, listed in `PARTS`, each with ports of its own, and `run_simulated.py` runs two for each processor at a time, 16 at most, or as many as `JOBS` says. One after another they take three quarters of an hour. Only one such run fits on a machine. It also runs `test_limits.py`, which only reads the sources.

**Building and the simulated tests** need the .NET 11 SDK and Python. Nothing else, and no game.

**The rest** needs a Linux host with Docker, the game files, and the compilers for the agents: `docker build -t plulocity-build tools/agent-builder`. `deploy/test/make-test-stack 1` makes a test stack there; more of them make the tests faster. `HOST=user@machine` says which host it is.

To build just the images: `docker build -t plulocity .` and `docker build --target agents -t plulocity-agents .`. A proxy from `scripts/build.sh` has no agents to hand out, unless they are built first: `docker build --target agents --output artifacts/agents .`

## When a game has an update

`scripts/try-update plutonium` or `scripts/try-update boiii` gets the newest build, compares it with `src/agents/BUILDS`, and runs what that takes. What changed decides, not what is said about the update:

| What changed | What it takes |
|---|---|
| Nothing that the agents use, such as only Plutonium's launcher | Nothing |
| Only the program that all of Plutonium's games share | The quick check, `tests/integration/test_quick.py`, on a pair of servers for each of the seven games |
| A game's own program | All tests of that game. If the agent refuses it, its addresses in `engine.h` come first |
| The login check or the entry in the server list, as the agent's self-check says, or if the agent's code for them is new | The agent first, then the row above, and somebody who joins once with a real game and looks for the entry |

It ends with `PASS` and the lines for `BUILDS`, or with what failed, and says whether a real client is needed. That last one matters: emulated players do not log in, and servers with `-lan` are in no list.

**The self-check** is one line in a server's log once its game runs: `plulocity: self-check: all found`, or `not found:` and what. It covers what is only used later, and on a Black Ops multiplayer server with `-lan` what only the one without it uses. The proxy logs what an agent did not find, too. What an agent looks for in a game has to go through `needs` in `common.h` to be in that line.

The servers are on the test machine, in a network that nobody else reaches, with made-up keys. It keeps only the logs there. It runs at most four servers at a time, and needs about 1 GB on the disk for each. The quick check of all seven games took four minutes, and all tests of Black Ops III a quarter of an hour. `SERVERS`, `IMAGE` and more are explained in the script. The other games have no such script: run their tests on their stacks in `deploy/test`.

## Updating what it is built with

Nothing does this by itself.

| | Fixed in | To update |
|---|---|---|
| NuGet packages | The project files, and `packages.lock.json` beside each, with hashes. GitHub and the image refuse anything else | Change the version, then `dotnet restore Plulocity.slnx`, and commit the lock files too. `dotnet list Plulocity.slnx package --outdated` shows what is new |
| Debian and the compilers of the agents | The digest in `Dockerfile` and `tools/agent-builder/Dockerfile`. The packages come from Debian's archive of the day that image was made | Put the digest that `docker buildx imagetools inspect debian:12-slim` shows in both |
| Mbed TLS | `version` and `sum` in `tools/agent-builder/install` | Change both |
| .NET | Only `11.0`, so that every build of the image has the latest fixes | |

The last commit that changed the agents, `tools/agent-builder` or `Dockerfile` is the agents' version: `scripts/agent-version`. A server gets the new ones when it is restarted, and [restarts by itself](networks.md#newer-agents) for that.

A new line in `src/agents/BUILDS` alone changes no agent, so no server restarts for it. Each gets the list from the proxy at its next start. One whose update of Plutonium was held back stays on its version until then.

## What GitHub does

| | When | What |
|---|---|---|
| `.github/workflows/image.yml` | A push to `main` that changes the proxy or the agents | Runs the simulated tests and a short `tests/Fuzz`, then publishes `ghcr.io/ayymoss/plulocity` |
| `.github/workflows/agents.yml` | A push to `main` that changes the agents, or what builds them | Publishes `ghcr.io/ayymoss/plulocity-agents`, for whoever installs them without Plutainer |
| `.github/workflows/game-updates.yml` | Every day | Opens an issue when a game has a build that is not in `src/agents/BUILDS`, with the files that changed, the tests that takes and the command for them. One for each update. `python scripts/check_game_updates.py` does the same by hand, without the issue |

A release runs both, and gets a zip of the agents. The tests on real game servers do not run there, so run `scripts/test` before a push.
