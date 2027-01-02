using System.Runtime.InteropServices;
using Plulocity.Core;
using Plulocity.Games.Activision;
using Plulocity.Games.BOIII;
using Plulocity.Games.CoD4x;
using Plulocity.Games.IW4x;
using Plulocity.Games.Plutonium.IW5;
using Plulocity.Games.Plutonium.T4;
using Plulocity.Games.Plutonium.T5;
using Plulocity.Games.Plutonium.T6;
using Plulocity.Proxy.Starting;

var config = args is [var path, ..] ? path : Path.Combine(AppContext.BaseDirectory, "proxy.json");
// "... proxy.json agents" only says what to put into the game servers' settings, for scripts that set them up.
if (args is [_, "agents"])
{
    Console.WriteLine(ProxyHost.AgentLine(config));
    return;
}
// "... proxy.json starter SOCKET" is no proxy, but what starts servers for one.
if (args is [_, "starter", var socket] && !OperatingSystem.IsWindows())
{
    using var ending = new CancellationTokenSource();
    using var stop = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal => { signal.Cancel = true; ending.Cancel(); });
    try { await Starter.RunAsync(socket, ending.Token); }
    catch (OperationCanceledException) when (ending.IsCancellationRequested) { }
    return;
}
// Every game this build can carry. Each network picks one.
await ProxyHost.RunAsync(config, new BOIIIMultiplayer(), new CoD1Multiplayer(), new UnitedOffensive(), new CoD2Multiplayer(), new CoD2xMultiplayer(), new CoD4xMultiplayer(), new IW4xMultiplayer(), new IW5Multiplayer(), new T4Multiplayer(), new T4Zombies(), new T5Multiplayer(), new T5Zombies(), new T6Multiplayer(), new T6Zombies());
