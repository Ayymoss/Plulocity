using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;

namespace Plulocity.Core.Admin;

/// <summary>
/// Presents the whole network to admin tools such as IW4MAdmin as one server:
/// one RCON address, one game log, and a slot per player that stays theirs as they move.
/// For networks where players think of it as one place. Otherwise point tools at each server.
/// </summary>
internal sealed partial class AdminView(
    IGame game, NetworkConfig config, ServerRegistry servers, Roster roster, Listing listing, ViewDetails details, EventBus events, ILogger<AdminView> log) : BackgroundService
{
    private static readonly TimeSpan LockOut = TimeSpan.FromSeconds(1);
    private const int LongestChallenge = 128;

    private readonly ConcurrentDictionary<int, Player> _bySlot = new();
    private readonly Lock _slots = new(), _file = new();
    private StreamWriter? _log;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (config.AdminView is not { } view) return;
        if (Environment.GetEnvironmentVariable(config.PasswordVariable) is not { Length: > 0 } password)
        {
            LogNoPassword(config.PasswordVariable);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(config.AdminLog)!);
        await using var file = new StreamWriter(new FileStream(config.AdminLog, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.Latin1) { AutoFlush = true };
        // Tools ask how big the network is once, when they start. So there is no view until a server has answered.
        while (Slots == 0) await Task.Delay(100, stoppingToken);
        _log = file;
        _remembered = StateFile.Load<Dictionary<string, Remembered>>(StatePath) ?? [];
        if (_remembered.Count == 0)
            WriteLog(game.Admin.LogStart(Describe()));

        // Before plugins, whose names sort after nothing.
        using var joined = events.Subscribe<PlayerJoined>("", (e, _) => { Join((Player)e.Player); return ValueTask.CompletedTask; });
        using var restored = events.Subscribe<PlayerRestored>("", (e, _) => { Join((Player)e.Player); return ValueTask.CompletedTask; });
        using var moved = events.Subscribe<PlayerMoved>("", (e, _) => { details.Note(e); return ValueTask.CompletedTask; });
        using var left = events.Subscribe<PlayerLeft>("", (e, _) => { Leave((Player)e.Player); return ValueTask.CompletedTask; });
        foreach (var player in roster.Players) Join(player);

        await Together.RunAsync(ListenAsync(view, Encoding.UTF8.GetBytes(password), stoppingToken), ForgetAbsentAsync(stoppingToken), servers.ForEachAsync(FollowLogAsync, stoppingToken));
    }

    private AdminNetwork Describe() => new(config.PublicName, Word(listing.Map), Word(listing.Mode), Slots, Path.GetFileName(config.AdminLog),
        [.. _bySlot.OrderBy(p => p.Key).Select(p => new AdminPlayer(p.Key, p.Value.Id, p.Value.Name, p.Value.Score, p.Value.Ping, p.Value.Session.Client, p.Value.Session.ConnectionId ?? 0))]);

    private int Slots => servers.All.Where(s => s.TakesPlayers).Sum(s => s.Slots);

    // Tools expect these to look like the game's own internal names. There is no one map, unless a plugin says so.
    private static string Word(string? text) => string.Concat((text ?? "network").ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));

    // ---- slots ----

    /// <summary>Slots from before the proxy restarted, so admin tools do not notice that it did.</summary>
    private sealed record Remembered(int Slot, string Name);
    private Dictionary<string, Remembered> _remembered = [];
    private string StatePath => config.StatePath("admin-view.json");

    private void Join(Player player)
    {
        lock (_slots)
        {
            if (_bySlot.Values.Contains(player)) return;
            var known = _remembered.Remove(player.Id, out var before);
            var slot = known ? before!.Slot : 0;
            while (_bySlot.ContainsKey(slot) || _remembered.Values.Any(r => r.Slot == slot)) slot++;
            _bySlot[slot] = player;
            SaveSlots();
            if (!known) WriteLog(game.Admin.LogJoined(slot, player.Id, player.Name));
        }
    }

    private void Leave(Player player)
    {
        lock (_slots)
        {
            if (_bySlot.Where(p => p.Value == player).Select(p => (int?)p.Key).FirstOrDefault() is not { } slot) return;
            _bySlot.TryRemove(slot, out _);
            SaveSlots();
            WriteLog(game.Admin.LogLeft(slot, player.Id, player.Name));
        }
    }

    private void SaveSlots()
    {
        var all = new Dictionary<string, Remembered>(_remembered);
        foreach (var (slot, player) in _bySlot) all[player.Id] = new Remembered(slot, player.Name);
        StateFile.Save(StatePath, all);
    }

    /// <summary>Those who were on before a restart and did not come back with it have left.</summary>
    private async Task ForgetAbsentAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        lock (_slots)
        {
            if (_remembered.Count == 0) return;
            foreach (var (id, was) in _remembered) WriteLog(game.Admin.LogLeft(was.Slot, id, was.Name));
            _remembered.Clear();
            SaveSlots();
        }
    }

    private int? SlotOf(string id) => _bySlot.Where(p => p.Value.Id == id).Select(p => (int?)p.Key).FirstOrDefault();

    // ---- game log ----

    /// <summary>Copies one server's log lines into the shared log, with network slots.</summary>
    private async Task FollowLogAsync(GameServer server, CancellationToken ct)
    {
        var (position, stamp, rest) = ("-1", server.StartStamp, "");
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (await timer.WaitForNextTickAsync(ct))
        {
            // A restarted server begins a new log position.
            if (stamp != server.StartStamp) (position, stamp, rest) = ("-1", server.StartStamp, "");
            if (server.Health.IsDown || await server.Agent.SendAsync("log", ct, position) is not AgentOk read) continue;
            position = read.Text;
            var lines = (rest + Encoding.Latin1.GetString(read.Payload)).Split('\n');
            rest = lines[^1];
            foreach (var line in lines.SkipLast(1))
                if (game.Admin.Translate(line.TrimEnd('\r'), SlotOf) is { } translated) WriteLog(translated);
        }
    }

    private void WriteLog(string text)
    {
        lock (_file) _log?.Write($"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} {text}\n");
    }

    // ---- RCON ----

    private async Task ListenAsync(IPEndPoint view, byte[] password, CancellationToken ct)
    {
        using var udp = new UdpClient(view);
        LogListening(view);
        var refused = new Dictionary<IPAddress, DateTimeOffset>();
        var warned = long.MinValue / 2;
        while (true)
        {
            UdpReceiveResult request;
            try { request = await udp.ReceiveAsync(ct); }
            catch (SocketException) { continue; }
            switch (game.Admin.Read(request.Buffer))
            {
                case InfoRequest { Challenge.Length: <= LongestChallenge } info:
                    Send(game.Admin.Info(info, Describe()), request.RemoteEndPoint);
                    break;
                case AdminRequest admin:
                    var from = request.RemoteEndPoint.Address;
                    if (refused.TryGetValue(from, out var since) && DateTimeOffset.UtcNow - since < LockOut) break;
                    IReadOnlyList<string> reply;
                    if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(admin.Password), password)) reply = await RunAsync(admin.Command, ct);
                    else
                    {
                        if (refused.Count > 1000) refused.Clear();
                        refused[from] = DateTimeOffset.UtcNow;
                        if (Environment.TickCount64 - warned > LockOut.TotalMilliseconds)
                        {
                            warned = Environment.TickCount64;
                            LogRefused(from);
                        }
                        reply = [game.Admin.WrongPassword];
                    }
                    foreach (var piece in reply.SelectMany(game.Admin.Reply)) Send(piece, request.RemoteEndPoint);
                    break;
            }
        }

        void Send(byte[] packet, IPEndPoint to)
        {
            try { udp.Send(packet, to); }
            catch (SocketException) { } // whatever address they made up, nothing can be sent there
        }
    }

    private async Task<IReadOnlyList<string>> RunAsync(string text, CancellationToken ct) =>
        await details.AnswerAsync(text, _bySlot, ct) ?? [await RunAsGameAsync(text, ct)];

    private async Task<string> RunAsGameAsync(string text, CancellationToken ct)
    {
        var network = Describe();
        switch (game.Admin.Parse(text, network))
        {
            case ShowStatus: return ViewDetails.Mark(game.Admin.Status(network));
            case AnswerWith answer: return answer.Text;
            case SayToAll say:
                await Task.WhenAll(_bySlot.Values.Select(p => p.SendMessageAsync(say.Text, ct)));
                return "";
            case SayTo tell:
                return Find(tell.Slot) is not { } listener ? NoClient(tell.Slot) : await listener.SendMessageAsync(tell.Text, ct) ? "" : "Client is not ready\n";
            case Kick kick:
                if (Find(kick.Slot) is not { } target) return NoClient(kick.Slot);
                LogKick(target);
                return await target.DisconnectAsync(kick.Reason ?? "Player kicked", ct) ? "" : "Could not be kicked\n";
            default: return "Not possible for the whole network, only on one of its servers\n";
        }
    }

    private Player? Find(string slot) => int.TryParse(slot, CultureInfo.InvariantCulture, out var number) ? _bySlot.GetValueOrDefault(number) : null;
    private static string NoClient(string slot) => $"Client {slot} is not active\n";

    [LoggerMessage(LogLevel.Information, "admin view of the whole network on {Address}")]
    private partial void LogListening(IPEndPoint address);
    [LoggerMessage(LogLevel.Error, "there is no admin view, because {Variable} is not set")]
    private partial void LogNoPassword(string variable);
    [LoggerMessage(LogLevel.Warning, "admin view: wrong password from {Address}")]
    private partial void LogRefused(IPAddress address);
    [LoggerMessage(LogLevel.Information, "admin view: kicking {Player}")]
    private partial void LogKick(Player player);
}
