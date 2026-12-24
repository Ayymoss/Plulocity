# Plulocity

A proxy for Call of Duty servers, in the spirit of Velocity for Minecraft. Players join one address, and can be moved between the servers behind it without disconnecting. To them it looks like a normal map change. They need no mod and no extra download.

It is an early, working prototype. It has only been run on test servers so far.

## What it is for

- **One front for many servers.** Players join a community, not one of its twenty servers. `/server` takes them to another.
- **No lost players.** If a server crashes, its players are moved to another and play on. Servers and the proxy can be updated while people are playing.
- **Lobbies.** For example, a zombies lobby where a group picks a map and is sent to a server running it together.
- **Matchmaking and balancing.** Fill servers sensibly, and even them out between matches instead of leaving someone alone on an empty one.
- **Servers on demand.** Start a server when it is needed, rather than leaving many running idle.

The proxy itself stays small: it moves players, keeps them connected and knows who is where. Lobbies, matchmaking and the rest are for plugins, written in C#. The API for them exists; most of those plugins do not yet.

## Where it stands

| Game | State |
|---|---|
| World at War multiplayer | Working, with real players: moving, crash rescue, updates without dropping anyone, plugins, IW4MAdmin |
| Black Ops multiplayer | Working in a first test with a real player: joining and moving. Listing and admin tools are still to do |
| World at War zombies | Working with emulated players. No real player has tried it yet |
| Black Ops zombies, Black Ops II, Modern Warfare 3 | Planned. Not started, and we do not know yet what is possible |

CoD4x, IW4x and BOIII are also on the list for later.

## How it works

1. A player logs in to a game server through the proxy as usual, with Plutonium's own checks.
2. To move them, a small plugin in their server hands over their connection and what the server knows about them, and the same plugin in the next server takes them in.
3. The proxy sends their game the ordinary "loading new map" message, and passes their traffic to the new server from then on.

The server plugin uses Plutonium's plugin SDK. The SDK does not cover handing a connection over, so it also calls and hooks functions in the game, and a few of Plutonium's. It is tied to exact versions, and does nothing if it does not recognise the game.

## What touches Plutonium's rules

We would rather raise these now than have you find them.

- **The server list.** A network appears as one entry. That entry shows the real players across all its servers, never bots or emulated ones, and never more slots than the game's list accepts. To do that, the plugin changes what the listed server reports, because by itself it would only report its own players.
- **Server keys.** Only the listed server has a real key. In our tests the servers behind it use a placeholder key, are not listed, and cannot be reached except through the proxy.
- **Hosting limits.** We do not know how servers behind one entry should count towards them.
- **Logins.** A player logs in once, to the first server. The others take over that login from it.

If any of this should work differently, we would like to build it your way.
