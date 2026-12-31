using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Plulocity.Contract;

namespace Plulocity.Core.Plugins;

/// <summary>What plugins offer to each other, and to admin tools if they say so. Those have a prefix that the proxy's own commands never will.</summary>
internal sealed partial class Functions(ILogger<Functions> log)
{
    public const string ToolPrefix = "x.";

    private sealed record Function(string Plugin, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> Run, bool IsForTools);
    private readonly ConcurrentDictionary<string, Function> _functions = new();

    [GeneratedRegex(@"^[a-z0-9_]+(\.[a-z0-9_]+)*\z")]
    private static partial Regex ValidName { get; }

    public IDisposable Add(string plugin, string name, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> run, bool isForTools)
    {
        if (name.Length > 64 || !ValidName.IsMatch(name)) throw new ArgumentException("use at most 64 lower case letters, digits, underscores and dots", nameof(name));
        var function = new Function(plugin, run, isForTools);
        if (!_functions.TryAdd(name, function)) throw new InvalidOperationException($"the function {name} is taken by {_functions.GetValueOrDefault(name)?.Plugin}");
        return new Subscription(() => _functions.TryRemove(new(name, function)));
    }

    /// <summary>For another plugin. Null if there is no such function.</summary>
    /// <exception cref="InvalidOperationException">It failed.</exception>
    public async Task<byte[]?> CallAsync(string name, ReadOnlyMemory<byte> sent, CancellationToken ct)
    {
        if (!_functions.TryGetValue(name, out var function)) return null;
        try { return await RunAsync(function, sent, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogFailed(e, function.Plugin, name);
            // Without the exception itself, which can be of a type that only the other plugin has.
            throw new InvalidOperationException($"{name} of the plugin {function.Plugin} failed: {e.Message}");
        }
    }

    /// <summary>Ends when it is cancelled, also if the plugin takes no notice.</summary>
    private static async Task<byte[]> RunAsync(Function function, ReadOnlyMemory<byte> sent, CancellationToken ct)
    {
        var running = function.Run(sent, ct).AsTask();
        try { return await running.WaitAsync(ct); }
        // Whatever becomes of it now, nobody else looks.
        finally { if (!running.IsCompleted) _ = running.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); }
    }

    /// <summary>For a tool.</summary>
    /// <param name="type">With the prefix.</param>
    /// <param name="body">What it sent.</param>
    /// <param name="ct">The tool is gone.</param>
    public async Task<Result> RunForToolAsync(string type, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        if (!_functions.TryGetValue(type[ToolPrefix.Length..], out var function) || !function.IsForTools) return new() { Outcome = Outcome.Failed, Reason = "no plugin of this network knows that command" };
        try { return new() { Output = Google.Protobuf.ByteString.CopyFrom(await RunAsync(function, body, ct)) }; }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogFailed(e, function.Plugin, type);
            return new() { Outcome = Outcome.Failed, Reason = e.Message };
        }
    }

    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed at {Function}")]
    private partial void LogFailed(Exception exception, string plugin, string function);
}
