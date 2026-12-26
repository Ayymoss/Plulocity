# Zombies and co-op

What is different from multiplayer when moving players between co-op servers. Found with World at War (`t4sp`) and Black Ops (`t5sp`) zombies on dedicated Plutonium servers, and the same in both unless it says otherwise. Those names go in `game` in `network.json`. The last part is for people who work on Plulocity.

## For players and hosts

| | |
|---|---|
| **Four slots** | Set by the engine. Moving to a full server is refused and the player stays where they are. A slot is free again as soon as its player has moved on |
| **Arriving in a game under way** | You spectate until the round ends, then spawn. That is the game's own rule. Emulated players have only been seen spectating |
| **Points, weapons, perks** | Do not come along. Each game starts you at 500 points |
| **Leaving** | If nobody left behind is alive, only spectators or players who are down, the game ends for them. They stay connected and a new game starts about 20 seconds later |
| **Going back** | An emptied server also resets after about 20 seconds. Return sooner and you see the end of the old game first. Arriving in the very moment it resets works too: the agent holds the new game back until the proxy has announced it |
| **Pausing** | Never happens on a dedicated server: the engine pauses only if every player is on the server's own machine |
| **A server dies** | Its players are moved like anywhere else, but into whatever game the other server is running |

So with friends, move together (`MoveGroupAsync`), and prefer servers between games. Whether to hold people back until a round or game ends is for a plugin to decide: `MatchEnded` and `IsMatchOver` work here, and the first is when the game over screen appears. Rounds are not reported; a game script can send them with `plulocity_send`.

**Black Ops** clients connect directly, unlike in multiplayer: zombies servers open no session with the online service, so there is no need for a `listedServer`. A listed server is only needed to be in the server list. The servers people play on run with `-lan`. `deploy/test/t5zm` is an example.

`sp_minplayers` makes a server wait for that many players before it starts. With more than 1, someone who moves there alone waits.

QuickJoin keeps two slots free on each server by default. That is half of a co-op server, so set `KeepFree` to suit.

## For scripts and admin tools

- A player's name is `self.playername`. `self.name`, as in multiplayer, did not work in World at War.
- Scripts for World at War zombies go in `raw/scripts/sp`, for Black Ops in `scripts/sp`.
- IW4MAdmin's parsers are `Plutonium T4 CO-OP/Zombies Parser` and `Plutonium T5 Parser (2025)`.
- There is no team chat.

## For the agent and adapter

The engine is the multiplayer one, built separately: same functions and structures, other addresses and offsets. What behaves differently:

- **`loadingnewmap`** works as in multiplayer: map, then game type (`zom`). The client starts loading at once and accepts it only from the address it is connected to.
- **Stats must come along.** The server drops a player without them (`EXE_NEEDSTATS`), where World at War multiplayer asks for them.
- **Large messages are confirmed piece by piece** and sent again until they are. The client cannot confirm while the proxy holds its packets, so the agent hands the player over anyway and counts the message as lost.
- **Extra flags in sequence numbers.** The top three bits of a message number mean fragment, confirm this, and confirmation. The top four bits of the client's last command number say how far it has loaded, which the server passes on to the others as `newClientState`.
- **Messages are compressed but not scrambled**, and start with a byte saying how.
- **`EXE_ERR_CANNOTJOININPROGRESS`** is in the engine, but Plutonium takes that check out.

Only World at War:

- **Addresses have a handle** in their last field. `0x68` is plain UDP; anything else goes through the console-style lobby service and never arrives.
- **`getinfo` is not answered**, only `getstatus`. Black Ops has it the other way round.

Only Black Ops:

- **Script ids have 16 bits**, where multiplayer has 32.
- **The game log's player id is a field of its own**, which a login fills in and a move has to as well. Otherwise everyone is `0` in the log and IW4MAdmin cannot follow them.
- **`dwcr` is not checked for an unknown player**, and by the look of the code crashes the server. The adapter lets it through only for a player the proxy knows, like stats and voice.
