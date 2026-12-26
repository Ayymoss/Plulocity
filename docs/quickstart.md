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

## 4. Get into the server list

So far the network is not in the game's server list, and needs no key: `not-listed` above is just any text. To be listed, World at War and the other Plutonium games need **a real key, on one more server that nobody plays on**, the listed server. It tells Plutonium about the network, and the proxy tells it what to say. The key never goes to the proxy, nor to `alpha` and `bravo`.

Get a key from <https://platform.plutonium.pw/serverkeys> and add it to `.env`:

```
PLUTO_SERVER_KEY=your key
```

Add the server to `docker-compose.yml`, under `services`:

```yaml
  listed:
    image: ghcr.io/ayymoss/plutainer:latest
    restart: unless-stopped
    networks: { default: { ipv4_address: 10.77.0.10 } }
    volumes: ["/path/to/T4ServerFiles:/home/plutainer/gamefiles:ro", "./servers/listed:/home/plutainer/app"]
    environment:
      PLUTAINER_GAME: t4mp
      PLUTAINER_CONFIG_FILE: server.cfg
      PLUTAINER_PORT: "28960"   # the same as in "listen"
      PLUTO_SERVER_KEY: ${PLUTO_SERVER_KEY:?}
      PLULOCITY_SECRET: ${PLULOCITY_SECRET:?}
      PLULOCITY_AGENT_PORT: "28970"
      PLULOCITY_LISTING: "1"    # report the network rather than itself
```

Name it in `network.json`, after `"listen"`:

```json
"listedServer": { "game": "10.77.0.10:28960", "agent": "10.77.0.10:28970" },
```

And start it:

```bash
sudo install -d -o 1000 -g 1000 servers/listed
docker compose up -d listed
docker compose restart proxy
```

The list shows the listed server's own name. So once it has started, see to it that `servers/listed/configs/server.cfg` has a line `set sv_hostname "My Network"`, and only one, then `docker compose restart listed`.

Within a minute or so, its log says `listing for the whole network`, and the proxy's no longer warns about the listing.

**It opens no port.** It only calls out, and Plutonium then lists your machine's address with the port it states. What answers there is the proxy, so the two port numbers have to be the same. If the machine has several public addresses, the one it calls out from has to be the one players can join.

Each network needs a key of its own. For games that are not on Plutonium, see [below](#keys-for-other-games).

## If it does not work

| The proxy's log says | |
|---|---|
| Nothing of a server | The agent did not start. `docker compose logs alpha` should have a line `Plulocity agent ...`. The secret has to be the same everywhere |
| `takes no players, because it has the same PLULOCITY_SERVER_NUMBER` | Give each server its own number |
| `the listing is not being updated: listing is not enabled on this server` | `PLULOCITY_LISTING: "1"` is missing on the listed server |
| `PLULOCITY_SECRET is not set` | `.env` is missing, or in another folder |
| `Permission denied` or `Access to the path ... is denied` | The `chown` above |

`docker compose ps` shows the proxy as healthy while its networks run. With mistakes in `network.json` it is unhealthy, and the log says what is wrong.

If Docker says `Pool overlaps with other one on this address space`, your machine uses `10.77.0.x` already. Pick another range, in both files.

## Next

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
| Black Ops multiplayer | `-lan` as well, but not on the listed server. Step 4 is not optional: its players cannot join without a listed server |
| CoD4x | No `PLUTO_SERVER_KEY`. Without a token it is not listed |
| IW4x | `set sv_lanOnly 1` in each server's settings, and no `PLUTO_SERVER_KEY` |
| Black Ops III | `PLUTAINER_EXTRA_ARGS: "-noratelimit -master-servers 127.0.0.1:9"`, and no `PLUTO_SERVER_KEY`. Players type `/server` in the chat, not the console |

### Keys for other games

| Game | What it takes to be listed |
|---|---|
| Plutonium games | A key on a listed server, as in step 4 |
| CoD4x | A token from <http://cod4master.cod4x.ovh>, as `PLUTAINER_COD4X_AUTH_TOKEN` on a server like the one in step 4, but without the three `PLULOCITY_` lines and without `listedServer` in `network.json`. The proxy cannot tell it what to say, so give it the slots of all servers together, at most 64: `PLUTAINER_EXTRA_ARGS: "+set sv_maxclients 64"` |
| IW4x, Black Ops III | No key and no such server. `"announce": true` in `network.json`, and the proxy does it |

[Setting up each game](games.md) has the details, and [Listings](networks.md#listings) how lists work.
