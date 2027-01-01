# Setting up each game

Every server behind the proxy runs the **agent**, a library that the game loads. It hands players over, tells the server their real addresses, and passes on its log. It needs these in the server's environment:

| | |
|---|---|
| `PLULOCITY_AGENT_PORT` | Where the agent listens. Only the proxy may reach it |
| `PLULOCITY_PROXY` | The line that the proxy's [command](networks.md#running-it) `agents` shows. The same for all its servers |

`game` in a network's `network.json` says which game it is.

**With Plutainer** there is nothing else to install. The proxy has the agents of all games, and hands each server its own whenever that starts. So **to get newer agents, update the proxy.** Its log names the servers that still run another one, and they [restart by themselves](networks.md#newer-agents) once they are empty.

- A server's first start waits for the proxy. After that it has the last agent it was given, and goes on with that if the proxy does not come within 15 seconds.
- Your own file in the agent's place is left alone. Delete it to get the proxy's.

**Without it**, copy the file yourself. They are in the folder `agents` of the proxy's image. Every release has a zip of all agents, and `ghcr.io/ayymoss/plulocity-agents` is an image with nothing else in it. To build them: `docker build --target agents --output out .`. The same source and version give the same files, so you can check ours against `SHA256SUMS`.

| Game | `game` | Agent | Goes in |
|---|---|---|---|
| World at War | `t4mp`, `t4sp` | `t4mp`, `t4sp` | `plugins` of Plutonium |
| Black Ops | `t5mp`, `t5sp` | `t5mp`, `t5sp` | the same |
| Black Ops II | `t6mp`, `t6zm` | `t6mp`, `t6zm` | the same |
| Modern Warfare 3 | `iw5mp` | `iw5mp` | the same |
| CoD4x | `cod4x` | `cod4x` | `plugins` next to the server. Add `loadPlugin plulocity-agent` to its settings, which Plutainer does for you |
| Call of Duty | `cod1` | `cod1` | anywhere. Start the server with `LD_PRELOAD` set to it, and to its add-on after that: `LD_PRELOAD="plulocity-agent.so vcodlib.so"` |
| United Offensive | `coduo` | `coduo` | the same |
| Call of Duty 2 | `cod2` | `cod2` | the same, with `libcod2.so` |
| CoD2x | `cod2x` | `cod2x` | the same, with `libCoD2x.so` |
| IW4x | `iw4x` | `iw4x` | next to `iw4x.exe`, as `powrprof.dll` |
| Black Ops III (Ezz BOIII) | `boiii` | `boiii` | `boiii/plugins` next to the game |

`deploy/test` has a complete example for each.

## After an update of the game

The agent may say `unsupported game binary`. It then stops the server, as anyone could join it past the proxy. Update the proxy, as newer agents come with it, and start the server again. Plutainer does that by itself, with a pause in between.

Until there is a newer agent, you can remove `PLULOCITY_PROXY` and `PLULOCITY_AGENT_PORT` from that server to have it run without one. Then close its game port to everyone but the proxy, as nothing in the server turns people away any more. They can join it through the proxy, once it has run for 20 seconds without its agent and no other server has room. But:

- nobody can be moved to it or away, or rescued from it
- players' addresses are not known on it, only the proxy's
- restarting the proxy disconnects those who are on it
- IW4MAdmin sees nobody there, and can kick or ban nobody
- on Plutonium, a server with its agent has to check who players are. If the network has none, nobody new gets in

`"withoutAgent": false` in `network.json` keeps people out instead. If all servers are without their agent, nobody can join then.

[`src/agents/BUILDS`](../src/agents/BUILDS) lists the builds that work. The proxy hands that out too, and Plutainer holds back an update of Plutonium that changes a game to one that is not among them.

A smaller change may leave only a part without effect. Each server's log has one line about that once its game runs, `plulocity: self-check: all found`, or `not found:` with what. The proxy's log names such servers. Newer agents, which come with the proxy, are the remedy here too.

## Plutonium: World at War, Black Ops, Black Ops II, Modern Warfare 3

- **Servers run with `-lan`**, all but the default one of a Black Ops multiplayer network. They then take only players that the proxy has announced to them, and the proxy [checks who those are](networks.md#who-players-are). Ranks, classes and unlocks are as on any other server.
- **Servers behind the proxy need no real key**, only some text in its place. The proxy has it: see [Listings](networks.md#listings).
- **Black Ops multiplayer is the exception.** Players' games first contact a server that is logged in to the online service, so the network's default server has the key, and runs without `-lan` unless the network is in offline mode, on the port number of `listen`, with 18 slots. The proxy sends it players' packets by the agent's port, over UDP. The [quickstart](quickstart.md#black-ops-multiplayer) has what to set.
- **Black Ops multiplayer after an update of Plutonium:** the default server's log may say `this Plutonium version is not known (...), so the listing is left as it is`. The network's entry in the server list then shows only that server's own players and slots, and all else works. Update the proxy and restart that server.
- **Black Ops multiplayer:** if the proxy restarts just as someone logs in again after a crash, they have to join once more.
- **Black Ops and Black Ops II answer admin tools only at addresses they are told of.** That only matters for an [IW4MAdmin without support for Plulocity](iw4madmin.md#without-support-for-plulocity).
- World at War sometimes crashes while it starts, also without the agent. Have something start it again, as Plutainer and Docker do.
- For zombies, see [Zombies and co-op](co-op.md).

## CoD4x

- For server releases 21.2 (build 1154, which Plutainer installs) and 21.3 (build 1231), on Linux, 32-bit. A network can have both.
- The agent is a CoD4x plugin, and calls many functions of the server that its plugin interface does not offer. Both are under the AGPL.
- CoD4x has [conditions for hosts](https://github.com/callofduty4x/CoD4x_Server#usage-conditions-for-server-hosters). They ask for the source of server plugins, and for content connected to the server when its developers request it. Plugins of the proxy do not run in CoD4x, so we do not think they are meant, but the wording is broad. Read it if you use closed ones.
- Give each server its slots on the command line, `+set sv_maxclients 32`. CoD4x ignores the number in its settings file and has 16. Plutainer takes it from there for you.
- The game's browser leaves out servers that state more than 64 slots, so that is the most the entry shows.
- Servers behind the proxy get no `sv_authtoken`. The proxy has the token.
- The server needs `steam_api.so` and `steamclient.so` next to it. Without them it does not know who players are, and the proxy cannot move them.
- `sv_legacyguidmode` has to be the same on all servers of a network, as it decides which id players have. A server refuses to take somebody over who would be somebody else there.
- Its own bans go by address too. See [Using IW4MAdmin](iw4madmin.md).

## Call of Duty, United Offensive, Call of Duty 2

- For the games' own servers for Linux: Call of Duty 1.5, United Offensive 1.51 and Call of Duty 2 1.3. Call of Duty 2 may have [zk_libcod](https://github.com/ibuddieat/zk_libcod) v16.0, or [CoD2x](https://github.com/callofduty2x/CoD2x).
- **`cod2` and `cod2x` are two games to the proxy**, as CoD2x servers turn away players without it. Players who have CoD2x can join both kinds.
- **Ids come from the makers of the game**, who tell a server whose key is in use at a player's address. The agent has it ask about the player's own address instead of the proxy's.
  - Servers need to reach the internet for that. They ask over UDP: `codauthorize.activision.com:20500`, `coduoauthorize.activision.com:20600` or `cod2master.activision.com:20700`.
  - **Players on your own network have the id 0**, as nobody is asked about them. With `net_lanauthorize 1` they are asked about too, but by an address the makers do not know, so they cannot join.
- CoD2x makes its ids from the player's computer. The same player has another id on `cod2` servers, and ids can be negative.
- **Players can change their name at any time** with `/name`. No log tells.
- **Call of Duty 2 servers announce themselves**, whatever `dedicated` is set to. With zk_libcod, put `+set sv_noMaster 1` on the command line. CoD2x has no such setting: have `cod2master.activision.com` and `master.cod2x.me` lead nowhere on that machine, except that the first is also where it asks for ids. If its port cannot be reached from the internet, it is not listed either. Call of Duty and United Offensive have `dedicated 1` for that.
- `"announce": true` in `network.json` puts the network in the server list. It needs no key.
- **Players can only log in from the proxy's address.** So `game` and `agent` in `network.json` have to be the same address, as the server sees the proxy come from another one otherwise. CoD4x servers do this too.
- zk_libcod lets few players log in at a time from one address. The agent lifts that for the proxy, which has limits of its own.

## IW4x

- `"announce": true` in `network.json` puts the network in the server list. IW4x servers tell each other about themselves, and the proxy takes part in that from its public port.
- Set `sv_lanOnly 1` on the servers behind the proxy, so that they do not. If their own ports can be reached from the internet, they are listed themselves otherwise.
- The game's browser leaves out servers that state more than 18 slots, so that is the most the entry shows. More can play: it only says full once every server is.
- For the 64-bit `iw4x.exe` with revision r5562. Another `iw4x.dll` should do, as long as the program is the same; the agent checks that.
- On Wine, also set `WINEDLLOVERRIDES=powrprof=n,b`. Plutainer does.
- `powrprof.dll` is a Windows library the game only asks for the processor's speed. The agent does nothing without the environment above, so it does no harm in a player's own game.
- Its own bans go by address too.

## Black Ops III

- For Ezz BOIII 3.1.0 and 3.2.2 on Windows or Wine, multiplayer and zombies. Both are the game `boiii` to the proxy. Keep them in separate networks: moving between the two has not been tried.
- Players need the DLC of every map in the network. Their game checks that before they join, but not when they are moved. Shadows of Evil is the only zombies map that comes with the game.
- Start each server with `-noratelimit`. BOIII otherwise turns away the sixth player to join within ten seconds, because they all come from the proxy.
- Players keep the login of the first server they join, and all servers get the same name towards clients, which is what lets them move. It is not the name in the server list.
- Its console keeps commands it does not know to itself, so players type them in the chat: `/server bravo`. Nobody else sees that. Only the proxy's own commands are taken, and `/!` for IW4MAdmin works as usual.
- Clients also want to join a server's lobby, for the list of players on the loading screen. The proxy has them skip that. Lobbies of friends are between their own games, and do not move along.
- `"announce": true` in `network.json` puts the network in the server list. It needs no key. Up to 64 slots have been tried.
- `-master-servers` says where a server announces itself. Give the servers behind the proxy an address that does not exist, or they are listed themselves.

## Servers with their own address

If a server and its address disappear together, as a container on its own network does, the proxy only notices when it has heard nothing for 8 seconds. On an address that stays, it takes about one.
