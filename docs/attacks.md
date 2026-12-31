# Attacks on the proxy

Everyone reaches a network through one address, so that is what gets attacked. What the proxy does about it needs no settings.

## Small floods, which the proxy handles

- **Players come first.** Those a server knows are never dropped to make room for anyone.
- **Server browsers are answered from memory**, at most a second old. The servers are asked once a second, however many people ask. Each address gets at most 30 answers a second, because the answers are larger than the questions and the sender may be forged. For the same reason neighbouring addresses share 64 KB a second, and all together 4 MB. Half of that is kept for those who asked before things got busy, such as server lists, and for those who ask for the first time in some seconds. Nobody ever gets a shorter answer, as it would have the wrong number of players.
- **Strangers have limited room**, 64 connections for each address and about 2000 in all. The oldest make way, and first those who never went on after an answer, as nobody with a forged address can.
- **When more than 200 strangers arrive in a second, they have to ask twice.** Games do so by themselves, so joining takes a moment longer. The log says `far more strangers than usual`.
- **At most 1000 new strangers a second reach the game servers**, and 500 packets a second from any one address of strangers. Far more made players on World at War stutter.

- **Made-up logins** in Plutonium's games do not take up the servers' time: at most 100 tickets a second are asked about, 5 from one address, or 1 when there are many. People who were let in within the last day have 40 of those for themselves, others who have shown that they are at their address another 40, and everyone else 20. While there are too many for some seconds, newcomers may read `Many people are joining right now. Join again.`, and get in the second time.

`tests/integration/test_flood.py` does this to a test stack, with about 8000 packets a second.

## Packets made to do harm, which it survives

- **A packet that makes no sense is dropped**, and one that trips the proxy up is logged as `could not be handled`. The next one is handled as usual.
- **If a part of the proxy stops, all of it does**, so that whatever runs it can start it again. Players stay connected through that. See to it that something does restart it.
- **Nobody gets in under someone else's id, in games where that can be checked.** In [some other games](networks.md#who-players-are) an id is only what the player's game says, and plugins are told so. In Plutonium's games, a login needs [a genuine ticket](networks.md#who-players-are) for that id and name. One that was seen on its way is of no use from another address for as long as it is valid. No ticket is written to the log.
- **Right after a start,** the proxy goes by the exact port that a server knows a player at. If somebody's router has given them another one since, their game stands still for 10 seconds, and then goes on.
- **Nobody counts as a player for saying so.** A stranger who uses a player's number gets nothing passed on, and is not moved along when a server dies. Nor does someone who has logged in as themselves and then uses it: whoever joins can only use the number that they logged in with.
- **Someone in the game may send 2000 packets a second**, more than any game does: on a local network they send one for each frame. Without that, one player could freeze everyone else on World at War.
- **Names, chat and commands are players' own words.** Line breaks and the like are taken out before the proxy reads them.

`tests/integration/test_malformed.py` tries these on a test stack, and `dotnet run -c Release --project tests/Fuzz` feeds damaged packets to what reads each game's.

## A game server in somebody else's hands

Whoever controls one server of a network is trusted by all of it, as with an admin tool: what that server says about its players counts on the others too. So only put servers into a network that are yours, or belong to people you would give an admin tool. What the network does all the same is there so that a server cannot break the others:

- **A copy of a player is checked before the game gets it.** What does not fit is refused, and the player stays where they are.
- **Who somebody is does not change with the server.** In Plutonium's games that comes from their login, where one of the servers checks the ticket, and in others from the first server they are on. The next server is told, and refuses a copy of anybody else. A server that says something else later is not believed, and the log says so.
- **What such a server can still do:** see and change everything for the players who are on it, for as long as they are, and type commands in their name. So an admin trusts every server that they enter with what their rights allow. It can also pass on a wrong address of a player, which the next server then keeps, as the proxy is not always where the servers see the player's packets come from. In games where the servers themselves find out who players are, it can also make up who joins on it. Whoever it calls an admin is one on all servers of the network.
- **Right after the proxy has started,** it knows of those who are already playing only what the servers say.
- **Answers that never end** get a server disconnected, and only so many lines are logged for each.

`tests/integration/test_copies.py` sends a server copies that are wrong in many ways.

## What it cannot do

- **A flood that fills the internet connection** never gets as far as the proxy. Only the hosting company can filter it, so choose one that does so for games. It has to know UDP.
- **Made-up logins from very many real addresses at once**, in Plutonium's games. Those cannot be told from people, so the more there are, the longer new players wait: with 200, about 6 seconds in our tests. Those who play, or did in the last day, do not notice.
- **A flood of questions from very many forged addresses all over the internet** can take up what is left for server browsers. The network then seems to be gone from some of them for as long as it lasts. Players do not notice.
- **Someone who forges many addresses and repeats every packet** looks just like many people arriving. Players do not notice, but new ones may need several tries.
- **A packet that crashes the game server itself.** The proxy keeps back the kinds known to, passes on the rest, and moves the players if a server dies.
- **Someone who knows a player's address and port** can send in their name, as they could without a proxy.

## What you can do

- Keep `tools` on a private address if IW4MAdmin runs on the same network. It can be a public one, as nobody gets in without the line and connections that say nothing make room for others, but what cannot be reached cannot be flooded.
- Do not publish the servers' own addresses, and let their ports be reached only from the proxy.
- Keep the lines for servers and tools to yourself, and `keys` in the proxy's folder too. They are as good as remote control. Whoever has the proxy's key can take its place and run their own code in the servers, as their agent comes that way. If one got out, [make a new key](networks.md#a-new-key).
- Run nothing else as the proxy's user. Whoever can read `state/control-token` in the proxy's folder can [send it commands](networks.md#running-it).
- On Linux, give the proxy room for short bursts: `sysctl -w net.core.rmem_max=1048576`. It asks for that much itself, but the usual limit is a fifth of it.
- Run what must stay up whatever happens to the rest on a proxy of its own, elsewhere.
