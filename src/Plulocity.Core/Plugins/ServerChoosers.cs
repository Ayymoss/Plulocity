using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace Plulocity.Core.Plugins;

/// <summary>
/// Asks plugins where someone new starts. Not as an event, since the first answer counts. Anyone can bring this about, as often as
/// they like and without having logged in, so it has limits of its own.
/// </summary>
internal sealed partial class ServerChoosers(ILogger<ServerChoosers> log)
{
    // Games ask again after 2 or 3 seconds, and give up after a few times.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    // Of each. Also counts those that nobody waits for any more, as a plugin may never come back from what it does.
    private const int MostAtOnce = 32;

    private sealed class Chooser(string plugin, Func<Newcomer, CancellationToken, ValueTask<IGameServer?>> choose)
    {
        public string Plugin => plugin;
        public Func<Newcomer, CancellationToken, ValueTask<IGameServer?>> Choose => choose;
        public int Running;
    }
    private readonly Ordered<Chooser> _choosers = new();
    private readonly ConcurrentDictionary<string, long> _logged = []; // when, by plugin

    public IDisposable Add(string plugin, Func<Newcomer, CancellationToken, ValueTask<IGameServer?>> choose, HandlerOrder order) => _choosers.Add(plugin, order, new Chooser(plugin, choose));

    public bool IsUsed => _choosers.Any();

    /// <summary>Null if none of them says in time, or only servers that cannot take anyone. Returns at once, whatever a plugin does.</summary>
    public async Task<GameServer?> ChooseAsync(IPAddress address, CancellationToken ct)
    {
        var newcomer = new Newcomer(address);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        foreach (var chooser in _choosers)
        {
            if (Interlocked.Increment(ref chooser.Running) > MostAtOnce)
            {
                Interlocked.Decrement(ref chooser.Running);
                if (MayLog(chooser.Plugin)) LogCrowded(chooser.Plugin, MostAtOnce);
                continue;
            }
            // On a thread of its own, as one that blocks would take it from everything else that the proxy does.
            var token = limit.Token;
            var choosing = Task.Factory.StartNew(() => chooser.Choose(newcomer, token).AsTask(), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            _ = choosing.ContinueWith(t => { _ = t.Exception; Interlocked.Decrement(ref chooser.Running); }, TaskScheduler.Default);
            try
            {
                if (await choosing.WaitAsync(token) is GameServer { TakesPlayers: true, FreeSlots: > 0 } server) return server;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) when (limit.IsCancellationRequested)
            {
                if (MayLog(chooser.Plugin)) LogLate(chooser.Plugin, Patience.TotalSeconds);
                return null;
            }
            catch (Exception e) { if (MayLog(chooser.Plugin)) LogFailed(e, chooser.Plugin); }
        }
        return null;
    }

    private bool MayLog(string plugin)
    {
        var now = Environment.TickCount64;
        if (_logged.TryGetValue(plugin, out var last)) return now - last > 10_000 && _logged.TryUpdate(plugin, now, last);
        return _logged.TryAdd(plugin, now);
    }

    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to choose a server")]
    private partial void LogFailed(Exception exception, string plugin);
    [LoggerMessage(LogLevel.Error, "plugin {Plugin} did not choose a server within {Seconds} second, so whoever is new starts on the default one")]
    private partial void LogLate(string plugin, double seconds);
    [LoggerMessage(LogLevel.Warning, "plugin {Plugin} still has {Count} choices of a server open, so it is not asked for whoever else is new")]
    private partial void LogCrowded(string plugin, int count);
}
