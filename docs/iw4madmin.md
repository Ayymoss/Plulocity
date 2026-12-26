# IW4MAdmin

Point IW4MAdmin at each server, at a network as a whole, or both. With several networks in one proxy, choose for each. It depends on what your network is to its players.

| | Watch each server | Watch the network |
|---|---|---|
| **Suits** | Separate servers people choose between, or are matched into | One place with several maps or a lobby behind it |
| **Admins see** | Every server with its own map, chat and players | One server with everyone in it |
| **A player switching** | Leaves one server and joins another | Stays put, in the same slot |
| **Map changes, map commands** | Work as usual | Not available: there is no single map |

If you run one of each, give them different `CommandPrefix` settings. Both see the same chat, so otherwise every `!command` runs twice.

Either way, bans apply everywhere that instance watches, and players' real addresses are shown rather than the proxy's.

## Watching each server

Set it up as if there were no proxy. Each server needs an RCON password, and IW4MAdmin needs its game log. Reach them over a private network: the proxy's public port ignores RCON.

**Black Ops and Black Ops II** servers only answer admin tools at addresses they are told of. Give IW4MAdmin a fixed address and name it in each server's `PLUTAINER_RCON_WHITELIST`, as `deploy/test/t5/docker-compose.yml` does.

**CoD4x and IW4x** servers have their own bans, which also ban the address a player comes from. Behind the proxy that is the proxy's, so one such ban keeps everybody out. Ban with IW4MAdmin instead, which goes by the player's id.

IW4MAdmin keeps bans itself and only has the server kick people. Temporary bans are the exception where it sends `tempbanclient`, which the server acts on:

- **Black Ops and IW4x** keep the player's id for a moment, not the address, so nobody else is turned away.
- **CoD4x** does not know that command. IW4MAdmin records the ban, but the player stays until something else removes them. That is the same without the proxy, and has to be changed in IW4MAdmin's CoD4x parser, to `clientkick` for example. Watching the network as a whole is not affected.

For Modern Warfare 3, CoD4x, IW4x and Black Ops III this has only been tried with emulated players: who is on, on which server, and chat. Not bans.

## Watching the network

Add an address to the network's `network.json`:

```json
"adminView": "172.31.0.1:28952"
```

Its password goes in an environment variable of the proxy with the name of the network's folder: `PLULOCITY_ADMIN_PASSWORD_NUKEJACKED` for `networks/nukejacked`. The log is `admin/games_mp.log` in that folder.

Then add one server in IW4MAdmin with that address and password, `ManualLogPath` set to that log, and the parser for your game: `Plutonium T4 MP Parser`, `Plutonium T5 Parser (2025)`, `Plutonium T6 Parser (2024)`, `Plutonium IW5 Parser`, `CoD4x Parser`, `IW4x Parser` or `BOIII Parser`. No RCON or log access to the servers behind the proxy is needed.

- Anyone with the password can kick players and message the whole network. Keep the address private.
- The proxy only appends to the log. Rotate it as you would a game server's, by emptying it in place.
- After IW4MAdmin itself restarts, it can take about two minutes to show who is on. That is the same for servers it watches directly (seen with Black Ops II).
- Score is the player's score on their current server, so it starts again when they move.
- There is no one map or mode, so both say `network`, unless a plugin sets the listing's.
- Only tested with three players so far. With more than 64 on at once, slot numbers go past what a World at War server can have, and IW4MAdmin may not accept that.

## For tools that know Plulocity

A view passes for one ordinary server, but tells more to a tool that asks. Its `status` ends with a line `plulocity: 1`, the version. Then `plulocity` is an RCON command. It answers with one JSON object per line, first the network with how many servers it has, then each server. No line is split over packets:

```json
{"plulocity":1,"name":"NukeJacked","game":"t6mp","port":28958,"servers":1,"can":["move","say","id","where","log"]}
{"server":"hub","map":"mp_nuketown_2020","mode":"tdm","slots":18,"online":true,"open":true,"default":true,"game":"172.16.249.11:28960","players":[0,3],"ids":["735575","1004"]}
{"moves":[{"id":"735575","from":"nuke1","to":"hub","seconds":2,"rescued":false}]}
```

`port` is where players connect, which is not where the view is. There is an `address` too if the network listens on a certain one. `players` are slots, as in `status` and the log. They stay the same when players move. `ids` are the same people, as each server's own log calls them, and `game` is where the proxy reaches the server: with these, a tool that watches the servers themselves can tell what belongs together. `moves` has those of the last minute, if there were any. A server that is not `open` takes nobody new. Ignore what you do not know: later versions may add to this.

| | |
|---|---|
| `plulocity move <slot> <server>`, `plulocity move id:<id> <server>` | Moves a player |
| `plulocity where <id>` | Says which server they are on, and where they came from if they moved within the last minute, and if that was because their server went down. To a tool that watches each server, a move looks like leaving and joining |
| `plulocity say <server> <text>` | Shows a message to those on one server |

Moves and messages answer `{"ok":true}`, or `{"ok":false,"reason":"bravo: server is full"}`. Changing one server's map is not possible this way yet.

### Each server's log

A tool that watches the servers themselves can get their logs from the proxy too, and needs no access to their files. The agents send them. They are on the view's address and port, but over TCP, as HTTP:

```
GET /log/<the server's name in base64>/<key>
Authorization: Basic <base64 of any user name, a colon and the view's password>
```

The key is `next` to begin at the end of the log, and then the `next_key` of the last answer:

```json
{"success":true,"length":30,"data":"  0:15 J;735575;0;Ayymoss\r\n","next_key":"4711"}
```

- It is the server's own log, whole lines at a time, with that server's slots and everything its scripts write. That is not the network's log in `admin/`.
- `success` is false while the server is down or not in the network. Go on asking with the `next_key` it gives.
- `can` of the network has `log` if they are to be had.
- The game has to write its log at once, with `g_logSync` at 1 or more. At 0, its default in some games, lines come late or only when the match ends. IW4MAdmin sets it on servers it learns of from the network.
- Logs hold what people write. Keep the address private, as you would for RCON: the password is sent as it is.

## Example

`deploy/iw4madmin/iw4madmin.yml` runs one instance of each kind.
