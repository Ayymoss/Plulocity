# Servers that start when they are needed

The `Scaler` plugin runs as many copies of a server as there is need for, and stops them again. Use it

- **for more room**: another server starts when the public ones fill up, and
- **for other plugins**: [`Duel`](networks.md#plugins) asks for a server for two players, and gives it back after their match.

[IW4MAdmin](iw4madmin.md) shows each copy as it comes and goes, without a restart. It needs Docker, [Plutainer](https://github.com/Ayymoss/Plutainer) servers, and a compose file such as that of the [quickstart](quickstart.md), which the examples here go on from.

## The template

**A template is an ordinary Plutainer server in your compose file** that never runs itself. Its settings, configs, scripts and mods are what each copy gets. So there is nothing new to learn: make a server the way you want it, and add a label.

1. Copy the folder of a server that works, and change what should be different. For duels, that is two slots and your rules:

   ```sh
   sudo cp -a servers/alpha servers/duel
   sudo nano servers/duel/configs/server.cfg     # such as: set sv_maxclients "2"
   ```

2. Add it to `docker-compose.yml`, with the starter:

   ```yaml
     duel:
       <<: *server
       profiles: [template]                                            # so that it does not start with the others
       labels: { plulocity.template: duel, plulocity.copies: "4" }     # its name, and how many there can be
       networks: { default: { ipv4_address: 10.77.0.50 } }
       environment: *settings
       volumes: ["${GAME_FILES}:/home/plutainer/gamefiles:ro", "./servers/duel:/home/plutainer/app"]

     starter:
       image: ghcr.io/ayymoss/plulocity:latest
       command: [starter, /starter/starter.sock]
       restart: unless-stopped
       user: "0:0"
       network_mode: none
       healthcheck: { disable: true }
       volumes:
         - /var/run/docker.sock:/var/run/docker.sock
         - ./servers:/servers      # the folder above the template's
         - ./starter:/starter
   ```

   Give the proxy the last folder as well: `volumes: ["./config:/config", "./starter:/starter"]`.

3. Say what it is for, in `config/networks/main/plugins/Scaler.json`:

   ```json
   { "templates": { "duel": {} } }
   ```

   For duels, also turn on `Duel.json` there: `{ "template": "duel" }`.

4. Start it all. The second command makes the template's container without starting it:

   ```sh
   docker compose up -d
   docker compose create duel
   ```

`docker compose logs starter` shows what it starts. `/scaler start duel` in the game starts a copy to try, for those with the permission `scaler.use`.

### What a copy is

| | |
|---|---|
| **Name** | `duel-1`, `duel-2` and so on |
| **Address** | That many after the template's: `10.77.0.51`, `10.77.0.52`. Keep those free. Numbers are used again, so IW4MAdmin knows each as the same server |
| **Folder** | `servers/duel-1`, beside the template's |
| **Ports** | None are published. Players come through the proxy |

**Before each start, a copy gets what is in the template's folder.** So change the template, and every copy that starts from then on has it. What you change in a copy is lost.

- **`configs`, `scripts`, `mods` and `usermaps`** become exactly as in the template.
- **`runtime`** only gets what is missing or newer in the template. So a copy keeps its own updates of the game, and downloads them once.
- **`logs`** are its own.
- **After a change in `docker-compose.yml`**, run `docker compose create duel` again.

A first start takes as long as copying the folder does. In our test with World at War, a copy was up 9 seconds after it was asked for. People play on where they are until then.

## Settings

In `Scaler.json`, for each template by its name:

| | If left out | |
|---|---|---|
| `public` | `false` | `true` if anybody may play there, as on any other server. Otherwise they are closed, and for plugins that ask |
| `ready` | 0 | For those that are not public: how many to have running before anybody asks. With 1, a duel begins at once, for the price of a server that mostly stands empty |
| `freeSlots` | 4 | For public ones: with fewer free slots than this on all of them, another starts |
| `with` | | For public ones: your permanent servers that count as well |
| `idleMinutes` | 10 | How long one may stand empty that is not needed |

And for all: `startMinutes`, 10, after which one that does not come up is given up, and `socket`, `/starter/starter.sock`.

**For more room when it fills up**, with `alpha` and `bravo` always there:

```json
{ "templates": { "tdm": { "public": true, "freeSlots": 6, "with": ["alpha", "bravo"] } } }
```

`QuickJoin` goes well with this, as it sends newcomers to the busiest server first. Otherwise they start on the default server as long as it has room.

- A server with somebody on it is never stopped.
- Use a template in one network only.

## Is this safe?

**The starter has Docker's socket, which is as good as being root on the machine.** So it is a container of its own, without any network, and not part of the proxy. All that it can be asked is to start or stop copy number so-and-so of a template. It takes no commands, images, folders or settings. Whoever broke into the proxy could start and stop your copies, and nothing else.

It only knows templates of its own compose file, leaves folders alone that it did not make, and does not follow links that a game may have left in a copy's folder.

## Good to know

- **To get rid of all copies**, such as before `docker compose down`: `docker rm -f $(docker ps -aq --filter label=plulocity.copy-of)`. Their folders can be deleted as well.
- **Players stay on when the proxy or the starter restarts**, and the copies go on running.
- **If a copy does not start**, the proxy's log says why. It is tried again after a minute.
- **Each copy takes memory** like any server, and starting one takes the processor for some seconds.
- The starter needs the template's app folder to be a folder of the machine, not a Docker volume, and both `PLUTAINER_PORT` and `PLULOCITY_AGENT_PORT` to be set.

**For your own plugin:** `Network.CallAsync("scaler.start", ...)` with `{"template":"duel"}` answers `{"name":"duel-1"}`, or `{"problem":"..."}`. The server is yours, may still be starting, and is closed until you set `IsOpen`. Return it with `scaler.stop` and `{"name":"duel-1"}`. `scaler.list` has them all. `plugins/Duel` is an example.
