using Plulocity.Core;
using Plulocity.Games.BOIII;
using Plulocity.Games.CoD4x;
using Plulocity.Games.IW4x;
using Plulocity.Games.IW5;
using Plulocity.Games.T4;
using Plulocity.Games.T5;
using Plulocity.Games.T6;

// Every game this build can carry. The configuration picks one.
await ProxyHost.RunAsync(args is [var path, ..] ? path : Path.Combine(AppContext.BaseDirectory, "proxy.json"), new BOIIIMultiplayer(), new CoD4xMultiplayer(), new IW4xMultiplayer(), new IW5Multiplayer(), new T4Multiplayer(), new T4Zombies(), new T5Multiplayer(), new T5Zombies(), new T6Multiplayer(), new T6Zombies());
