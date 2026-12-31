# Plulocity

**Plulocity turns a group of Call of Duty servers into one connected network.** Players join once and stay connected while the network moves them between servers. To them it looks like a map change. They install nothing.

Minecraft had this moment with BungeeCord and Velocity. Once players could move freely between servers, communities stopped building servers and started building networks: hubs, minigames, parties, ranked queues, worlds that span dozens of machines. Call of Duty servers have never had that layer. Each one is an island: one map, one mode, one set of slots, and leaving it means going back to the server browser.

Plulocity is that layer, with an open plugin API on top.

## What it makes possible

These are not features of the proxy. They are what people can build once a player is no longer tied to one server.

**For players**
- Join a community rather than a server, and always land somewhere with people on it.
- Stay with your friends: queue as a party, move as a party, and land on the same server.
- Gather in a lobby, vote or pick a map, and go there together. For zombies, that means a real pre-game lobby that starts a fresh game for your group.
- Keep playing when a server crashes or is updated.

**For communities and mod makers**
- Game modes larger than one server: tournaments with brackets and spectators, elimination events that funnel many matches into a final, campaigns that carry on from map to map.
- Matchmaking and ranked play on community servers, with whatever rules the community wants.
- Progress that follows the player: points, unlocks, loadouts or quest state, handed from one server's scripts to the next.
- Servers with different modes, settings, [custom maps and mods](networks.md#custom-maps-and-mods), presented as one place. Players get what they lack on the way.

**For hosts**
- Start servers when they are needed and stop them when they are not, instead of paying for empty ones.
- Balance between matches, so nobody ends up as the 17th player alone on an empty server.
- Update or restart anything, the proxy included, without emptying the community.
- Manage bans, chat and permissions for the whole network in one place.

We expect the best uses to be ones we have not thought of. That is the reason for the API.

## The plugin API

The proxy itself stays deliberately small. It moves players, keeps them connected and knows who is where. Everything above that is a plugin, written in C# against a documented API, with no need to understand the game's internals. Plugins can:

- **Decide where people go:** where someone joins, whether a move is allowed, and where players go when their server dies.
- **Move people,** alone or as a group that goes together or not at all, with slots reserved ahead for them.
- **Follow what happens:** joins, leaves, moves, chat, matches starting and ending, servers going up and down.
- **Change the network while it runs:** add, close and remove servers, with players moved off first.
- **Talk to game scripts in both directions.** A plugin and a GSC script can exchange messages about a player or a whole server, which joins outside services, databases and websites to what happens in the match.
- **Add in-game commands and permissions** that work the same on every server, and plug in other sources such as IW4MAdmin.

The same plugin is meant to work across games. The game-specific part is kept separate from the proxy and the API.

## Where it stands

It is an early prototype, but the hard part, moving a live player between servers, works on real game servers with real players.

**On every game** in the [list](../README.md#games), a real player has joined, moved between servers, stayed on through a restart of the proxy, and been moved off a server that crashed. Networks of each have been in the game's public server list.

- A move pauses the player for about 50 milliseconds. The rest is their own loading screen.
- We have run 90 emulated players through one proxy, and moved them between servers in bulk, without losing one or adding a delay we could measure.
- Every change is tested on real game servers with emulated players: crashes, restarts, full servers, and people pretending to be someone else.
- **Less tried:** IW4MAdmin has been used with a real player on World at War and Black Ops II, and messages to game scripts on World at War. On the other games both have only been tried with emulated players.

**What exists and what does not:** the API is there, along with small plugins for moving between servers, quick join and permissions. Lobbies, matchmaking, tournaments and servers on demand are not built yet. The API was designed for them, but each still has to be made and proven.

## How it works

1. A player logs in through the proxy as usual, with the game's own checks.
2. To move them, the agent, a small library inside their server, hands over their connection and what the server knows about them. The agent in the next server takes them in.
3. The proxy sends their game the ordinary "loading new map" message, and passes their traffic to the new server from then on.

The agent calls and hooks functions in the game to do that, so it is tied to exact versions. After an update of a game it may need one too, and says so rather than guess.

## Playing fair

A network should be good for the platforms it runs on, too.

- **The server list.** A network appears as one entry. It shows the real players across all its servers, never bots, and never more slots than there are or than the game's list accepts. The proxy registers it, as a server would, with the owner's own key. In Black Ops multiplayer the default server does, and the agent has it report the whole network rather than itself.
- **Server keys.** Where a game asks for a key, the network has one, for its one entry. The servers behind the proxy are not listed, and can only be reached through it.
- **Logins.** A player logs in once, and only with a genuine login. In Plutonium's games the proxy has one of the servers ask Plutonium about it, as the server itself would. The other servers take over that login.
- **Hosting limits.** How servers behind one entry count towards a platform's limits is for the platform to say. Plutonium has not told us yet. If you host there, its rules come first.
