using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Plulocity.Api.Plugins;

namespace Plulocity.Core.Plugins;

/// <summary>Runs plugins' event handlers, keeping their faults away from the proxy.</summary>
internal sealed partial class EventBus(ILogger<EventBus> log)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5), SaidAgain = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<(string, Type, Type), long> _logged = [];

    private readonly record struct Handler(string Plugin, Type Type, Func<NetworkEvent, CancellationToken, ValueTask> Run);
    private ImmutableList<Handler> _handlers = [];

    /// <summary>In the order of the plugins' names, which is how they start, so that reloading one changes nothing.</summary>
    public IDisposable Subscribe<T>(string plugin, Func<T, CancellationToken, ValueTask> run) where T : NetworkEvent
    {
        var handler = new Handler(plugin, typeof(T), (e, ct) => run((T)e, ct));
        ImmutableInterlocked.Update(ref _handlers, h => h.Insert(h.FindLastIndex(o => string.Compare(o.Plugin, plugin, StringComparison.OrdinalIgnoreCase) <= 0) + 1, handler));
        return new Subscription(() => ImmutableInterlocked.Update(ref _handlers, h => h.Remove(handler)));
    }

    /// <summary>Tells every plugin that wants to know, one after the other.</summary>
    /// <returns>The first plugin that failed or took too long, for what must not go on without its answer. Null if all went well.</returns>
    public async ValueTask<string?> PublishAsync(NetworkEvent networkEvent, CancellationToken ct)
    {
        string? failed = null;
        foreach (var handler in _handlers)
        {
            if (!handler.Type.IsInstanceOfType(networkEvent)) continue;
            try
            {
                var running = handler.Run(networkEvent, ct);
                if (!running.IsCompletedSuccessfully) await running.AsTask().WaitAsync(Patience, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                failed ??= handler.Plugin;
                // Players can bring some events about as often as they like.
                var (what, now) = ((handler.Plugin, handler.Type, e.GetType()), Environment.TickCount64);
                if (_logged.TryGetValue(what, out var last) && now - last < SaidAgain.TotalMilliseconds) continue;
                _logged[what] = now;
                LogFailed(e, handler.Plugin, networkEvent.GetType().Name);
            }
        }
        return failed;
    }

    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to handle {Event}")]
    private partial void LogFailed(Exception exception, string plugin, string @event);
}
