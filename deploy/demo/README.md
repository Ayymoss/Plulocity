# Demo: two networks, two standalone servers, one IW4MAdmin

| Folder in `config/networks` | What | Players connect to | View for IW4MAdmin |
|---|---|---|---|
| `zombies` | Network: World at War zombies, `factory` and `nacht` | `:30550` | `172.16.238.1:30560` |
| `mw3` | Network: Modern Warfare 3, `dome` and `hardhat` | `:30551` | `172.16.238.1:30561` |
| `waw` | Standalone: World at War multiplayer | `:30552` | `172.16.238.1:30562` |
| `bo3` | Standalone: Black Ops III (Ezz BOIII) | `:30553` | `172.16.238.1:30563` |

IW4MAdmin is at `:1630`. Nothing here is listed publicly.

## Files

```
docker-compose.yml            every server, the proxy and IW4MAdmin
.env                          the passwords. Made by setup, never in the project
config/                       the proxy's: proxy.json, a folder for each network, plugins for all of them
servers/<name>/               a game server's: configs/, logs/, runtime/
iw4madmin/Configuration/      IW4MAdmin's own settings. "Servers" is empty on purpose
iw4madmin/Plugins/Plulocity/  the addresses and passwords of the four views
```

**A standalone server is a network of one.** Its `network.json` has no `default`, as there is nothing to choose, and no `name`, so it keeps its own.

## Updating the proxy

```bash
docker compose pull proxy     # here, where the image is built rather than published: docker build -t plulocity:test .
docker compose up -d
```

Players stay on. Four of them heard nothing for 0.55 seconds.

## Logs

IW4MAdmin has no access to the servers' files. Each line takes this way:

1. The game writes `servers/<name>/logs/games_mp.log` (`games_zm.log` for zombies).
2. Plulocity's agent inside the game server reads it, and the proxy fetches what is new.
3. The proxy hands it out at the address and port of the network's view, over HTTP, with the view's password.
4. IW4MAdmin asks there for each server's log. The plugin sets that up when it finds the servers.

So a server's log needs no mount, no log server and no path in IW4MAdmin. To read a log from somewhere else, give the server `ManualLogPath` or `GameLogServerUrl` in the plugin's settings.

The views listen on `172.16.238.1`, which only this machine and its containers reach. Logs hold chat and addresses, so keep it that way: use a private network or VPN between machines, as this is not encrypted.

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
