using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Api.Plugins;

namespace Plulocity.Core.Plugins;

/// <summary>Runs plugins' event handlers, keeping their faults away from the proxy.</summary>
internal sealed partial class EventBus(ILogger<EventBus> log)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5), SaidAgain = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<(string, Type, Type), long> _logged = [];

    private sealed record Handler(string Plugin, Type Type, Func<NetworkEvent, CancellationToken, ValueTask> Run);
    private readonly Ordered<Handler> _handlers = new();

    public IDisposable Subscribe<T>(string plugin, Func<T, CancellationToken, ValueTask> run, HandlerOrder order = HandlerOrder.Normal) where T : NetworkEvent =>
        _handlers.Add(plugin, order, new Handler(plugin, typeof(T), (e, ct) => run((T)e, ct)));

    // Those that only wait for something to happen, which is quick. They hear of it at once: the handler that waits may be the
    // very one that the next event about the same server or player has to wait for.
    private readonly Ordered<Handler> _waiting = new();

    /// <summary>Has a look at what happens from now on.</summary>
    public IDisposable Wait<T>(string plugin, Action<T> look) where T : NetworkEvent =>
        _waiting.Add(plugin, HandlerOrder.Normal, new Handler(plugin, typeof(T), (e, _) => { look((T)e); return ValueTask.CompletedTask; }));

    /// <summary>Whether a plugin has asked for just these.</summary>
    public bool IsHeard<T>() where T : NetworkEvent => _handlers.Any(h => h.Type == typeof(T)) || _waiting.Any(h => h.Type == typeof(T));

    /// <summary>Tells every plugin that wants to know, one after the other, and waits for them. For what they can answer.</summary>
    /// <returns>The first plugin that failed or took too long, for what must not go on without its answer. Null if all went well.</returns>
    public ValueTask<string?> PublishAsync(NetworkEvent networkEvent, CancellationToken ct)
    {
        Look(new object(), networkEvent, ct); // about nothing else. Not the event itself, as what plugins answer changes its hash
        return RunAsync(_handlers, networkEvent, ct);
    }

    private async ValueTask<string?> RunAsync(Ordered<Handler> handlers, NetworkEvent networkEvent, CancellationToken ct)
    {
        string? failed = null;
        foreach (var handler in handlers)
        {
            if (!handler.Type.IsInstanceOfType(networkEvent) || networkEvent is GameLogged && handler.Type != typeof(GameLogged)) continue;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                var running = handler.Run(networkEvent, limit.Token);
                if (running.IsCompletedSuccessfully) continue;
                var task = running.AsTask();
                limit.CancelAfter(Patience);
                try { await task.WaitAsync(limit.Token); }
                // Whatever becomes of it now, nobody else looks.
                finally { if (!task.IsCompleted) _ = task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                failed ??= handler.Plugin;
                var isLate = limit.IsCancellationRequested;
                // Players can bring some events about as often as they like.
                var (what, now) = ((handler.Plugin, handler.Type, e.GetType()), Environment.TickCount64);
                if (_logged.TryGetValue(what, out var last) && now - last < SaidAgain.TotalMilliseconds) continue;
                _logged[what] = now;
                if (isLate) LogLate(handler.Plugin, Patience.TotalSeconds, networkEvent.GetType().Name);
                else LogFailed(e, handler.Plugin, networkEvent.GetType().Name);
            }
        }
        return failed;
    }

    // ---- what they can only take note of ----

    private readonly Dictionary<object, Task> _last = []; // about each. Its own lock
    private readonly Dictionary<object, int> _waitingFor = []; // how many about each are not done. The same lock
    private const int MostWaiting = 2000;

    /// <summary>True if plugins are so far behind about this one that what is not important should be left out.</summary>
    public bool IsBehind(object about) { lock (_last) return _waitingFor.GetValueOrDefault(about) >= MostWaiting; }

    /// <summary>
    /// Tells them without waiting. In order for those about the same one, and beside those about others, so that a slow plugin
    /// holds up neither the proxy nor what others hear.
    /// </summary>
    /// <param name="about">A server, or the id of a player, as someone who logs in again is the same to plugins.</param>
    /// <param name="networkEvent">What happened.</param>
    /// <param name="ct">The network stops.</param>
    public void Post(object about, NetworkEvent networkEvent, CancellationToken ct)
    {
        Look(about, networkEvent, ct);
        Queue(about, _handlers, networkEvent, ct);
    }

    private void Look(object about, NetworkEvent networkEvent, CancellationToken ct)
    {
        if (_waiting.Any()) Queue((_waiting, about), _waiting, networkEvent, ct);
    }

    private void Queue(object about, Ordered<Handler> handlers, NetworkEvent networkEvent, CancellationToken ct)
    {
        lock (_last)
        {
            var turn = _last[about] = AfterAsync(_last.GetValueOrDefault(about, Task.CompletedTask), handlers, networkEvent, ct);
            _waitingFor[about] = _waitingFor.GetValueOrDefault(about) + 1;
            _ = turn.ContinueWith(done =>
            {
                lock (_last)
                {
                    if (--_waitingFor[about] == 0) _waitingFor.Remove(about);
                    if (_last.GetValueOrDefault(about) == done) _last.Remove(about);
                }
            }, TaskScheduler.Default);
        }
    }

    private async Task AfterAsync(Task before, Ordered<Handler> handlers, NetworkEvent networkEvent, CancellationToken ct)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        try { await RunAsync(handlers, networkEvent, ct); }
        catch (OperationCanceledException) { }
    }

    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to handle {Event}")]
    private partial void LogFailed(Exception exception, string plugin, string @event);
    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to handle {Event} within {Seconds} seconds, so nobody waits for it any more")]
    private partial void LogLate(string plugin, double seconds, string @event);
}
