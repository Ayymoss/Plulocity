using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;

namespace Plulocity.Core.Plugins;

/// <summary>Runs the commands that players type, and passes on what else a server's agent has for plugins: chat, messages of scripts and the log.</summary>
internal sealed partial class Commands(Relay relay, ServerRegistry servers, Switcher switcher, EventBus events, ILogger<Commands> log) : BackgroundService
{
    /// <summary>What stands in front of the proxy's own commands, in place of a plugin.</summary>
    public const string OfTheProxy = "Plulocity";

    private sealed record Command(CommandInfo Info, Func<CommandCall, CancellationToken, ValueTask> Run);
    private readonly Lock _lock = new();
    private volatile Command[] _commands = []; // in the order they came, as the first of a name has it
    private int _version; // servers are told again when it changes

    public IReadOnlyCollection<CommandInfo> All => [.. _commands.Select(c => c.Info).OrderBy(c => c.Name, StringComparer.Ordinal).ThenBy(c => c.Plugin, StringComparer.Ordinal)];

    /// <summary>Adds a command. Dispose the result to remove it.</summary>
    public IDisposable Register(CommandInfo info, Func<CommandCall, CancellationToken, ValueTask> run)
    {
        if (!ValidName.IsMatch(info.Name)) throw new ArgumentException("use 1 to 32 lower case letters, digits and underscores", nameof(info));
        var command = new Command(info, run);
        lock (_lock)
        {
            if (Find(info.FullName) is not null) throw new InvalidOperationException($"{info.Plugin} has a command {info.Name} already");
            if (Find(info.Name) is { } other) LogSameName(info.Plugin, info.Name, other.Info.Plugin, info.FullName);
            _commands = [.. _commands, command];
            _version++;
        }
        return new Subscription(() => { lock (_lock) _commands = [.. _commands.Where(c => c != command)]; }); // servers go on passing it to the proxy until they restart
    }

    /// <summary>By its name, or with its plugin's in front.</summary>
    private Command? Find(string name) => _commands.FirstOrDefault(c => c.Info.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || c.Info.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Together.RunAsync(servers.ForEachAsync(log, ListenAsync, stoppingToken), servers.ForEachAsync(log, ReadLogAsync, stoppingToken));

    /// <summary>Takes what players type, and what scripts send.</summary>
    private async Task ListenAsync(GameServer server, CancellationToken ct)
    {
        var messages = new Dictionary<long, Task>(); // the last one about each player
        var running = new Backlog();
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
                    if (running.TryBegin()) _ = running.UntilAsync(Steady.TryAsync(log, () => RunAsync(server, typed.Client, Text(typed.Text).Trim(' '), ct), ct));
                    break;
            }
        }

        void Publish(long? about, Func<Player?, NetworkEvent> create)
        {
            const long WholeServer = long.MinValue;
            foreach (var (whom, last) in messages) if (last.IsCompleted) messages.Remove(whom);
            // Far more than people can type. If plugins do not keep up with that, some have to go.
            if (events.IsBehind(server) || !running.TryBegin()) return;
            messages[about ?? WholeServer] = running.UntilAsync(PublishAsync(messages.GetValueOrDefault(about ?? WholeServer, Task.CompletedTask), server, about, create, ct));
        }
    }

    /// <summary>How much a server has brought about that is not done yet.</summary>
    private sealed class Backlog
    {
        private const int Most = 2000;
        private int _count;
        public bool TryBegin()
        {
            if (Interlocked.Increment(ref _count) <= Most) return true;
            Interlocked.Decrement(ref _count);
            return false;
        }
        public async Task UntilAsync(Task done)
        {
            try { await done; }
            finally { Interlocked.Decrement(ref _count); }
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
            if (player is null) { if (server.MayLog(log)) LogMessageLost(server); return; }
        }
        if (!events.IsBehind(player?.Id ?? (object)server)) events.Post(player?.Id ?? (object)server, create(player), ct);
    }

    /// <summary>A server forgets the commands when it restarts.</summary>
    public async Task RegisterWithAsync(GameServer server, CancellationToken ct)
    {
        if (server.StartStamp is not { } stamp || server.CommandsKnownTo == (stamp, _version)) return;
        var (version, complete) = (_version, true);
        foreach (var name in _commands.SelectMany(c => (string[])[c.Info.Name, c.Info.FullName]).Distinct())
        {
            if (await server.Link.SendAsync("register", ct, name) is not AgentError error) continue;
            if (error.Kind == AgentFailure.Refused && name.Contains(':', StringComparison.Ordinal)) continue; // an older agent, which only knows the short ones
            complete = false;
            LogNotRegistered(name, server, error.Reason);
        }
        if (complete) server.CommandsKnownTo = (stamp, version);
    }

    private async Task RunAsync(GameServer server, long id, string line, CancellationToken ct)
    {
        if (line.Length == 0) return;
        var end = line.IndexOf(' ', StringComparison.Ordinal);
        var (name, text) = end < 0 ? (line, "") : (line[..end], line[end..].TrimStart(' '));
        var connection = id.ToString(CultureInfo.InvariantCulture);
        if (Find(name) is not { } command)
        {
            await server.Link.SendAsync("tell", ct, connection, Encoding.Latin1.GetBytes($"there is no command /{name}. Type /help to see those there are"));
            return;
        }
        if (relay.Find(server, id)?.Player is not { } player)
        {
            // Better than to leave them wondering. Such as while a game's own login service takes its time.
            if (server.MayLog(log)) LogStranger(name, server, connection);
            await server.Link.SendAsync("tell", ct, connection, "The server does not know who you are yet. Try again in a moment."u8.ToArray());
            return;
        }
        var mayRun = command.Info.Permission is not { } needed || player.HasPermission(needed);
        // What somebody with rights does is always in there, however much others type.
        if (command.Info.Permission is not null && mayRun || server.MayLog(log)) LogCommand(player, name, text);
        if (!mayRun)
        {
            await player.SendMessageAsync($"you are not allowed to use /{name.ToLowerInvariant()}", ct);
            return;
        }
        try { await command.Run(new CommandCall(player, name, text.Split(' ', StringSplitOptions.RemoveEmptyEntries), text), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { LogFailed(e, command.Info.Plugin, name); }
    }

    [GeneratedRegex("^[a-z0-9_]{1,32}\\z")]
    private static partial Regex ValidName { get; }

    [LoggerMessage(LogLevel.Information, "{Plugin} has a command {Command}, and so has {Other}, which came first. It is typed as /{FullName}")]
    private partial void LogSameName(string plugin, string command, string other, string fullName);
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
}
