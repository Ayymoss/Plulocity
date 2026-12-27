using Plulocity.Core;
using Plulocity.Games.BOIII;
using Plulocity.Games.CoD4x;
using Plulocity.Games.IW4x;
using Plulocity.Games.Plutonium.IW5;
using Plulocity.Games.Plutonium.T4;
using Plulocity.Games.Plutonium.T5;
using Plulocity.Games.Plutonium.T6;

// Every game this build can carry. Each network picks one.
await ProxyHost.RunAsync(args is [var path, ..] ? path : Path.Combine(AppContext.BaseDirectory, "proxy.json"), new BOIIIMultiplayer(), new CoD4xMultiplayer(), new IW4xMultiplayer(), new IW5Multiplayer(), new T4Multiplayer(), new T4Zombies(), new T5Multiplayer(), new T5Zombies(), new T6Multiplayer(), new T6Zombies());
