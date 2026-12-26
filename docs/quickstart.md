# Quickstart

Two World at War servers behind one address, on one Linux machine, with players moving between them. Another game works the same way: see [the end](#another-game).

**You need** Linux with Docker and Docker Compose, and the game's server files. The servers here use [Plutainer](https://github.com/Ayymoss/Plutainer), which brings Plulocity's part for the game servers along.

## 1. Three files

In an empty folder, `docker-compose.yml`. Change the path of the game files, twice:

```yaml
services:
  proxy:
    image: ghcr.io/ayymoss/plulocity:latest
    restart: unless-stopped
    network_mode: host   # so that it sees players' real addresses
    environment:
      PLULOCITY_SECRET: ${PLULOCITY_SECRET:?}
    volumes: ["./config:/config"]

  alpha:
    image: ghcr.io/ayymoss/plutainer:latest
    restart: unless-stopped
    networks: { default: { ipv4_address: 10.77.0.11 } }
    volumes: ["/path/to/T4ServerFiles:/home/plutainer/gamefiles:ro", "./servers/alpha:/home/plutainer/app"]
    environment:
      PLUTAINER_GAME: t4mp
      PLUTAINER_CONFIG_FILE: server.cfg
      PLUTAINER_PORT: "28960"
      PLUTO_SERVER_KEY: not-listed
      PLULOCITY_SECRET: ${PLULOCITY_SECRET:?}
      PLULOCITY_AGENT_PORT: "28970"
      PLULOCITY_SERVER_NUMBER: "1"

  bravo:
    image: ghcr.io/ayymoss/plutainer:latest
    restart: unless-stopped
    networks: { default: { ipv4_address: 10.77.0.12 } }
    volumes: ["/path/to/T4ServerFiles:/home/plutainer/gamefiles:ro", "./servers/bravo:/home/plutainer/app"]
    environment:
      PLUTAINER_GAME: t4mp
      PLUTAINER_CONFIG_FILE: server.cfg
      PLUTAINER_PORT: "28960"
      PLUTO_SERVER_KEY: not-listed
      PLULOCITY_SECRET: ${PLULOCITY_SECRET:?}
      PLULOCITY_AGENT_PORT: "28970"
      PLULOCITY_SERVER_NUMBER: "2"

networks:
  default: { ipam: { config: [{ subnet: 10.77.0.0/24 }] } }
```

`config/networks/main/network.json`:

```json
{
  "name": "My Network",
  "game": "t4mp",
  "listen": "0.0.0.0:28960",
  "default": "alpha",
  "servers": {
    "alpha": { "game": "10.77.0.11:28960", "agent": "10.77.0.11:28970" },
    "bravo": { "game": "10.77.0.12:28960", "agent": "10.77.0.12:28970" }
  }
}
```

And `.env`, with a secret that only the proxy and its servers know:

```bash
echo "PLULOCITY_SECRET=$(openssl rand -hex 32)" > .env
```

## 2. Start

Both images run as user 1000, who has to own the folders:

```bash
mkdir -p servers/alpha servers/bravo
sudo chown -R 1000:1000 config servers
docker compose up -d
docker compose logs -f proxy
```

The first start downloads Plutonium, so give it a few minutes. World at War sometimes crashes while it starts, with or without Plulocity, and is started again after 30 seconds. It is ready when the proxy has said this of both servers:

```
info: main Plulocity.Core.Players.Roster[...] alpha is running mp_castle tdm
info: main Plulocity.Core.Players.Roster[...] bravo is running mp_castle tdm
```

## 3. Play

Open UDP port 28960 to your players, and nothing else. In the game's console:

```
connect <the machine's address>:28960
```

You are on `alpha`. Now, in the console again:

| | |
|---|---|
| `/server list` | The servers, and how many are on each |
| `/server bravo` | Takes you there. It looks like a map change |

To see a rescue, run `docker compose kill bravo` while you are on it: you end up on `alpha`. `docker compose start bravo` brings it back.

## If it does not work

| The proxy's log says | |
|---|---|
| Nothing of a server | The agent did not start. `docker compose logs alpha` should have a line `Plulocity agent ...`. The secret has to be the same everywhere |
| `takes no players, because it has the same PLULOCITY_SERVER_NUMBER` | Give each server its own number |
| `PLULOCITY_SECRET is not set` | `.env` is missing, or in another folder |
| `Permission denied` or `Access to the path ... is denied` | The `chown` above |

`docker compose ps` shows the proxy as healthy while its networks run. With mistakes in `network.json` it is unhealthy, and the log says what is wrong.

If Docker says `Pool overlaps with other one on this address space`, your machine uses `10.77.0.x` already. Pick another range, in both files.

## Next

- **Be in the server list.** This network is not in it yet, so players need its address. What that takes depends on the game: see [Listings](networks.md#listings).
- **Give the servers different maps.** Their settings are in `servers/<name>/configs/server.cfg`. Restart the server after a change.
- **Change the network.** Edit `network.json`, then `docker compose restart proxy`. Players stay on.
- **Update.** `docker compose pull`, then one at a time: `docker compose up -d proxy`, which keeps everyone on, then `docker compose up -d alpha`, whose players are moved to `bravo`, and once it is back `docker compose up -d bravo`. All at once would leave them nowhere to go.
- **More servers, or a second network**, also of another game: [Setting up networks](networks.md).
- **IW4MAdmin**: [Using IW4MAdmin](iw4madmin.md).
- **Your own ideas**: [Writing a plugin](plugins.md).

## Another game

Set `PLUTAINER_GAME`, `PLUTAINER_CONFIG_FILE` and the files' path to what [Plutainer's guide](https://github.com/Ayymoss/Plutainer/blob/main/docs/games.md) says, and set `game` in `network.json` to the same as `PLUTAINER_GAME`. Then add what the game needs:

| Game | Also |
|---|---|
| World at War zombies, Black Ops II, Modern Warfare 3 | Nothing |
| Black Ops zombies | `PLUTAINER_EXTRA_ARGS: "-lan"` |
| Black Ops multiplayer | `-lan` as well, and a `listedServer` with a real key: its players cannot join without one. See [Listings](networks.md#listings) |
| CoD4x | No `PLUTO_SERVER_KEY`. Without a token it is not listed |
| IW4x | `set sv_lanOnly 1` in each server's settings, and no `PLUTO_SERVER_KEY` |
| Black Ops III | `PLUTAINER_EXTRA_ARGS: "-noratelimit -master-servers 127.0.0.1:9"`, and no `PLUTO_SERVER_KEY`. Players type `/server` in the chat, not the console |

[Setting up each game](games.md) has the details.
