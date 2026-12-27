# Using IW4MAdmin

There are three ways, and one IW4MAdmin can use a different one for each network.

| | Its servers, as a group | The network as one server | Its servers, each for itself |
|---|---|---|---|
| **Suits** | Most networks | One place with several maps or a lobby behind it | An IW4MAdmin without support for Plulocity |
| **Admins see** | One card with every server, its map and players | One server with everyone in it | Separate servers |
| **A player switching** | Moves. No new visit, no second welcome | Stays put, in the same slot | Leaves one server and joins another |
| **Statistics** | For each server | For the network | For each server |
| **Map changes, map commands** | Work as usual | Not available: there is no single map | Work as usual |
| **Setting it up** | The view's address and two passwords | One server and a log file | Every server and its log |
| **IW4MAdmin** | With support for Plulocity | Any. With support, it also shows the servers | Any |

**Support for Plulocity in IW4MAdmin is not released yet.** It is being added in [IW4M-Admin#427](https://github.com/RaidMax/IW4M-Admin/pull/427). Until then, use one of the other two.

**Choose one way for each network.** With two at once in one IW4MAdmin, everyone counts twice and every command runs twice.

With all of them, bans hold on every server that IW4MAdmin watches, and it sees players' real addresses rather than the proxy's.

## Its servers, as a group

1. Give the network a view, in its `network.json`. For the [quickstart](quickstart.md)'s network, that is the machine's address towards the containers:

   ```json
   "adminView": "10.77.0.1:28952"
   ```

2. Give the view a password, in the proxy's environment. The name ends with that of the network's folder, here `main`: `PLULOCITY_ADMIN_PASSWORD_MAIN`.
3. Give all game servers the same RCON password. With Plutainer that is `PLUTAINER_RCON_PASSWORD`.
4. Run IW4MAdmin where it reaches the view and the servers, such as in the same Docker network. In its `Plugins/Plulocity/PlulocityPluginSettings.json`:

   ```json
   {
     "Networks": [
       { "Address": "10.77.0.1:28952", "Password": "the view's", "ServerPassword": "the RCON password" }
     ]
   }
   ```

That is all. IW4MAdmin asks the proxy which servers there are, watches each, and gets their logs from the proxy too. Leave them out of IW4MAdmin's own settings. A server that joins the network later is found as well.

**To say more about a server**, name it as in `network.json`:

```json
"Servers": {
  "alpha": { "CustomHostname": "My first server" },
  "bravo": { "PerformanceBucketCode": "zombies" }
}
```

`Rules`, `AutoMessages`, `ReservedSlotNumber`, `Password`, `ManualLogPath` and `GameLogServerUrl` work as in IW4MAdmin's own settings. `Address` is for when IW4MAdmin reaches the server at another address than the proxy does.

Moderators also get `!moveplayer <player> <server>` and `!sayserver <server> <message>`.

`deploy/demo` has all of this running, with four networks.

## The network as one server

Give the network a view with a password, as in steps 1 and 2 above. Then add one server in IW4MAdmin with that address and password, `ManualLogPath` set to `admin/games_mp.log` in the network's folder, and the parser for your game: `Plutonium T4 MP Parser`, `Plutonium T5 Parser (2025)`, `Plutonium T6 Parser (2024)`, `Plutonium IW5 Parser`, `CoD4x Parser`, `IW4x Parser` or `BOIII Parser`. Zombies have [others](co-op.md#for-scripts-and-admin-tools). No RCON or log access to the servers behind the proxy is needed.

- The proxy only appends to the log. Rotate it as you would a game server's, by emptying it in place.
- After IW4MAdmin itself restarts, it can take about two minutes to show who is on. That is the same for servers it watches directly (seen with Black Ops II).
- Score is the player's score on their current server, so it starts again when they move.
- There is no one map or mode, so both say `network`, unless a plugin sets the listing's.
- With more than 64 on at once, slot numbers go past what a World at War server can have, and IW4MAdmin may not accept that. Only tested with three players so far.

## Its servers, each for itself

Set it up as if there were no proxy. Each server needs an RCON password, and IW4MAdmin needs its game log. Reach them over a private network: the proxy's public port ignores RCON.

## What each way needs

**Keep the view's address private.** Anyone with its password can kick players, message the whole network and read the logs, and it is not encrypted.

When IW4MAdmin watches the servers themselves, as a group or not:

- **Black Ops and Black Ops II** only answer admin tools at addresses they are told of. Give IW4MAdmin a fixed address and name it in each server's `PLUTAINER_RCON_WHITELIST`, as `deploy/test/t5/docker-compose.yml` does.
- **CoD4x and IW4x** have their own bans, which also ban the address a player comes from. Behind the proxy that is the proxy's, so one such ban keeps everybody out. Ban with IW4MAdmin instead, which goes by the player's id.
- **Do not ban by address** in IW4MAdmin without looking at it. If it ever shows the proxy's address for a player, such a ban would keep everybody out.

Bans have been tried with a real player on Modern Warfare 3, CoD4x, IW4x and Black Ops III.

## For tools that know Plulocity

A view passes for one ordinary server, but tells more to a tool that asks. Its `status` ends with a line `plulocity: 1`, the version. Then `plulocity` is an RCON command. It answers with one JSON object per line, first the network with how many servers it has, then each server. No line is split over packets:

```json
{"plulocity":1,"name":"NukeJacked","game":"t6mp","port":28958,"servers":1,"can":["move","say","id","where","log","follow"]}
{"server":"hub","map":"mp_nuketown_2020","mode":"tdm","slots":18,"online":true,"open":true,"default":true,"game":"172.16.249.11:28960","proxy":"172.16.249.1","players":[0,3],"ids":["735575","1004"]}
{"moves":[{"id":"735575","from":"nuke1","to":"hub","seconds":2,"rescued":false}]}
```

`port` is where players connect, which is not where the view is. There is an `address` too if the network listens on a certain one. `players` are slots, as in `status` and the log. They stay the same when players move. `ids` are the same people, as each server's own log calls them, and `game` is where the proxy reaches the server: with these, a tool that watches the servers themselves can tell what belongs together. `proxy` is the proxy's own address as that server sees it, which a server may list for players: never ban it. It is missing if the server's agent is older or does not run. `moves` has those of the last minute, if there were any. A server that is not `open` takes nobody new. Ignore what you do not know: later versions may add to this.

| | |
|---|---|
| `plulocity move <slot> <server>`, `plulocity move id:<id> <server>` | Moves a player |
| `plulocity where <id>` | Says which server they are on, and where they came from if they moved within the last minute, and if that was because their server went down. To a tool that watches each server, a move looks like leaving and joining |
| `plulocity say <server> <text>` | Shows a message to those on one server |

Moves and messages answer `{"ok":true}`, or `{"ok":false,"reason":"bravo: server is full"}`. Changing one server's map is not possible this way yet.

### Each server's log

A tool that watches the servers themselves can get their logs from the proxy too, and needs no access to their files. The proxy pushes every line as the game writes it. IW4MAdmin has it within milliseconds. This is on the view's address and port, but over TCP, as one HTTP answer that does not end:

```
GET /log/<the server's name in base64>/<key>
Accept: application/x-ndjson
Authorization: Basic <base64 of any user name, a colon and the view's password>
```

Each line of the answer is one message:

```json
{"type":"log","next_key":"384884652:1402","missed":0,"data":"  0:15 J;735575;0;Ayymoss\n"}
```

- The key is `next` to begin with the next line of the log. After a lost connection, ask with the last `next_key`, and nothing is lost or repeated.
- Lines are kept for a minute. `missed` says how many were too old when you came back.
- An empty line comes every 5 seconds if there is nothing else. Without one for 15 seconds, connect again.
- The answer goes on while the server is down or not in the network, and through its restarts.
- Skip messages of a `type` that you do not know.
- It is the server's own log, with that server's slots and everything its scripts write. That is not the network's log in `admin/`.
- `can` of the network has `follow` if this is to be had.
- Logs hold what people write. Keep the address private, as you would for RCON: the password is sent as it is.

To watch a log by hand:

```bash
curl -N -u ":$PASSWORD" -H "Accept: application/x-ndjson" "http://172.16.0.1:28952/log/$(printf alpha | base64)/next"
```

Without that `Accept`, the same address answers at once with what there is, as IW4MAdmin's own log servers do. Go on asking with the `next_key` of the last answer.

So far, World at War's agents take the lines from the game itself. The others still read the log's file, up to 4 times a second, so there the game has to write it at once: `g_logSync` at 1 or more. IW4MAdmin sets that on servers it learns of from the network.

## Example

`deploy/demo` runs one IW4MAdmin for four networks, each with its servers as a group. `deploy/iw4madmin/iw4madmin.yml` has the other two ways.
