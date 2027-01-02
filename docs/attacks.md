# Attacks on the proxy

Everyone reaches a network through one address, so that is what gets attacked. What the proxy does about it needs no settings. What you can do comes first.

## What you can do

- **Choose a hosting company that filters floods for games**, over UDP. A flood that fills the internet connection never gets as far as the proxy.
- **Do not publish the servers' own addresses**, and let their ports be reached [only from the proxy](networks.md#servers-on-other-machines).
- **Keep the lines for servers and tools to yourself**, and the folder `keys` too. Whoever has the proxy's key can take its place and run their own code in the servers, as their agent comes that way. If one got out, [make a new key](networks.md#a-new-key).
- **Run nothing else as the proxy's user.** Whoever can read `state/control-token` can [send it commands](networks.md#running-it).
- **Keep `tools` on a private address** if IW4MAdmin runs on the same network. It can be a public one, as nobody gets in without the line, but what cannot be reached cannot be flooded.
- **See to it that something restarts the proxy.** If a part of it stops, all of it does. Players stay connected through that.
- On Linux, give it room for short bursts: `sysctl -w net.core.rmem_max=1048576`. It asks for that much itself, but the usual limit is a fifth of it.
- Run what must stay up whatever happens to the rest on a proxy of its own, elsewhere.

## Small floods, which the proxy handles

- **Players come first.** Those a server knows are never dropped to make room for anyone.
- **Server browsers are answered from memory.** The servers are asked once a second, however many people ask. Each address gets at most 30 answers a second, neighbouring addresses share 64 KB a second, and all together 4 MB, as the sender may be forged. Half of that is kept for those who asked before things got busy, such as server lists, and for those who ask for the first time in some seconds.
- **Strangers have limited room**, 64 connections for each address and about 2000 in all. The oldest make way.
- **When more than 200 strangers arrive in a second, they have to ask twice.** Games do so by themselves, so joining takes a moment longer. The log says `far more strangers than usual`.
- **At most 1000 new strangers a second reach the game servers**, and 500 packets a second from any one address of strangers.
- **Made-up logins** in Plutonium's games do not take up the servers' time: at most 100 tickets a second are asked about, 5 from one address, or 1 when there are many. People who were let in within the last day have 40 of those for themselves, others who have shown that they are at their address another 40, and everyone else 20. When there are too many, newcomers may read `Many people are joining right now. Join again.`, and get in the second time.

## Packets made to do harm

- **A packet that makes no sense is dropped**, and one that trips the proxy up is logged as `could not be handled`. The next one is handled as usual.
- **Nobody gets in under someone else's id, in games where that can be checked.** In [some other games](networks.md#who-players-are) an id is only what the player's game says, and plugins are told so. A Plutonium ticket that was seen on its way is of no use from another address for as long as it is valid. No ticket is written to the log.
- **Nobody counts as a player for saying so.** A stranger who uses a player's number gets nothing passed on, and is not moved along when a server dies. Whoever joins can only use the number that they logged in with.
- **Someone in the game may send 2000 packets a second**, which is more than any game does.
- **Names, chat and commands are players' own words.** Line breaks and the like are taken out before the proxy reads them.
- **Right after a start,** the proxy goes by the exact port that a server knows a player at. If somebody's router has given them another one since, their game stands still for 10 seconds, and then goes on.

## A game server in somebody else's hands

**What one server of a network says about its players counts on the others too.** So only put servers into a network that are yours, or belong to people you would give an admin tool.

- **What such a server can do:** see and change everything for the players who are on it, and type commands in their name. So an admin trusts every server that they enter with what their rights allow. It can pass on a wrong address of a player. In games where the servers themselves find out who players are, it can also make up who joins on it, and whoever it calls an admin is one on all servers of the network.
- **What the proxy and the other servers refuse:** copies of players that do not fit, which leaves the player where they are, and another id for somebody than the one they came with. The log says so. Only right after a start, the proxy knows of those who are already playing just what the servers say.
- **Answers that never end** get a server disconnected, and only so many lines are logged for each.

## What it cannot do

- **Made-up logins from very many real addresses at once**, in Plutonium's games, cannot be told from people. The more there are, the longer new players wait: with 200, about 6 seconds in our tests. Those who play, or did in the last day, do not notice.
- **Questions from very many forged addresses** can take up what is left for server browsers. The network then seems to be gone from some of them for as long as it lasts. Players do not notice.
- **Someone who forges many addresses and repeats every packet** looks just like many people arriving. Players do not notice, but new ones may need several tries.
- **A packet that crashes a game server.** The proxy keeps back the kinds known to, and moves the players if a server dies.
- **Someone who knows a player's address and port** can send in their name, as they could without a proxy.

`test_flood.py`, `test_malformed.py` and `test_copies.py` in `tests/integration` try all this on a test stack.
