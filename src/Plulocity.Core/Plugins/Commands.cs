using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;

namespace Plulocity.Core.Plugins;

/// <summary>Watches each server's health, and runs the commands its players type.</summary>
internal sealed partial class Commands(Relay relay, ServerRegistry servers, Switcher switcher, EventBus events, ILogger<Commands> log) : BackgroundService
{
    private sealed record Command(string Plugin, string Description, string? Permission, Func<CommandCall, CancellationToken, ValueTask> Run);
    private readonly ConcurrentDictionary<string, Command> _commands = new(StringComparer.OrdinalIgnoreCase);
    private int _version; // servers are told again when it changes

    public IReadOnlyCollection<CommandInfo> All => [.. _commands.OrderBy(c => c.Key).Select(c => new CommandInfo(c.Key, c.Value.Description, c.Value.Plugin, c.Value.Permission))];

    /// <summary>Adds a command. Dispose the result to remove it.</summary>
    public IDisposable Register(string plugin, string name, string description, string? permission, Func<CommandCall, CancellationToken, ValueTask> run)
    {
        if (!ValidName.IsMatch(name)) throw new ArgumentException("use 1 to 32 lower case letters, digits and underscores", nameof(name));
        var command = new Command(plugin, description, permission, run);
        if (!_commands.TryAdd(name, command)) throw new InvalidOperationException($"the command {name} is taken by {_commands.GetValueOrDefault(name)?.Plugin}");
        Interlocked.Increment(ref _version);
        return new Subscription(() => _commands.TryRemove(new(name, command)));
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        servers.ForEachAsync(PollAsync, stoppingToken);

    private async Task PollAsync(GameServer server, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        var messages = new Dictionary<string, Task>(); // the last one about each player
        while (await timer.WaitForNextTickAsync(ct))
        {
            // Announced only once its map and slots are known.
            if (server.Health.IsStarting && server.StartStamp is null) continue;
            var reply = await server.Agent.SendAsync("events", ct);
            if (server.Health.Update(reply))
            {
                var down = server.Health.IsDown;
                if (down) { server.MarkDown(); LogDown(server); }
                else LogUp(server);
                await events.PublishAsync(down ? new ServerDown(server) : new ServerUp(server), ct);
            }
            if (reply is not AgentOk { Payload: var typed }) continue;

            await RegisterWithAsync(server, ct);
            while (server.LeftBehind.TryDequeue(out var player))
                if (!relay.Sessions.Any(s => s.Server == server && s.Identified && s.ConnectionId?.ToString(CultureInfo.InvariantCulture) == player)) await server.Agent.SendAsync("release", ct, player);

            // Not awaited: one player's slow command must not hold up everyone else's.
            foreach (var line in Encoding.Latin1.GetString(typed).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                // "> connection-id level": the server started another game while they were on their way in
                if (line.Split(' ', 3) is [">", var arriving, var level])
                {
                    if (long.TryParse(arriving, CultureInfo.InvariantCulture, out var id) && relay.Find(server, id) is { } session) await switcher.AnnounceMapAsync(session, level, ct);
                    continue;
                }
                // "@ connection-id-or-dash channel text" is from a script, "! connection-id all-or-team text" is chat
                if (line.Split(' ', 4) is [("@" or "!") and var mark, var about, var kind, var text])
                    messages[about] = PublishAsync(messages.GetValueOrDefault(about, Task.CompletedTask), server, about,
                        player => mark == "@" ? new ScriptMessage(server, player, kind, text) : new PlayerChat(player!, text, ToTeam: kind == "team"), ct);
                else _ = RunAsync(server, line.Split(' ', StringSplitOptions.RemoveEmptyEntries), ct);
            }
            foreach (var (about, last) in messages) if (last.IsCompleted) messages.Remove(about);
        }
    }

    private async Task PublishAsync(Task previous, GameServer server, string about, Func<Player?, NetworkEvent> create, CancellationToken ct)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Player? player = null;
        if (long.TryParse(about, CultureInfo.InvariantCulture, out var id))
        {
            // A script can greet someone before the proxy has noticed they are in.
            for (var i = 0; (player = relay.Find(server, id)?.Player) is null && i < 30; i++) await Task.Delay(100, ct);
            if (player is null) { LogMessageLost(server); return; }
        }
        await events.PublishAsync(create(player), ct);
    }

    /// <summary>A server forgets the commands when it restarts.</summary>
    private async Task RegisterWithAsync(GameServer server, CancellationToken ct)
    {
        if (server.StartStamp is not { } stamp || server.CommandsKnownTo == (stamp, _version)) return;
        var (version, complete) = (_version, true);
        foreach (var name in _commands.Keys)
            if (await server.Agent.SendAsync("register", ct, name.ToLowerInvariant()) is AgentError error) { complete = false; LogNotRegistered(name, server, error.Reason); }
        if (complete) server.CommandsKnownTo = (stamp, version);
    }

    private async Task RunAsync(GameServer server, string[] words, CancellationToken ct)
    {
        if (words is not [var connection, var name, .. var arguments]
            || !long.TryParse(connection, CultureInfo.InvariantCulture, out var id)) return;
        if (!_commands.TryGetValue(name, out var command))
        {
            // Servers only forget a command when they restart.
            await server.Agent.SendAsync("tell", ct, connection, "There is no such command any more."u8.ToArray());
            return;
        }
        if (relay.Find(server, id)?.Player is not { } player)
        {
            // Better than to leave them wondering. Such as while a game's own login service takes its time.
            LogStranger(name, server, connection);
            await server.Agent.SendAsync("tell", ct, connection, "The server does not know who you are yet. Try again in a moment."u8.ToArray());
            return;
        }
        LogCommand(player, name, string.Join(' ', arguments));
        if (command.Permission is { } needed && !player.HasPermission(needed))
        {
            await player.SendMessageAsync($"you are not allowed to use /{name.ToLowerInvariant()}", ct);
            return;
        }
        try { await command.Run(new CommandCall(player, name, arguments), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { LogFailed(e, command.Plugin, name); }
    }

    [GeneratedRegex("^[a-z0-9_]{1,32}$")]
    private static partial Regex ValidName { get; }

    [LoggerMessage(LogLevel.Information, "{Player} typed /{Command} {Arguments}")]
    private partial void LogCommand(Player player, string command, string arguments);
    [LoggerMessage(LogLevel.Warning, "/{Command} was typed on {Server} by {Connection}, who is not known")]
    private partial void LogStranger(string command, GameServer server, string connection);
    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to run /{Command}")]
    private partial void LogFailed(Exception exception, string plugin, string command);
    [LoggerMessage(LogLevel.Warning, "/{Command} could not be added on {Server}: {Reason}")]
    private partial void LogNotRegistered(string command, GameServer server, string reason);
    [LoggerMessage(LogLevel.Warning, "{Server} sent a message about someone who has gone")]
    private partial void LogMessageLost(GameServer server);
    [LoggerMessage(LogLevel.Warning, "{Server} is down")]
    private partial void LogDown(GameServer server);
    [LoggerMessage(LogLevel.Information, "{Server} is back")]
    private partial void LogUp(GameServer server);
}
