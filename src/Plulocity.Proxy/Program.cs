using Plulocity.Core;
using Plulocity.Games.T4;
using Plulocity.Games.T5;

// Every game this build can carry. The configuration picks one.
await ProxyHost.RunAsync(args is [var path, ..] ? path : Path.Combine(AppContext.BaseDirectory, "proxy.json"), new T4Multiplayer(), new T4Zombies(), new T5Multiplayer(), new T5Zombies());
