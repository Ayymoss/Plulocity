using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Plulocity.Contract;

namespace Plulocity.Core.Plugins;

/// <summary>Commands that plugins add for admin tools. Theirs have a prefix that the proxy's own never will.</summary>
internal sealed partial class ToolCommands(ILogger<ToolCommands> log)
{
    public const string Prefix = "x.";

    private sealed record Command(string Plugin, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> Run);
    private readonly ConcurrentDictionary<string, Command> _commands = new();

    [GeneratedRegex(@"^[a-z0-9_]+(\.[a-z0-9_]+)*$")]
    private static partial Regex ValidName { get; }

    public IDisposable Add(string plugin, string name, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> run)
    {
        if (name.Length > 64 || !ValidName.IsMatch(name)) throw new ArgumentException("use at most 64 lower case letters, digits, underscores and dots", nameof(name));
        var command = new Command(plugin, run);
        if (!_commands.TryAdd(name, command)) throw new InvalidOperationException($"the command {name} is taken by {_commands.GetValueOrDefault(name)?.Plugin}");
        return new Subscription(() => _commands.TryRemove(new(name, command)));
    }

    /// <param name="type">With the prefix.</param>
    /// <param name="body">What the tool sent with it.</param>
    /// <param name="ct">The tool is gone.</param>
    public async Task<Result> RunAsync(string type, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        if (!_commands.TryGetValue(type[Prefix.Length..], out var command)) return new() { Outcome = Outcome.Failed, Reason = "no plugin of this network knows that command" };
        try { return new() { Output = Google.Protobuf.ByteString.CopyFrom(await command.Run(body, ct)) }; }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogFailed(e, command.Plugin, type);
            return new() { Outcome = Outcome.Failed, Reason = e.Message };
        }
    }

    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed at {Command} from an admin tool")]
    private partial void LogFailed(Exception exception, string plugin, string command);
}
