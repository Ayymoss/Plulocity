# Attacks on the proxy

Everyone reaches a network through one address, so that is what gets attacked. What the proxy does about it needs no settings.

## Small floods, which the proxy handles

- **Players come first.** Those a server knows are never dropped to make room for anyone.
- **Server browsers are answered from memory**, at most a second old. The servers are asked once a second, however many people ask. Each address gets at most 30 answers a second, because the answers are larger than the questions and the sender may be forged.
- **Strangers have limited room**, 64 connections for each address and about 2000 in all. The oldest make way, and first those who never went on after an answer, as nobody with a forged address can.
- **When more than 200 strangers arrive in a second, they have to ask twice.** Games do so by themselves, so joining takes a moment longer. The log says `far more strangers than usual`.
- **At most 1000 new strangers a second reach the game servers**, and 500 packets a second from any one address of strangers. Far more made players on World at War stutter.

`tests/integration/test_flood.py` does this to a test stack, with about 8000 packets a second.

## What it cannot do

- **A flood that fills the internet connection** never gets as far as the proxy. Only the hosting company can filter it, so choose one that does so for games. It has to know UDP.
- **Someone who forges many addresses and repeats every packet** looks just like many people arriving. Players do not notice, but new ones may need several tries.

## What you can do

- Do not publish the servers' own addresses, and let their ports be reached only from the proxy.
- On Linux, give the proxy room for short bursts: `sysctl -w net.core.rmem_max=1048576`. It asks for that much itself, but the usual limit is a fifth of it.
- Run what must stay up whatever happens to the rest on a proxy of its own, elsewhere.
