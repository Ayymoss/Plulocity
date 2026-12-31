using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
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
    private IDisposable? _hears;
    private readonly ConcurrentDictionary<string, string?> _points = new();

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    public override string Name => "ApiProbe";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        _log = context.Logger;
        var network = context.Network;
        network.Subscribe<NetworkEvent>(async (e, ct) =>
        {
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
                PlayerChat c => $"{c.Player.Name} team={c.ToTeam}{(c.WasMuted ? " muted" : "")} {c.Text}",
                PlayerLeft l => $"{l.Player.Name} {l.Reason}",
                RoundStarted r => $"{r.Server.Name} {r.Round}",
                PlayerRenamed r => $"{r.Before} is now {r.Player.Name}",
                _ => "",
            });
            if (e is PlayerMoving asked && asked.Player.Name == _refuse) asked.RefusedBecause = "refused by the test";

            if (e is ChoosingRescue rescue && _rescueTo is { } haven) rescue.To = network.FindServer(haven);

            // What a plugin that carries points between servers would do.
            if (_carry && e is PlayerMoving leaving) _points[leaving.Player.Id] = await leaving.Player.AskScriptsAsync("points_get", "", Patience, ct);
            if (_carry && e is PlayerMoved arrived && _points.TryRemove(arrived.Player.Id, out var points) && points is not null)
                await arrived.Player.SendToScriptsAsync("points_set", points, ct);

            // What a balancing plugin would do.
            if (e is MatchEnded { Server: var from } && _next is { } name && network.FindServer(name) is { } to)
                foreach (var player in from.Players) _ = player.MoveToAsync(to, cancellationToken: ct);
        });
        network.AddCommand("probe", "test tool", async (call, ct) =>
        {
            string answer;
            try { answer = await RunAsync(network, call.Arguments, call.Player, ct); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { answer = $"{e.GetType().Name}: {e.Message}"; }
            await call.ReplyAsync($"probe {(answer.Length > 700 ? answer[..700] : answer)}", ct);
        });
        // The same for a tool, for players who cannot read the answer here: "WHO what ...", where WHO is - for nobody.
        network.AddFunction("probe", async (sent, ct) =>
        {
            var words = Encoding.Latin1.GetString(sent.Span).Split(' ');
            return Encoding.UTF8.GetBytes(await RunAsync(network, words[1..], network.Players.FirstOrDefault(p => p.Name == words[0])!, ct));
        }, forTools: true);
        network.AddPermissionSource((player, permission) => permission != "probe.secret" ? null : _allowed == "crash" ? throw new InvalidOperationException("test") : player.Name == _allowed);
        network.AddCommand("secret", "needs permission", async (call, ct) => await call.ReplyAsync("probe secret ran", ct), "probe.secret");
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
                foreach (var text in new[] { odd, new string('x', 1000) }) await player.SendToScriptsAsync("probe", text, ct); // it comes back as an event, for players who cannot read the answer here
                return $"same={await player.AskScriptsAsync("ask", odd, Patience, ct) == odd} long={await player.AskScriptsAsync("ask", new string('x', 1000), Patience, ct) == new string('x', 1000)}";
            case ["asks"]:
                var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(n => player.AskScriptsAsync("ask", $"{n}", Patience, ct)));
                return $"asks={answers.Index().All(a => a.Item == $"{a.Index}")} server={await player.Server.AskScriptsAsync("ask", "all", Patience, ct)} nobody={await player.AskScriptsAsync("nobody", "", TimeSpan.FromSeconds(1), ct) ?? "none"}";
            case ["slow"]: // the script takes a second for each
                var late = await player.AskScriptsAsync("ask_slow", "one", TimeSpan.FromSeconds(0.5), ct);
                return $"slow={late ?? "none"} {await player.AskScriptsAsync("ask_slow", "two", Patience * 2, ct)} {await player.AskScriptsAsync("ask_slow", "three", Patience * 2, ct)}";
            case ["burst"]:
                for (var i = 0; i < 20; i++) await player.SendToScriptsAsync("probe", $"burst{i}", ct);
                return "sent 20";
            case ["flood"]:
                var accepted = 0;
                while (accepted < 100 && await player.SendToScriptsAsync("nobody_reads_this", "x", ct)) accepted++;
                return $"accepted={accepted}";
            case ["run", var name, .. var command]: return "run=" + (await network.FindServer(name)!.RunCommandAsync(string.Join(' ', command), wantsOutput: true, ct) switch
            {
                CommandRan ran => $"ran {ran.IsBrokenOff} {ran.Output?.ReplaceLineEndings(" ")}",
                CommandNotRun no => $"not {no.Reason}",
                CommandUnknown unknown => $"unknown {unknown.Reason}",
            });
            case ["leave-open", var name]: _ = network.FindServer(name)!.AskScriptsAsync("ask_open", "leave it", TimeSpan.FromMinutes(5), ct); return "opened";
            case ["ask-open", var name]: return $"open={await network.FindServer(name)!.AskScriptsAsync("ask_open", "answer", Patience, ct) ?? "none"}";
            case ["change", var name, .. var command]:
                var changing = network.FindServer(name)!;
                var next = network.WaitForAsync<MatchStarted>(m => m.Server == changing, TimeSpan.FromSeconds(80), ct);
                var early = changing.AskScriptsAsync("ask_early", "in time", TimeSpan.FromSeconds(80), ct);
                var outcome = await changing.RunCommandAsync(string.Join(' ', command), cancellationToken: ct);
                return $"early={await early ?? "none"} change={(outcome is CommandRan ? "ran" : "not")} started={await next is not null} map={changing.Map}";
            case ["ask-server", var name]: return $"server={await network.FindServer(name)!.AskScriptsAsync("ask", "all of it", Patience, ct)}";
            case ["dvar", var name, var dvar]: return $"dvar={await network.FindServer(name)!.GetDvarAsync(dvar, ct) ?? "none"}";
            case ["set", var name, var dvar, var value]: return $"set={await network.FindServer(name)!.SetDvarAsync(dvar, value, ct)}";
            case ["facts", var name]: return $"{network.FindServer(name)!.Address} {network.FindServer(name)!.AgentAddress} mod={network.FindServer(name)!.Mod} without={network.FindServer(name)!.IsWithoutAgent}";
            case ["say", .. var text]: return $"said={await player.SendMessageAsync(string.Join(' ', text), ct)}";
            case ["hear", var on]: _hears?.Dispose(); _hears = on == "on" ? network.Subscribe<GameLogged>(line => LogEvent("GameLogged", $"{line.Server.Name} {line.Line}")) : null; return $"hears {on}";
            case ["mute", var who, var on]: return $"muted={await network.Players.First(p => p.Name == who).SetMutedAsync(on == "on", ct) is MuteSet}";
            case ["kick", var who]: return $"kicked={await network.Players.First(p => p.Name == who).DisconnectAsync("test", ct)}";
            case ["server", var name, var channel]: return $"delivered={await network.FindServer(name)!.SendToScriptsAsync(channel, "to the server", ct)}";
            case ["points"]: return $"points={await player.AskScriptsAsync("points_get", "", Patience, ct)}";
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
            case ["take"]: return $"taken={Describe(await player.MoveToAsync(new(_reservation!), cancellationToken: ct))}";
            case ["refuse", var who]: _refuse = who; return $"refusing {who}";
            case ["group", var name, .. var members]:
                var group = network.Players.Where(p => members.Contains(p.Name));
                return "group=" + (await network.MoveGroupAsync(group, name == "reserved" ? new(_reservation!) : new(network.FindServer(name)!), ct) switch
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
