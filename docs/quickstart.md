# Quickstart

Two game servers behind one address, and [IW4MAdmin](https://github.com/RaidMax/IW4M-Admin) watching both, on one Linux machine.

**You need** Docker with Compose, about 4 GB of free memory, and the game's files. Everything else is downloaded.

## 1. Set it up

```bash
mkdir my-network && cd my-network
curl -fsSL https://github.com/Ayymoss/Plulocity/archive/refs/heads/main.tar.gz | tar xz --strip-components=3 Plulocity-main/deploy/quickstart
nano settings.env   # the game, and where its files are
./setup
```

The first start downloads the game's client, so give it a few minutes. It is ready when `docker compose logs -f proxy` has said this of both servers:

```
info: main Plulocity.Core.Players.Roster[...] alpha is running zm_transit zclassic
info: main Plulocity.Core.Players.Roster[...] bravo is running zm_transit zclassic
```

`setup` takes World at War, Black Ops zombies, Black Ops II, Modern Warfare 3, CoD4x, Call of Duty, United Offensive and Call of Duty 2. For the rest, see [Another game](#another-game).

## 2. Play

Open the game's console and `connect <the machine's address>:28960`. You are on `alpha`. In the chat:

| | |
|---|---|
| `/server list` | The servers, and how many are on each |
| `/server bravo` | Takes you there. It looks like a map change |
| `!owner` | Makes you the owner of IW4MAdmin. Do this first, as it goes to whoever asks first |
| `!requesttoken` | Shows a token to log in with at IW4MAdmin's website, `http://<the machine's address>:1624` |
| `!god` | You cannot be hurt, until you type it again. This and more like it needs [an IW4MAdmin newer than 2027.1.2.1](iw4madmin.md#its-game-scripts) |

To see a rescue, run `docker compose kill alpha` while you are on it: you end up on `bravo`. `docker compose start alpha` brings it back.

## 3. Let others in

- **Open UDP port 28960** in your firewall and router, and no other port of the servers. Everybody joins through the proxy, [never a server directly](networks.md#nobody-joins-a-server-directly).
- **Get into the server list:** in `settings.env`, set `LISTED=yes` and a `LISTING_KEY` if your game needs one, and run `./setup` again. The proxy's log then says `the network is in the game's server list`, or why it is not. On Plutonium, the name in the list is the one you gave the key.

## What is where

| | |
|---|---|
| `servers/<name>/configs/` | A game server's settings, such as its maps. Restart it after a change: `docker compose restart alpha` |
| `config/networks/main/network.json` | The network: its servers, the default one, and [much more](networks.md). After a change: `docker compose restart proxy`. Players stay on |
| `iw4madmin/Configuration/` | [IW4MAdmin's settings](https://github.com/RaidMax/IW4M-Admin/wiki/Configuration). The servers are not in there, as it [gets them from the proxy](iw4madmin.md) |
| `docker-compose.yml` | The containers. To add a server, copy one with an address of its own, and add it to `network.json` |

**Back up `config`.** `config/keys/proxy.pem` is what your servers and IW4MAdmin know the proxy by. `.env` and the plugin's settings in `iw4madmin/Plugins/Plulocity` have secrets: whoever has them can take your servers over.

**Update** with `docker compose pull`, then one at a time: `docker compose up -d proxy`, which keeps everyone on, then `up -d alpha`, whose players go to `bravo`, and when it is back, `up -d bravo` and `up -d iw4madmin`.

## If it does not work

| | |
|---|---|
| The log says nothing of a server | `docker compose logs alpha` says what it is doing. World at War crashes on some starts, with or without Plulocity, and is started again |
| `alpha is there but does not know this proxy` | The proxy has a new key. Run `./setup` again |
| `the network is not in the game's server list` | What follows says why: no key, one that is not accepted, or no server that is up |
| `alpha runs, but nothing that it sends ... gets here` | Restart that server. If it stays so, a firewall may be in the way |
| `nobody new can join: no server's agent can ask this Plutonium ...` | Plutonium was updated, and the agents do not know that version. Update the proxy |
| `... was not let in: ...` | One player's login, and why. They are [told too](networks.md#who-players-are) |
| IW4MAdmin's website shows no servers | A firewall on the machine keeps containers from it. With ufw: `sudo ufw allow from 10.77.0.0/24 to any port 28952 proto tcp` |
| `Pool overlaps with other one on this address space` | Your machine uses `10.77.0.x` already. Pick another range in `docker-compose.yml`, `setup` and `network.json` |

`docker compose ps` shows the proxy as healthy while its networks run. With a mistake in `network.json` it is unhealthy, and the log says what is wrong.

## Another game

`setup` knows most games. For the others, or a compose file of your own, set `PLUTAINER_GAME` and `PLUTAINER_CONFIG_FILE` as [Plutainer's guide](https://github.com/Ayymoss/Plutainer/blob/main/docs/games.md) says, and `game` in `network.json` to the same as `PLUTAINER_GAME`. The servers get the proxy's line as `PLULOCITY_PROXY`, which `docker compose run --rm proxy agents` shows. Then add what the game needs:

| Game | Also |
|---|---|
| World at War zombies, Black Ops zombies, Black Ops II, Modern Warfare 3 | `PLUTAINER_EXTRA_ARGS: "-lan"`, as above |
| Black Ops multiplayer | [Something else for one server](#black-ops-multiplayer) |
| CoD4x | No `PLUTO_SERVER_KEY`. Without a token it is not listed |
| IW4x | `set sv_lanOnly 1` in each server's settings, and no `PLUTO_SERVER_KEY` |
| Call of Duty, United Offensive, Call of Duty 2, CoD2x | `PLUTAINER_DEDICATED: "1"`, and no `PLUTO_SERVER_KEY`. See [their notes](games.md#call-of-duty-united-offensive-call-of-duty-2) |
| Black Ops III | `PLUTAINER_EXTRA_ARGS: "-noratelimit -master-servers 127.0.0.1:9"`, and no `PLUTO_SERVER_KEY`. `/server` only works in the chat |

### Keys for other games

`setup` puts the key where it belongs. In files of your own: `"announce": true` in `network.json`, and the key in the proxy's variable `PLULOCITY_LISTING_KEY_MAIN`, which ends with the name of the network's folder in capitals. Each network needs a key of its own.

| Game | Key |
|---|---|
| Plutonium games | A server key from <https://platform.plutonium.pw/serverkeys> |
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
