# Demo: two networks, two standalone servers, one IW4MAdmin

| Folder in `config/networks` | What | Players connect to | IW4MAdmin connects to |
|---|---|---|---|
| `zombies` | Network: World at War zombies, `factory` and `nacht` | `:30550` | `172.16.238.1:30560` |
| `mw3` | Network: Modern Warfare 3, `dome` and `hardhat` | `:30551` | `172.16.238.1:30561` |
| `waw` | Standalone: World at War multiplayer | `:30552` | `172.16.238.1:30562` |
| `bo3` | Standalone: Black Ops III (Ezz BOIII) | `:30553` | `172.16.238.1:30563` |

IW4MAdmin is at `:1630`. Nothing here is listed publicly.

## Files

```
docker-compose.yml            every server, the proxy and IW4MAdmin
.env                          the line that tells the servers which proxy is theirs. Made by setup, never in the project
config/                       the proxy's: proxy.json, a folder for each network, plugins for all of them, its key
servers/<name>/               a game server's: configs/, logs/, runtime/
iw4madmin/Configuration/      IW4MAdmin's own settings. "Servers" is empty on purpose
iw4madmin/Plugins/Plulocity/  a line for each of the four networks
```

**A standalone server is a network of one.** Its `network.json` has no `default`, as there is nothing to choose, and no `name`, so it keeps its own.

## Updating the proxy

```bash
docker compose pull proxy     # here, where the image is built rather than published: docker build -t plulocity:test .
docker compose up -d
```

Players stay on. Four of them heard nothing for 0.55 seconds.

## IW4MAdmin

It has no access to the servers: no RCON password, no mount, no log server. Everything goes through the proxy:

1. Plulocity's agent inside each game server tells the proxy who comes and goes and what the game logs, over an encrypted connection that stays open.
2. IW4MAdmin has one such connection for each network, and its commands go the other way.

After a break, each goes on where it was.

Other logs: `docker logs demo-proxy` for the proxy, `iw4madmin/Log/` for IW4MAdmin, `servers/<name>/logs/console*.log` for a game's console.

## Statistics

Statistics belong to the server they were made on. Rankings are made for each bucket:

| Bucket | Servers |
|---|---|
| `zombies` | `factory` and `nacht` |
| `default` | Those that name none: `dome`, `hardhat`, `waw` and `bo3` |

It is set for a server in the plugin's settings, by its name in the network:

```json
"Servers": {
  "factory": { "PerformanceBucketCode": "zombies" },
  "nacht": { "PerformanceBucketCode": "zombies" }
}
```

`_zm_stats_t4.gsc` on the zombies servers comes from IW4MAdmin's `GameFiles/ZombieStats`. It writes rounds, downs and the like to the game's log. The match history and round statistics made from that need the ZombieStatsPremium plugin. Without it there are kills, deaths, chat and play time.

Someone is ranked after 3 hours of play in a bucket (`TopPlayersMinPlayTime` in `StatsPluginSettings.json`). A profile shows each bucket by itself, and also everything together.
