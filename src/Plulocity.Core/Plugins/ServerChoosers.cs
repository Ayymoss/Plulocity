using System.Net;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace Plulocity.Core.Plugins;

/// <summary>Asks plugins where someone new starts. Not as an event, since all newcomers wait for the answer.</summary>
internal sealed partial class ServerChoosers(ILogger<ServerChoosers> log)
{
    private sealed record Chooser(string Plugin, Func<Newcomer, IGameServer?> Choose);
    private readonly Ordered<Chooser> _choosers = new();
    private long _logged = long.MinValue / 2;

    public IDisposable Add(string plugin, Func<Newcomer, IGameServer?> choose, HandlerOrder order) => _choosers.Add(plugin, order, new Chooser(plugin, choose));

    /// <summary>Null if none of them says, or only servers that cannot take anyone.</summary>
    public GameServer? Choose(IPAddress address)
    {
        Newcomer? newcomer = null;
        foreach (var chooser in _choosers)
        {
            try { if (chooser.Choose(newcomer ??= new(address)) is GameServer { TakesPlayers: true, FreeSlots: > 0 } server) return server; }
            // Anyone can bring this about, as often as they like.
            catch (Exception e) when (Environment.TickCount64 - _logged > 10_000) { _logged = Environment.TickCount64; LogFailed(e, chooser.Plugin); }
            catch (Exception) { }
        }
        return null;
    }

    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to choose a server")]
    private partial void LogFailed(Exception exception, string plugin);
}
