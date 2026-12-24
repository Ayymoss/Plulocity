# Zombies and co-op

What is different from multiplayer when moving players between co-op servers. Found with World at War zombies (`t4sp`) on dedicated Plutonium servers; Black Ops zombies will need the same questions answered. Set `"game": "t4sp"` in `proxy.json`.

## For players and hosts

| | |
|---|---|
| **Four slots** | Set by the engine. Moving to a full server is refused and the player stays where they are. A slot is free again as soon as its player has moved on |
| **Arriving in a game under way** | You spectate until the round ends, then spawn. That is the game's own rule |
| **Points, weapons, perks** | Do not come along. Each game starts you at 500 points |
| **Leaving** | If nobody left behind is alive, only spectators or players who are down, the game ends for them. They stay connected and a new game starts about 20 seconds later |
| **Going back** | An emptied server also resets after about 20 seconds. Return sooner and you see the end of the old game first |
| **Pausing** | Never happens on a dedicated server: the engine pauses only if every player is on the server's own machine |
| **A server dies** | Its players are moved like anywhere else, but into whatever game the other server is running |

So with friends, move together (`MoveGroupAsync`), and prefer servers between games. Whether to hold people back until a round or game ends is for a plugin to decide: `MatchEnded` and `IsMatchOver` work here, and the first is when the game over screen appears. Rounds are not reported; a game script can send them with `plulocity_send`.

`sp_minplayers` makes a server wait for that many players before it starts. With more than 1, someone who moves there alone waits.

QuickJoin keeps two slots free on each server by default. That is half of a co-op server, so set `KeepFree` to suit.

## For the agent and adapter

The engine is the multiplayer one, built separately: same functions and structures, other addresses and offsets. What behaves differently:

- **`loadingnewmap`** works as in multiplayer: map, then game type (`zom`). The client starts loading at once and accepts it only from the address it is connected to.
- **Stats must come along.** Multiplayer asks for missing stats before it sends a map. This drops the player instead (`EXE_NEEDSTATS`).
- **Large messages are confirmed piece by piece** and sent again until they are. The client cannot confirm while the proxy holds its packets, so the agent hands the player over anyway and counts the message as lost.
- **Extra flags in sequence numbers.** The top three bits of a message number mean fragment, confirm this, and confirmation. The top four bits of the client's last command number say how far it has loaded, which the server passes on to the others as `newClientState`.
- **Messages are compressed but not scrambled**, and start with a byte saying how.
- **Addresses have a handle** in their last field. `0x68` is plain UDP; anything else goes through the console-style lobby service and never arrives.
- **`getinfo` is not answered**, only `getstatus`.
- **`EXE_ERR_CANNOTJOININPROGRESS`** is in the engine, but Plutonium takes that check out.
- **No team chat**, and `status` has the same columns as multiplayer.
