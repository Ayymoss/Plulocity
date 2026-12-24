using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Plulocity.Api;

namespace Plulocity.Proxy.Plugins;

/// <summary>Runs plugins' event handlers, keeping their faults away from the proxy.</summary>
internal sealed partial class EventBus(ILogger<EventBus> log)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly record struct Handler(string Plugin, Type Type, Func<ProxyEvent, CancellationToken, ValueTask> Run);
    private ImmutableList<Handler> _handlers = [];

    public IDisposable Subscribe<T>(string plugin, Func<T, CancellationToken, ValueTask> run) where T : ProxyEvent
    {
        var handler = new Handler(plugin, typeof(T), (e, ct) => run((T)e, ct));
        ImmutableInterlocked.Update(ref _handlers, h => h.Add(handler));
        return new Subscription(() => ImmutableInterlocked.Update(ref _handlers, h => h.Remove(handler)));
    }

    public async ValueTask PublishAsync(ProxyEvent proxyEvent, CancellationToken ct)
    {
        foreach (var handler in _handlers)
        {
            if (!handler.Type.IsInstanceOfType(proxyEvent)) continue;
            try
            {
                var running = handler.Run(proxyEvent, ct);
                if (!running.IsCompletedSuccessfully) await running.AsTask().WaitAsync(Patience, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { LogFailed(e, handler.Plugin, proxyEvent.GetType().Name); }
        }
    }

    private sealed class Subscription(Action end) : IDisposable
    {
        private Action? _end = end;
        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }

    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to handle {Event}")]
    private partial void LogFailed(Exception exception, string plugin, string @event);
}
