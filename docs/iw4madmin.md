# Using IW4MAdmin

**IW4MAdmin watches and controls a network's servers through the proxy.** It needs one line in its settings: no RCON passwords, no log files, no access to the servers.

- One card shows every server of the network, with its map and players.
- A player who switches servers moves. That is no new visit, and no second welcome.
- Statistics, map changes and commands work for each server, as usual.
- Bans hold on every server that IW4MAdmin watches, in all networks of the same game.
- It sees players' real addresses, not the proxy's.

**It takes IW4MAdmin 2027.1.2.1 or later.** With an older one, see [without support for Plulocity](#without-support-for-plulocity).

## Setting it up

**The [quickstart](quickstart.md) does this for you.** For an IW4MAdmin or a proxy that you have already:

1. In `network.json`, give the network an address for tools. Take one that IW4MAdmin reaches, and the internet does not:

   ```json
   "tools": "10.77.0.1:28952"
   ```

2. Start the proxy again, and have it show the line for this network. `main` is the name of the network's folder:

   ```bash
   docker compose restart proxy
   docker compose exec proxy control main tools
   ```

3. Put the line into IW4MAdmin's `Plugins/Plulocity/PlulocityPluginSettings.json`:

   ```json
   {
     "Networks": [
       { "Link": "plulocity://10.77.0.1:28952/..." }
     ]
   }
   ```

That is all. IW4MAdmin finds the servers by itself, also those that join the network later. Take them out of IW4MAdmin's own settings if they are in there.

**The line is a secret**, as whoever has it controls the network's servers. It also says how to recognise the proxy, so nobody can pass for it, and the connection is encrypted.

Moderators also get `!moveplayer <player> <server>` and `!sayserver <server> <message>`.

`deploy/demo` has all of this running, with four networks.

## Its game scripts

Commands such as `!god` and `!noclip`, and zombie statistics, need IW4MAdmin's scripts on the servers. IW4MAdmin can hand them over itself, so you copy nothing:

```json
{ "Link": "plulocity://...", "InstallScripts": true }
```

- **It needs an IW4MAdmin newer than 2027.1.2.1**, which at the time of writing is its `develop` image, and a Plulocity newer than 1.0.0. Older ones of either leave everything as it is.
- **They run from a server's next map on.** If nobody is on, the map starts again at once. Updates of IW4MAdmin bring new ones in the same way.
- **It is off unless you turn it on**, as your servers may have a copy already. A server with any of these scripts in its folders, of any version, keeps its own and gets none. The proxy's log names the file that is in the way.
- **Turn it off** and they are removed.
- **If a server does not run with them**, its agent takes them out again after a few tries, and the server goes on without.

It works for every game here, Call of Duty to Black Ops III. Plugins can [bring scripts along](plugins.md#scripts-of-your-own) in the same way.

## Several networks, several proxies

Each network has a line of its own, wherever its proxy is:

```json
{
  "Networks": [
    { "Link": "plulocity://eu.example.com:28952/..." },
    { "Link": "plulocity://us.example.com:28952/..." }
  ]
}
```

They do not depend on each other: if one proxy cannot be reached, the rest goes on. When it is back, IW4MAdmin gets what happened meanwhile, up to 10 minutes of it, and nothing twice. The same goes for a restart of IW4MAdmin. A chat command that is more than a minute old by then is not run any more.

See [servers on other machines](networks.md#servers-on-other-machines) for what distance does, and what to open in a firewall.

## Details of single servers

Name a server as in `network.json`:

```json
"Link": "plulocity://...",
"Servers": {
  "alpha": { "CustomHostname": "My first server" },
  "bravo": { "PerformanceBucketCode": "zombies" }
}
```

`Rules`, `AutoMessages` and `ReservedSlotNumber` work as in IW4MAdmin's own settings.

**Statistics belong to the address that the proxy has for a server.** If you had the servers in IW4MAdmin before, give them the address they had there, and their statistics go on: `"alpha": "10.0.0.1:28960"`. It is only a name. IW4MAdmin never connects to it.

## If it does not work

| IW4MAdmin says | |
|---|---|
| `Whoever answers at ... is not the proxy that the line in the settings is for` | The proxy's key has changed, or `keys` was not brought along to a new machine. Paste the line it shows now |
| `The proxy at ... does not take the line in the settings` | The line is for another network of the same proxy |
| `The proxy at ... does not answer` | Its address cannot be reached: a firewall, or the network has no `tools` |
| `... is not monitored, because another network already has a server at ...` | Both proxies have the same internal address for a server. Give one its outside address in `network.json` |
| `... runs without its Plulocity agent` | People can play there, but IW4MAdmin sees nobody and can kick or ban nobody. After an update of the game, that lasts until there is a new agent |

## Good to know

- **Plugins that use RCON directly** go on working. What they send reaches the server through the proxy.
- **Modern Warfare 3** does not let its console be read, so for `!rcon` its agent asks the server over RCON, inside the machine. Nothing has to be set up for that.
- **CoD4x and IW4x have their own bans**, which also ban the address a player comes from. Behind the proxy that is the proxy's, so one such ban keeps everybody out. Ban with IW4MAdmin instead.
- **`g_log`, `logfile` and `g_logSync` do not matter.** The agent takes the lines from the game itself, not from its file.

## Without support for Plulocity

Any IW4MAdmin can watch the servers as if there were no proxy. Each needs an RCON password, and IW4MAdmin its game log. Reach them over a private network: the proxy's public port ignores RCON. A player who switches then leaves one server and joins another.

- **Black Ops and Black Ops II** only answer admin tools at addresses they are told of. Give IW4MAdmin a fixed address and name it in each server's `PLUTAINER_RCON_WHITELIST`.
- **Do not ban by address** without looking at it. If IW4MAdmin ever shows the proxy's address for a player, such a ban would keep everybody out.

## For other tools

Any program can connect in the same way. [`src/contract/link.proto`](../src/contract/link.proto) describes the messages, and is under the MIT licence, so copy it into whatever you write. In short:

1. Connect to the network's `tools` with TLS. The certificate counts only by its SHA-256, which has to be the first part of the line, in base64url.
2. Send a `Hello` with the second part of the line. The proxy answers with its own.
3. Then the state of every server comes, and everything that happens: joins, leaves, log lines, messages from scripts. Each server numbers its own, so a number missing means that something was lost.
4. To go on after a break, name the last number of each server in the `Hello`. A server you do not name begins with what happens next.
5. Send commands with a number of your own, which the answer has too.

Two things tell of a player. `Person`, in the state of a server, is who they are and how they are doing, as the server knows it. The command `player.settings` asks how their own game is set up, such as `rate`, `snaps` or `com_maxfps`. What that has differs between games, players can make it say what they like, and Black Ops III tells nothing. IW4MAdmin's plugins ask with `server.Connection.GetPlayerSettingsAsync(client, token)`, which works over RCON too where the game has `dumpuser`.

**Never send a command again whose answer was lost.** It may have been carried out.

`tests/integration/support/link.py` is a small one in Python, without any library.
