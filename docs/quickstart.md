# Quickstart

Two World at War servers behind one address, on one Linux machine, with players moving between them. Another game works the same way: see [the end](#another-game).

**You need** Linux with Docker and Docker Compose, and the game's server files. The servers here use [Plutainer](https://github.com/Ayymoss/Plutainer), which gets Plulocity's part for the game servers from the proxy.

**Nobody may join a server behind the proxy directly.** Players only ever use the proxy's address, and only the proxy may reach the servers' own ports. In the files below that is so, as the servers have no `ports:`. Do not add any. [Why, and what to do for a server that people should join directly](networks.md#nobody-joins-a-server-directly).

## 1. Three files

In an empty folder, `docker-compose.yml`. Change the path of the game files, twice:

```yaml
services:
  proxy:
    image: ghcr.io/ayymoss/plulocity:latest
    restart: unless-stopped
    network_mode: host   # so that it sees players' real addresses
    volumes: ["./config:/config"]

  alpha:
    image: ghcr.io/ayymoss/plutainer:latest
    restart: unless-stopped
    networks: { default: { ipv4_address: 10.77.0.11 } }
    volumes: ["/path/to/T4ServerFiles:/home/plutainer/gamefiles:ro", "./servers/alpha:/home/plutainer/app"]
    environment:
      PLUTAINER_GAME: t4mp
      PLUTAINER_EXTRA_ARGS: "-lan"
      PLUTAINER_CONFIG_FILE: server.cfg
      PLUTAINER_PORT: "28960"
      PLUTO_SERVER_KEY: not-listed
      PLULOCITY_PROXY: ${PLULOCITY_PROXY-}
      PLULOCITY_AGENT_PORT: "28970"

  bravo:
    image: ghcr.io/ayymoss/plutainer:latest
    restart: unless-stopped
    networks: { default: { ipv4_address: 10.77.0.12 } }
    volumes: ["/path/to/T4ServerFiles:/home/plutainer/gamefiles:ro", "./servers/bravo:/home/plutainer/app"]
    environment:
      PLUTAINER_GAME: t4mp
      PLUTAINER_EXTRA_ARGS: "-lan"
      PLUTAINER_CONFIG_FILE: server.cfg
      PLUTAINER_PORT: "28960"
      PLUTO_SERVER_KEY: not-listed
      PLULOCITY_PROXY: ${PLULOCITY_PROXY-}
      PLULOCITY_AGENT_PORT: "28970"

networks:
  default: { ipam: { config: [{ subnet: 10.77.0.0/24 }] } }
```

`-lan` has a Plutonium server leave it to the proxy to [check who players are](networks.md#who-players-are). The server's agent turns away everyone who does not come through the proxy. A server with `PLULOCITY_PROXY` does not run without a working agent: it stops, and its log says why.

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

Both images run as user 1000, who has to own the folders:

```bash
mkdir -p servers/alpha servers/bravo
sudo chown -R 1000:1000 config servers
```

And `.env`, with **the line that tells the servers which proxy is theirs**. The proxy makes it:

```bash
echo "PLULOCITY_PROXY=$(docker compose run --rm proxy agents)" > .env
```

It is a secret, as whoever has it can take a server over. There is nothing else to set up for the encryption between the proxy and its servers, and nothing that runs out.

## 2. Start

```bash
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

You are on `alpha`. Now, in the chat or the console:

| | |
|---|---|
| `/server list` | The servers, and how many are on each |
| `/server bravo` | Takes you there. It looks like a map change |

To see a rescue, run `docker compose kill bravo` while you are on it: you end up on `alpha`. `docker compose start bravo` brings it back.

## 4. Get into the server list

So far the network is not in the game's server list, and nothing needs a key: `not-listed` above is just any text. The proxy puts the network in the list itself, as one entry with the players and slots of all its servers. **Give the key to the proxy.** The servers behind it never get one.

Get a key from <https://platform.plutonium.pw/serverkeys> and add it to `.env`:

```
MAIN_KEY=your key
```

Pass it to the proxy in `docker-compose.yml`. The name ends with that of the network's folder, `main`, in capitals:

```yaml
    environment:
      PLULOCITY_LISTING_KEY_MAIN: ${MAIN_KEY:?}
```

Turn it on in `network.json`, after `"listen"`:

```json
"announce": true,
```

And start the proxy again:

```bash
docker compose up -d --force-recreate proxy
```

Within half a minute its log says `the network is in the game's server list`, or why it is not. The name in the list is the one you gave the key on Plutonium's site.

The list takes the address from where the proxy calls. If the machine has several public ones, that has to be the one players can join.

Each network needs a key of its own. For games that are not on Plutonium, see [below](#keys-for-other-games).

## If it does not work

| The proxy's log says | |
|---|---|
| Nothing of a server | The agent did not start. `docker compose logs alpha` should have a line `Plulocity agent ...`, and the proxy's log `gave alpha its agent` |
| `alpha is there but does not know this proxy` | `PLULOCITY_PROXY` in `.env` is not this proxy's line: `docker compose run --rm proxy agents` shows it. Then `docker compose up -d` |
| `the network is not in the game's server list` | What follows says why: no key, one that is not accepted, or no server that is up |
| `nobody new can join, because the default server ... does not answer` | Black Ops multiplayer only. What follows says why. Normal while it starts or loads a map |
| `nobody new can join on alpha: its agent is older ...` | `docker compose up -d --force-recreate alpha` gives it the current one |
| `nobody new can join: no server's agent can ask this Plutonium ...` | Plutonium was updated, and the agents do not know that version. [Update the proxy](#next) and restart the servers. Those who are on play on |
| `alpha runs, but nothing that it sends ... gets here` | Restart that server. Plutonium's are now and then like that from their start on, and nobody can join then. If it stays so, a firewall may be in the way |
| `... was not let in: ...` | One player's login, and why. They are [told too](networks.md#who-players-are) |
| `Permission denied` or `Access to the path ... is denied` | The `chown` above |

`docker compose ps` shows the proxy as healthy while its networks run. With mistakes in `network.json` it is unhealthy, and the log says what is wrong.

If Docker says `Pool overlaps with other one on this address space`, your machine uses `10.77.0.x` already. Pick another range, in both files.

## Next

- **Give the servers different maps.** Their settings are in `servers/<name>/configs/server.cfg`. Restart the server after a change.
- **Change the network.** Edit `network.json`, then `docker compose restart proxy`. Players stay on.
- **Update.** `docker compose pull`, then one at a time: `docker compose up -d proxy`, which keeps everyone on, then `docker compose up -d alpha`, whose players are moved to `bravo`, and once it is back `docker compose up -d bravo`. All at once would leave them nowhere to go.
- **Back up `config`.** `config/keys/proxy.pem` is what your servers and tools know the proxy by. Without it, every one of them needs a new line.
- **More servers, or a second network**, also of another game: [Setting up networks](networks.md).
- **IW4MAdmin**: [Using IW4MAdmin](iw4madmin.md).
- **Your own ideas**: [Writing a plugin](plugins.md).

## Another game

Set `PLUTAINER_GAME`, `PLUTAINER_CONFIG_FILE` and the files' path to what [Plutainer's guide](https://github.com/Ayymoss/Plutainer/blob/main/docs/games.md) says, and set `game` in `network.json` to the same as `PLUTAINER_GAME`. Then add what the game needs:

| Game | Also |
|---|---|
| World at War zombies, Black Ops zombies, Black Ops II, Modern Warfare 3 | `PLUTAINER_EXTRA_ARGS: "-lan"`, as above |
| Black Ops multiplayer | [Something else for one server](#black-ops-multiplayer) |
| CoD4x | No `PLUTO_SERVER_KEY`. Without a token it is not listed |
| IW4x | `set sv_lanOnly 1` in each server's settings, and no `PLUTO_SERVER_KEY` |
| Call of Duty, United Offensive, Call of Duty 2, CoD2x | `PLUTAINER_DEDICATED: "1"`, and no `PLUTO_SERVER_KEY`. See [their notes](games.md#call-of-duty-united-offensive-call-of-duty-2) |
| Black Ops III | `PLUTAINER_EXTRA_ARGS: "-noratelimit -master-servers 127.0.0.1:9"`, and no `PLUTO_SERVER_KEY`. `/server` only works in the chat |

### Keys for other games

All of them take `"announce": true`, as in step 4.

| Game | `PLULOCITY_LISTING_KEY_...` |
|---|---|
| Plutonium games | A server key, as in step 4 |
| CoD4x | A token from <http://cod4master.cod4x.ovh> |
| IW4x, Black Ops III, Call of Duty, United Offensive, Call of Duty 2, CoD2x | Not needed |

### Black Ops multiplayer

Players' games first contact a server that is logged in to the game's online service. That has to be a real server, so here **the default server has the key instead of the proxy**, and puts the whole network into the list. People play on it like on any other.

| | Default server | The others |
|---|---|---|
| `PLUTO_SERVER_KEY` | The real key | Any text |
| `PLUTAINER_EXTRA_ARGS` | Leave out | `"-lan"` |
| `PLUTAINER_PORT` | The same number as in `listen` | Any |
| Slots | `set com_maxclients "18"` in its settings. The online service refuses it with 24, the usual number, and then nobody can join | Any |

**Open the network's port to the internet**, over UDP. The game finds the network only through the server browser or by its public address. With a LAN address it says "Couldn't connect to server".

If the port number of `listen` and that of the default server differ, nobody can join, and the game does not say why. The proxy warns of it in its log when it starts, unless a port mapping hides the server's real one.

Neither `announce` nor `PLULOCITY_LISTING_KEY_...` is needed. While the default server is down, those who play stay on, but nobody new can join.
