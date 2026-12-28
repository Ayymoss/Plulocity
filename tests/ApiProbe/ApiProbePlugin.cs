using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace ApiProbe;

/// <summary>Lets tests/integration/test_api.py use the plugin API from in game, and logs every event. For the test stack only.</summary>
public sealed partial class ApiProbePlugin : Plugin
{
    private ILogger _log = null!;
    private string? _next;
    private bool _carry;
    private string? _refuse, _rescueTo;
    private volatile string? _allowed;
    private IReservation? _reservation;
    private readonly ConcurrentDictionary<(string? Player, string Channel), TaskCompletionSource<string>> _waiting = new();
    private readonly ConcurrentDictionary<string, string?> _points = new();

    /// <summary>Sends a script something and waits for its answer. Null if none comes in time.</summary>
    private async Task<string?> AskAsync(IPlayer player, string channel, string text, string answerChannel, CancellationToken ct)
    {
        var answer = _waiting[(player.Id, answerChannel)] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!await player.SendToScriptsAsync(channel, text, ct)) return null;
        try { return await answer.Task.WaitAsync(TimeSpan.FromSeconds(2), ct); }
        catch (TimeoutException) { return null; }
    }

    public override string Name => "ApiProbe";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        _log = context.Logger;
        var network = context.Network;
        network.Subscribe<NetworkEvent>(async (e, ct) =>
        {
            if (e is ChoosingServer) return;
            LogEvent(e.GetType().Name, e switch
            {
                MatchStarted m => $"{m.Server.Name} over={m.Server.IsMatchOver}",
                MatchEnded m => $"{m.Server.Name} over={m.Server.IsMatchOver}",
                ServerAdded s => s.Server.Name,
                ServerRemoved s => s.Server.Name,
                ServerUp s => $"{s.Server.Name} slots={s.Server.Slots}",
                ServerDown s => s.Server.Name,
                PlayerMoved p => $"{p.Player.Name} {p.From.Name}->{p.To.Name}",
                ScriptMessage m => $"{m.Server.Name} {m.Player?.Name ?? "-"} {m.Channel} {m.Text}",
                PlayerChat c => $"{c.Player.Name} team={c.ToTeam} {c.Text}",
                RoundStarted r => $"{r.Server.Name} {r.Round}",
                PlayerRenamed r => $"{r.Before} is now {r.Player.Name}",
                _ => "",
            });
            if (e is ScriptMessage { Player: var about, Channel: var channel, Text: var said } && _waiting.TryRemove((about?.Id, channel), out var waiting)) waiting.TrySetResult(said);

            if (e is PlayerMoving asked && asked.Player.Name == _refuse) asked.RefusedBecause = "refused by the test";

            if (e is ChoosingRescue rescue && _rescueTo is { } haven) rescue.To = network.FindServer(haven);

            // What a plugin that carries points between servers would do.
            if (_carry && e is PlayerMoving leaving) _points[leaving.Player.Id] = await AskAsync(leaving.Player, "points_get", "1", "points", ct);
            if (_carry && e is PlayerMoved arrived && _points.TryRemove(arrived.Player.Id, out var points) && points is not null)
                await arrived.Player.SendToScriptsAsync("points_set", points, ct);

            // What a balancing plugin would do.
            if (e is MatchEnded { Server: var from } && _next is { } name && network.FindServer(name) is { } to)
                foreach (var player in from.Players) _ = player.MoveToAsync(to, CancellationToken.None);
        });
        network.RegisterCommand("probe", "test tool", async (call, ct) =>
        {
            string answer;
            try { answer = await RunAsync(network, call.Arguments, call.Player, ct); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { answer = $"{e.GetType().Name}: {e.Message}"; }
            await call.ReplyAsync($"probe {answer}", ct);
        });
        network.AddPermissionSource((player, permission) => permission != "probe.secret" ? null : _allowed == "crash" ? throw new InvalidOperationException("test") : player.Name == _allowed);
        network.RegisterCommand("secret", "needs permission", async (call, ct) => await call.ReplyAsync("probe secret ran", ct), "probe.secret");
        return ValueTask.CompletedTask;
    }

    private async Task<string> RunAsync(INetwork network, IReadOnlyList<string> words, IPlayer player, CancellationToken ct)
    {
        switch (words.ToArray())
        {
            case ["add", var name, var game, var agent]:
                var added = await network.AddServerAsync(name, IPEndPoint.Parse(game), IPEndPoint.Parse(agent), cancellationToken: ct);
                return $"added {added.Name} online={added.IsOnline}";
            case ["remove", var name]: return $"removed={await network.RemoveServerAsync(network.FindServer(name)!, cancellationToken: ct)}";
            case ["open", var name]: network.FindServer(name)!.IsOpen = true; return "opened";
            case ["close", var name]: network.FindServer(name)!.IsOpen = false; return "closed";
            case ["next", var name]: _next = name == "none" ? null : name; return "next set";
            case ["echo"]:
                const string odd = "{\"a\": \"b\\c\", \"n\": [1, 2]}  two  spaces ; %s ^1é";
                return $"same={await AskAsync(player, "probe", odd, "echo", ct) == odd} long={await AskAsync(player, "probe", new string('x', 1000), "echo", ct) == new string('x', 1000)}";
            case ["burst"]:
                for (var i = 0; i < 20; i++) await player.SendToScriptsAsync("probe", $"burst{i}", ct);
                return "sent 20";
            case ["flood"]:
                var accepted = 0;
                while (accepted < 100 && await player.SendToScriptsAsync("nobody_reads_this", "x", ct)) accepted++;
                return $"accepted={accepted}";
            case ["server", var name, var channel]: return $"delivered={await network.FindServer(name)!.SendToScriptsAsync(channel, "to the server", ct)}";
            case ["points"]: return $"points={await AskAsync(player, "points_get", "1", "points", ct)}";
            case ["add"]: return $"delivered={await player.SendToScriptsAsync("points_add", "1", ct)}";
            case ["carry", var on]: _carry = on == "on"; return $"carry={_carry}";
            case ["free", .. var names]: return "free=" + string.Join(',', names.Select(n => network.FindServer(n)!.FreeSlots));
            case ["reserve", var name, var slots, var seconds]:
                _reservation = network.FindServer(name)!.Reserve(int.Parse(slots, CultureInfo.InvariantCulture), TimeSpan.FromSeconds(int.Parse(seconds, CultureInfo.InvariantCulture)));
                return $"reserved={_reservation?.Left.ToString(CultureInfo.InvariantCulture) ?? "none"}";
            case ["allow", var who]: _allowed = who; return $"allowed {who}";
            case ["may", var what]: return $"may={player.HasPermission(what)} otherwise={player.HasPermission(what, true)}";
            case ["rescue", var name]: _rescueTo = name == "none" ? null : name; return "rescue set";
            case ["bots", var name]: return $"bots={network.FindServer(name)!.Bots} free={network.FindServer(name)!.FreeSlots} players={network.FindServer(name)!.Players.Count}";
            case ["left"]: return $"left={_reservation?.Left}";
            case ["dispose"]: _reservation?.Dispose(); return "disposed";
            case ["take"]: return $"taken={Describe(await player.MoveToAsync(_reservation!, ct))}";
            case ["refuse", var who]: _refuse = who; return $"refusing {who}";
            case ["group", var name, .. var members]:
                var group = network.Players.Where(p => members.Contains(p.Name));
                return "group=" + (await (name == "reserved" ? network.MoveGroupAsync(group, _reservation!, ct) : network.MoveGroupAsync(group, network.FindServer(name)!, ct)) switch
                {
                    Moved => "moved",
                    NotMoved no => $"nobody: {no.Reason}",
                    PartlyMoved partly => $"partly, not {string.Join(' ', partly.NotMoved.Select(p => $"{p.Key.Name}: {p.Value.Reason}"))}",
                });
            case ["servers"]: return string.Join(' ', network.Servers.Select(s => $"{s.Name}:{(s.IsOnline ? "up" : "down")}:{s.Slots}:{s.Players.Count}"));
            default: return "what?";
        }
    }

    private static string Describe(MoveResult result) => result switch { Moved => "moved", NotMoved no => no.Reason };

    [LoggerMessage(LogLevel.Information, "EVENT {Event} {Detail}")]
    private partial void LogEvent(string @event, string detail);
}
