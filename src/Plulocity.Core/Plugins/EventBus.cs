using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Plulocity.Api.Plugins;

namespace Plulocity.Core.Plugins;

/// <summary>Runs plugins' event handlers, keeping their faults away from the proxy.</summary>
internal sealed partial class EventBus(ILogger<EventBus> log)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly record struct Handler(string Plugin, Type Type, Func<NetworkEvent, CancellationToken, ValueTask> Run);
    private ImmutableList<Handler> _handlers = [];

    /// <summary>In the order of the plugins' names, which is how they start, so that reloading one changes nothing.</summary>
    public IDisposable Subscribe<T>(string plugin, Func<T, CancellationToken, ValueTask> run) where T : NetworkEvent
    {
        var handler = new Handler(plugin, typeof(T), (e, ct) => run((T)e, ct));
        ImmutableInterlocked.Update(ref _handlers, h => h.Insert(h.FindLastIndex(o => string.Compare(o.Plugin, plugin, StringComparison.OrdinalIgnoreCase) <= 0) + 1, handler));
        return new Subscription(() => ImmutableInterlocked.Update(ref _handlers, h => h.Remove(handler)));
    }

    public async ValueTask PublishAsync(NetworkEvent networkEvent, CancellationToken ct)
    {
        foreach (var handler in _handlers)
        {
            if (!handler.Type.IsInstanceOfType(networkEvent)) continue;
            try
            {
                var running = handler.Run(networkEvent, ct);
                if (!running.IsCompletedSuccessfully) await running.AsTask().WaitAsync(Patience, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { LogFailed(e, handler.Plugin, networkEvent.GetType().Name); }
        }
    }

    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to handle {Event}")]
    private partial void LogFailed(Exception exception, string plugin, string @event);
}
