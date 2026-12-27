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
    IGame game, NetworkConfig config, ServerRegistry servers, Roster roster, Listing listing, ViewDetails details, NetworkLog written, EventBus events, ILogger<AdminView> log) : BackgroundService
{
    private static readonly TimeSpan LockOut = TimeSpan.FromSeconds(1);
    private const int LongestChallenge = 128;

    private Slots _slots = new(new Dictionary<string, Slots.Remembered>());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (config.AdminView is not { } view) return;
        if (Environment.GetEnvironmentVariable(config.PasswordVariable) is not { Length: > 0 } password)
        {
            LogNoPassword(config.PasswordVariable);
            return;
        }
        // Tools ask how big the network is once, when they start. So there is no view until a server has answered.
        while (Size == 0) await Task.Delay(100, stoppingToken);
        var before = StateFile.Load<Dictionary<string, Slots.Remembered>>(StatePath) ?? [];
        _slots = new(before);
        if (before.Count == 0)
            WriteLog(game.Admin.LogStart(Describe()));

        // Before plugins, whose names sort after nothing.
        using var joined = events.Subscribe<PlayerJoined>("", (e, _) => { Join((Player)e.Player); return ValueTask.CompletedTask; });
        using var restored = events.Subscribe<PlayerRestored>("", (e, _) => { Join((Player)e.Player); return ValueTask.CompletedTask; });
        using var moved = events.Subscribe<PlayerMoved>("", (e, _) => { details.Note(e); return ValueTask.CompletedTask; });
        using var left = events.Subscribe<PlayerLeft>("", (e, _) => { Leave((Player)e.Player); return ValueTask.CompletedTask; });
        foreach (var player in roster.Players) Join(player);

        // After a crash it is not known which lines were passed on, and twice is worse than not at all.
        _logsAt = new(StateFile.Load<Dictionary<string, string>>(LogsPath) ?? []);
        if (File.Exists(LogsPath)) File.Delete(LogsPath);
        try { await Together.RunAsync(ListenAsync(view, Encoding.UTF8.GetBytes(password), stoppingToken), ForgetAbsentAsync(stoppingToken), SaveSlotsAsync(stoppingToken), servers.ForEachAsync(FollowLogAsync, stoppingToken)); }
        finally { StateFile.Save(LogsPath, new Dictionary<string, string>(_logsAt)); }
    }

    private AdminNetwork Describe() => new(config.PublicName, Word(listing.Map), Word(listing.Mode), Size,
        [.. _slots.Players.OrderBy(p => p.Key).Select(p => new AdminPlayer(p.Key, p.Value.Id, p.Value.Name, p.Value.Score, p.Value.Ping, p.Value.Session.Client, p.Value.Session.ConnectionId ?? 0))]);

    private int Size => servers.All.Where(s => s.TakesPlayers).Sum(s => s.Slots);

    // Tools expect these to look like the game's own internal names. There is no one map, unless a plugin says so.
    private static string Word(string? text) => string.Concat((text ?? "network").ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));

    // ---- slots ----

    private readonly SemaphoreSlim _changed = new(0, 1);
    private string StatePath => config.StatePath("admin-view.json");

    private void Join(Player player)
    {
        if (_slots.Add(player, slot => WriteLog(game.Admin.LogJoined(slot, player.Id, player.Name))) is not null) NoteChange();
    }

    private void Leave(Player player)
    {
        if (_slots.Remove(player, slot => WriteLog(game.Admin.LogLeft(slot, player.Id, player.Name)))) NoteChange();
    }

    private void NoteChange()
    {
        try { _changed.Release(); }
        catch (SemaphoreFullException) { } // about to be saved anyway
    }

    /// <summary>Saves who has which slot at once, but not for each of thousands who arrive together.</summary>
    private async Task SaveSlotsAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await _changed.WaitAsync(ct);
                Save();
                await Task.Delay(TimeSpan.FromMilliseconds(200), ct);
            }
        }
        finally { Save(); }

        void Save()
        {
            try { StateFile.Save(StatePath, _slots.ToRemember()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LogNotSaved(e.Message); }
        }
    }

    /// <summary>Those who were on before a restart and did not come back with it have left.</summary>
    private async Task ForgetAbsentAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        if (_slots.Forget((slot, id, name) => WriteLog(game.Admin.LogLeft(slot, id, name)))) NoteChange();
    }

    // ---- game log ----

    /// <summary>Where each server's log was, so that a restart of the proxy loses nothing.</summary>
    private ConcurrentDictionary<string, string> _logsAt = [];
    private string LogsPath => config.StatePath("logs.json");

    /// <summary>Copies one server's log lines into the shared log, with network slots.</summary>
    private async Task FollowLogAsync(GameServer server, CancellationToken ct)
    {
        await foreach (var part in GameLog.FollowAsync(server, _logsAt.GetValueOrDefault(server.Name, GameLog.FromNow), log, ct))
        {
            foreach (var line in Encoding.Latin1.GetString(part.Text).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                if (game.Admin.Translate(line.TrimEnd('\r'), _slots.Of) is { } translated) WriteLog(translated);
            _logsAt[server.Name] = part.Next;
        }
    }

    private void WriteLog(string text) => written.Write($"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} {text}");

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
        await details.AnswerAsync(text, _slots.Players, ct) ?? [await RunAsGameAsync(text, ct)];

    private async Task<string> RunAsGameAsync(string text, CancellationToken ct)
    {
        var network = Describe();
        switch (game.Admin.Parse(text, network))
        {
            case ShowStatus: return ViewDetails.Mark(game.Admin.Status(network));
            case AnswerWith answer: return answer.Text;
            case SayToAll say:
                await Task.WhenAll(_slots.Players.Values.Select(p => p.SendMessageAsync(say.Text, ct)));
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

    private Player? Find(string slot) => int.TryParse(slot, CultureInfo.InvariantCulture, out var number) ? _slots.Players.GetValueOrDefault(number) : null;
    private static string NoClient(string slot) => $"Client {slot} is not active\n";

    [LoggerMessage(LogLevel.Information, "admin view of the whole network on {Address}")]
    private partial void LogListening(IPEndPoint address);
    [LoggerMessage(LogLevel.Warning, "who has which slot could not be saved, so admin tools will notice the next restart: {Reason}")]
    private partial void LogNotSaved(string reason);
    [LoggerMessage(LogLevel.Error, "there is no admin view, because {Variable} is not set")]
    private partial void LogNoPassword(string variable);
    [LoggerMessage(LogLevel.Warning, "admin view: wrong password from {Address}")]
    private partial void LogRefused(IPAddress address);
    [LoggerMessage(LogLevel.Information, "admin view: kicking {Player}")]
    private partial void LogKick(Player player);
}
