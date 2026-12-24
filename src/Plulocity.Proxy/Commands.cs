using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api;

namespace Plulocity.Proxy;

/// <summary>Watches each server's health, and runs the commands its players type.</summary>
internal sealed partial class Commands(Relay relay, ServerRegistry servers, EventBus events, ILogger<Commands> log) : BackgroundService
{
    private sealed record Command(string Plugin, string Description, Func<CommandCall, CancellationToken, ValueTask> Run);
    private readonly ConcurrentDictionary<string, Command> _commands = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<CommandInfo> All => [.. _commands.OrderBy(c => c.Key).Select(c => new CommandInfo(c.Key, c.Value.Description, c.Value.Plugin))];

    public void Register(string plugin, string name, string description, Func<CommandCall, CancellationToken, ValueTask> run)
    {
        if (!ValidName.IsMatch(name)) throw new ArgumentException("use 1 to 32 lower case letters, digits and underscores", nameof(name));
        if (!_commands.TryAdd(name, new Command(plugin, description, run))) throw new InvalidOperationException($"the command {name} is taken by {_commands[name].Plugin}");
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        servers.ForEachAsync(PollAsync, stoppingToken);

    private async Task PollAsync(GameServer server, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        while (await timer.WaitForNextTickAsync(ct))
        {
            // Announced only once its map and slots are known.
            if (server.Health.IsStarting && server.StartStamp is null) continue;
            var reply = await server.Agent.SendAsync("events", ct);
            if (server.Health.Update(reply))
            {
                var down = server.Health.IsDown;
                if (down) LogDown(server); else LogUp(server);
                await events.PublishAsync(down ? new ServerDown(server) : new ServerUp(server), ct);
            }
            if (reply is not AgentOk { Payload: var typed }) continue;

            await RegisterWithAsync(server, ct);
            while (server.LeftBehind.TryDequeue(out var player))
                if (!relay.Sessions.Any(s => s.Server == server && s.QPort?.ToString() == player)) await server.Agent.SendAsync("release", ct, player);

            // Not awaited: one player's slow command must not hold up everyone else's.
            foreach (var line in Encoding.Latin1.GetString(typed).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                _ = RunAsync(server, line.Split(' ', StringSplitOptions.RemoveEmptyEntries), ct);
        }
    }

    /// <summary>A server forgets the commands when it restarts.</summary>
    private async Task RegisterWithAsync(GameServer server, CancellationToken ct)
    {
        if (server.StartStamp is not { } stamp || server.CommandsKnownTo == (stamp, _commands.Count)) return;
        var (count, complete) = (_commands.Count, true);
        foreach (var name in _commands.Keys)
            if (await server.Agent.SendAsync("register", ct, name.ToLowerInvariant()) is AgentError error) { complete = false; LogNotRegistered(name, server, error.Reason); }
        if (complete) server.CommandsKnownTo = (stamp, count);
    }

    private async Task RunAsync(GameServer server, string[] words, CancellationToken ct)
    {
        if (words is not [var connection, var name, .. var arguments]
            || !short.TryParse(connection, CultureInfo.InvariantCulture, out var qport)
            || !_commands.TryGetValue(name, out var command)
            || relay.Find(server, qport)?.Player is not { } player) return;
        LogCommand(player, name, string.Join(' ', arguments));
        try { await command.Run(new CommandCall(player, name, arguments), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { LogFailed(e, command.Plugin, name); }
    }

    [GeneratedRegex("^[a-z0-9_]{1,32}$")]
    private static partial Regex ValidName { get; }

    [LoggerMessage(LogLevel.Information, "{Player} typed /{Command} {Arguments}")]
    private partial void LogCommand(Player player, string command, string arguments);
    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to run /{Command}")]
    private partial void LogFailed(Exception exception, string plugin, string command);
    [LoggerMessage(LogLevel.Warning, "/{Command} could not be added on {Server}: {Reason}")]
    private partial void LogNotRegistered(string command, GameServer server, string reason);
    [LoggerMessage(LogLevel.Warning, "{Server} is down")]
    private partial void LogDown(GameServer server);
    [LoggerMessage(LogLevel.Information, "{Server} is back")]
    private partial void LogUp(GameServer server);
}
