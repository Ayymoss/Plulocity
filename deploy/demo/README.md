# Demo: two networks, two standalone servers, one IW4MAdmin

| Folder in `config/networks` | What | Players connect to | IW4MAdmin connects to |
|---|---|---|---|
| `zombies` | Network: World at War zombies, `factory` and `nacht` | `:30550` | `172.16.238.1:30560` |
| `mw3` | Network: Modern Warfare 3, `dome` and `hardhat` | `:30551` | `172.16.238.1:30561` |
| `waw` | Standalone: World at War multiplayer | `:30552` | `172.16.238.1:30562` |
| `bo3` | Standalone: Black Ops III (Ezz BOIII) | `:30553` | `172.16.238.1:30563` |

IW4MAdmin is at `:1630`. Nothing here is listed publicly.

## Starting it

It uses images that are built on the machine, not published ones. To run it elsewhere, change these in `docker-compose.yml`:

- the proxy's image, `plulocity:test`: build it with `docker build -t plulocity:test .` in the project, or use `ghcr.io/ayymoss/plulocity:latest`
- IW4MAdmin's image, `iw4madmin-plulocity:test`: any that [supports Plulocity](../../docs/iw4madmin.md)
- the folders with the game files, in `/mnt/gamefiles`

Black Ops III has to be in `servers/bo3/runtime` already: see `deploy/test/boiii/install`. The others fetch theirs. Then, with the folder that has `_zm_stats_t4.gsc` from IW4MAdmin's `GameFiles/ZombieStats`:

```bash
./setup FOLDER
```

It makes the folders, the keys and the settings, and starts everything. You can run it again.

## Files

```
docker-compose.yml            every server, the proxy and IW4MAdmin
.env                          the line that tells the servers which proxy is theirs. Made by setup, and a secret
config/                       the proxy's: proxy.json, a folder for each network, plugins for all of them, its key
servers/<name>/               a game server's: configs/, logs/, runtime/
iw4madmin/Configuration/      IW4MAdmin's own settings. "Servers" is empty on purpose
iw4madmin/Plugins/Plulocity/  a line for each of the four networks
```

**A standalone server is a network of one.** Its `network.json` has no `default`, as there is nothing to choose, and no `name`, so it keeps its own.

Logs: `docker logs demo-proxy` for the proxy, `iw4madmin/Log/` for IW4MAdmin, `servers/<name>/logs/console*.log` for a game's console.

## Statistics

IW4MAdmin makes its rankings for each bucket. `factory` and `nacht` are in the bucket `zombies`, and the other servers in the default one. It is set for a server in the plugin's settings, by its name in the network:

```json
"Servers": {
  "factory": { "PerformanceBucketCode": "zombies" },
  "nacht": { "PerformanceBucketCode": "zombies" }
}
```

`_zm_stats_t4.gsc` writes rounds, downs and the like to the game's log. The match history and round statistics made from that need the ZombieStatsPremium plugin. Without it there are kills, deaths, chat and play time.
