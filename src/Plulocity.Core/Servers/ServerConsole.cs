using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Servers;
using Plulocity.Contract;

namespace Plulocity.Core.Servers;

/// <summary>What plugins do in a server's console. One command at a time, so that they do not crowd out admin tools.</summary>
[SuppressMessage("Design", "CA1001", Justification = "Nobody asks the semaphore for a handle, so there is nothing to dispose of.")]
internal sealed partial class ServerConsole(GameServer server, ILogger log)
{
    // The agent still begins one 30 seconds after it came. Whoever gives up sooner would not know. Then it can take as long as a
    // map does to load, and one for a missing map may never end.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private const int LongestCommand = 1000, LongestInLog = 200;

    private readonly SemaphoreSlim _turn = new(1);

    public async Task<ConsoleResult> RunAsync(string command, bool wantsOutput, CancellationToken ct)
    {
        var text = GameText.Exactly(command, nameof(command));
        if (string.IsNullOrWhiteSpace(command) || text.Length > LongestCommand || command.Any(char.IsControl)) throw new ArgumentException($"use one line of at most {LongestCommand} characters", nameof(command));
        LogRuns(RunningPlugin.Log ?? log, server, ForLog(command));
        var result = await AskAsync("exec", new Exec { Text = ByteString.CopyFrom(text), WantsOutput = wantsOutput }, ct);
        return result.Outcome switch
        {
            Outcome.Done => new CommandRan(wantsOutput && !result.IsUnreadable ? GameText.From(result.Output) : null),
            Outcome.BrokenOff => new CommandRan(wantsOutput && !result.IsUnreadable ? GameText.From(result.Output) : null) { IsBrokenOff = true },
            Outcome.Failed => new CommandNotRun(result.Reason),
            _ => new CommandUnknown(result.Reason),
        };
    }

    /// <summary>
    /// A command without what must not be in a log. Of what is set, only the name. Of anything that looks like a secret, only the
    /// first word. There can be several in a line.
    /// </summary>
    internal static string ForLog(string command)
    {
        var parts = new List<string>();
        foreach (var part in command.Split(';'))
        {
            var words = part.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            var sets = Sets.IsMatch(words[0]);
            var isShort = sets ? words.Length <= 2 : words.Length == 1;
            var hides = !isShort && (sets || Secrets.IsMatch(part));
            parts.Add(hides ? string.Join(' ', words[..(sets ? 2 : 1)]) + " ..." : part.Trim());
            // A semicolon in quotes does not end a command, so the rest may still be part of what is hidden.
            if (hides && command.Contains('"', StringComparison.Ordinal)) break;
        }
        var text = string.Join("; ", parts);
        return text.Length > LongestInLog ? text[..LongestInLog] + "..." : text;
    }

    [GeneratedRegex("^\"?set[a-z]*\"?\\z", RegexOptions.IgnoreCase)]
    private static partial Regex Sets { get; }
    [GeneratedRegex("pass|pwd|rcon|key|token|secret|auth|login|ticket|licen[sc]e", RegexOptions.IgnoreCase)]
    private static partial Regex Secrets { get; }

    // As the agents say it. They answer all the same, as tools take no setting for an empty one.
    private const string NoSuchSetting = "no such setting";

    public async Task<string?> GetDvarAsync(string name, CancellationToken ct)
    {
        CheckName(name);
        return await server.Link.RunAsync("dvar.get", new GetDvar { Name = name }.ToByteString(), Limit, ct) is { Outcome: Outcome.Done, Reason: not NoSuchSetting } result ? GameText.From(result.Output) : null;
    }

    public async Task<bool> SetDvarAsync(string name, string value, CancellationToken ct)
    {
        CheckName(name);
        var text = GameText.Exactly(value, nameof(value));
        LogSets(RunningPlugin.Log ?? log, name, server);
        return await AskAsync("dvar.set", new SetDvar { Name = name, Value = ByteString.CopyFrom(text) }, ct) is { Outcome: Outcome.Done };
    }

    private async Task<CommandResult> AskAsync(string type, IMessage body, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try { return await server.Link.RunAsync(type, body.ToByteString(), Limit, ct) ?? new(Outcome.NotKnown, "the server did not answer in time", [], false); }
        finally { _turn.Release(); }
    }

    private static void CheckName(string name)
    {
        if (!ValidName.IsMatch(name)) throw new ArgumentException("use 1 to 127 letters, digits and underscores", nameof(name));
    }

    [GeneratedRegex("^[A-Za-z0-9_]{1,127}\\z")]
    private static partial Regex ValidName { get; }

    [LoggerMessage(LogLevel.Information, "runs on {Server}: {Command}")]
    private static partial void LogRuns(ILogger logger, GameServer server, string command);
    [LoggerMessage(LogLevel.Information, "sets {Name} on {Server}")]
    private static partial void LogSets(ILogger logger, string name, GameServer server);
}
