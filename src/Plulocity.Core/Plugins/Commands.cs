using System.Collections.Concurrent;
using System.Globalization;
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
        return new Subscription(() => _commands.TryRemove(new(name, command))); // servers go on passing it to the proxy until they restart
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Together.RunAsync(servers.ForEachAsync(WatchAsync, stoppingToken), servers.ForEachAsync(ListenAsync, stoppingToken), servers.ForEachAsync(ReadLogAsync, stoppingToken));

    private async Task WatchAsync(GameServer server, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (server.Health.Update(server.Link.Delay))
            {
                var down = server.Health.IsDown;
                if (down) { server.MarkDown(); LogDown(server); }
                else LogUp(server);
                events.Post(server, down ? new ServerDown(server) : new ServerUp(server), ct);
            }
            if (server.Health.IsDown || server.CurrentStart is null) continue;
            await RegisterWithAsync(server, ct);
            foreach (var player in server.LeftBehind.Players)
            {
                var isBack = relay.Known.On(server).Any(s => s.Identified && s.ConnectionId?.ToString(CultureInfo.InvariantCulture) == player);
                // Until they are gone: it says no while it loads a map, and the connection for this can come back a moment
                // later than the one that says the server is up.
                if (isBack) server.LeftBehind.Remove(player);
                else if (!await server.LeftBehind.ReleaseAsync(player, async () => await server.Link.SendAsync("release", ct, player) is AgentOk or AgentError { Reason: "no such client" })) break;
            }
        }
    }

    /// <summary>Takes what players type, and what scripts send.</summary>
    private async Task ListenAsync(GameServer server, CancellationToken ct)
    {
        var messages = new Dictionary<long, Task>(); // the last one about each player
        await foreach (var message in server.Link.ForProxy.Reader.ReadAllAsync(ct))
        {
            if (message.Type == "script")
            {
                var sent = Contract.ScriptMessage.Parser.ParseFrom(message.Body);
                Publish(sent.Connection == 0 ? null : sent.Client, player => new ScriptMessage(server, player, sent.Channel, Text(sent.Text)));
                continue;
            }
            if (message.Type == "proxy.answer") { server.Questions.Take(Contract.Answered.Parser.ParseFrom(message.Body)); continue; }
            var typed = Contract.Typed.Parser.ParseFrom(message.Body);
            switch (message.Type)
            {
                // Another game started while they were on their way in.
                case "proxy.level":
                    if (relay.Find(server, typed.Client) is { } session) await switcher.AnnounceMapAsync(session, Text(typed.Text), ct);
                    break;
                case "proxy.chat":
                    Publish(typed.Client, player => new PlayerChat(player!, Text(typed.Text), typed.ToTeam, typed.Withheld));
                    break;
                // Not awaited: one player's slow command must not hold up everyone else's.
                case "proxy.typed":
                    _ = RunAsync(server, typed.Client, Text(typed.Text).Trim(' '), ct);
                    break;
            }
        }

        void Publish(long? about, Func<Player?, NetworkEvent> create)
        {
            const long WholeServer = long.MinValue;
            foreach (var (whom, last) in messages) if (last.IsCompleted) messages.Remove(whom);
            messages[about ?? WholeServer] = PublishAsync(messages.GetValueOrDefault(about ?? WholeServer, Task.CompletedTask), server, about, create, ct);
        }
    }

    private static string Text(Google.Protobuf.ByteString text) => GameText.From(text.Span);

    /// <summary>Apart, as there are many, and a plugin that is slow with them is not to hold up the rest.</summary>
    private async Task ReadLogAsync(GameServer server, CancellationToken ct)
    {
        server.Link.WantsLog = events.IsHeard<GameLogged>;
        await foreach (var message in server.Link.Log.Reader.ReadAllAsync(ct))
            await events.PublishAsync(new GameLogged(server, Text(Contract.LogLine.Parser.ParseFrom(message.Body).Line)), ct);
    }

    /// <summary>In order for each player, and without holding up the others.</summary>
    private async Task PublishAsync(Task before, GameServer server, long? about, Func<Player?, NetworkEvent> create, CancellationToken ct)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Player? player = null;
        if (about is { } id)
        {
            // A script can greet someone before the proxy has noticed they are in.
            for (var i = 0; (player = relay.Find(server, id)?.Player) is null && i < 30; i++) await Task.Delay(100, ct);
            if (player is null) { LogMessageLost(server); return; }
        }
        events.Post(player?.Id ?? (object)server, create(player), ct);
    }

    /// <summary>A server forgets the commands when it restarts.</summary>
    private async Task RegisterWithAsync(GameServer server, CancellationToken ct)
    {
        if (server.StartStamp is not { } stamp || server.CommandsKnownTo == (stamp, _version)) return;
        var (version, complete) = (_version, true);
        foreach (var name in _commands.Keys)
            if (await server.Link.SendAsync("register", ct, name.ToLowerInvariant()) is AgentError error) { complete = false; LogNotRegistered(name, server, error.Reason); }
        if (complete) server.CommandsKnownTo = (stamp, version);
    }

    private async Task RunAsync(GameServer server, long id, string line, CancellationToken ct)
    {
        if (line.Length == 0) return;
        var end = line.IndexOf(' ', StringComparison.Ordinal);
        var (name, text) = end < 0 ? (line, "") : (line[..end], line[end..].TrimStart(' '));
        var connection = id.ToString(CultureInfo.InvariantCulture);
        if (!_commands.TryGetValue(name, out var command))
        {
            // Servers only forget a command when they restart.
            await server.Link.SendAsync("tell", ct, connection, "There is no such command any more."u8.ToArray());
            return;
        }
        if (relay.Find(server, id)?.Player is not { } player)
        {
            // Better than to leave them wondering. Such as while a game's own login service takes its time.
            LogStranger(name, server, connection);
            await server.Link.SendAsync("tell", ct, connection, "The server does not know who you are yet. Try again in a moment."u8.ToArray());
            return;
        }
        LogCommand(player, name, text);
        if (command.Permission is { } needed && !player.HasPermission(needed))
        {
            await player.SendMessageAsync($"you are not allowed to use /{name.ToLowerInvariant()}", ct);
            return;
        }
        try { await command.Run(new CommandCall(player, name, text.Split(' ', StringSplitOptions.RemoveEmptyEntries), text), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { LogFailed(e, command.Plugin, name); }
    }

    [GeneratedRegex("^[a-z0-9_]{1,32}\\z")]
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
