using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api;

namespace Plulocity.Proxy;

/// <summary>
/// Presents the whole network to admin tools such as IW4MAdmin as one World at War server:
/// one RCON address, one game log, and a slot per player that stays theirs as they move.
/// For networks where players think of it as one place. Otherwise point tools at each server.
/// </summary>
internal sealed partial class AdminView(
    ProxyConfig config, ServerRegistry servers, Roster roster, Listing listing, EventBus events, ILogger<AdminView> log) : BackgroundService
{
    private static readonly TimeSpan LockOut = TimeSpan.FromSeconds(1);

    private readonly ConcurrentDictionary<int, Player> _bySlot = new();
    private readonly Lock _slots = new(), _file = new();
    private StreamWriter? _log;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (config.AdminView is not { } view) return;
        var password = Environment.GetEnvironmentVariable("PLULOCITY_ADMIN_PASSWORD") is { Length: > 0 } value
            ? Encoding.UTF8.GetBytes(value) : throw new InvalidOperationException("adminView needs PLULOCITY_ADMIN_PASSWORD");

        await using var file = new StreamWriter(new FileStream(view.Log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.Latin1) { AutoFlush = true };
        // The first thing in the log says how big the network is, so give the servers a moment to answer.
        for (var i = 0; Slots == 0 && i < 50; i++) await Task.Delay(100, stoppingToken);
        _log = file;
        _remembered = StateFile.Load<Dictionary<int, Remembered>>(StatePath) ?? [];
        if (_remembered.Count == 0)
            WriteLog($@"InitGame: \g_gametype\{Mode}\gamename\PT4MP\mapname\{Map}\sv_hostname\{view.Name}\sv_maxclients\{Slots}");

        using var joined = events.Subscribe<PlayerJoined>(nameof(AdminView), (e, _) => { Join((Player)e.Player); return ValueTask.CompletedTask; });
        using var restored = events.Subscribe<PlayerRestored>(nameof(AdminView), (e, _) => { Join((Player)e.Player); return ValueTask.CompletedTask; });
        using var left = events.Subscribe<PlayerLeft>(nameof(AdminView), (e, _) => { Leave((Player)e.Player); return ValueTask.CompletedTask; });
        foreach (var player in roster.Players) Join(player);

        await Task.WhenAll([ListenAsync(view, password, stoppingToken), ForgetAbsentAsync(stoppingToken), .. servers.All.Select(s => FollowLogAsync(s, stoppingToken))]);
    }

    private int Slots => servers.All.Where(s => s.IsOnline).Sum(s => s.Slots);
    private string Map => Word(listing.Map ?? config.Listing?.Map ?? "network");
    private string Mode => Word(listing.Mode ?? config.Listing?.Mode ?? "network");

    // Tools expect these to look like the game's own internal names.
    private static string Word(string text) => string.Concat(text.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));

    // ---- slots ----

    /// <summary>Slots from before the proxy restarted, so admin tools do not notice that it did.</summary>
    private sealed record Remembered(int Slot, string Name);
    private Dictionary<int, Remembered> _remembered = [];
    private string StatePath => Path.Combine(config.Directory, "state", "admin-view.json");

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
            if (!known) WriteLog($"J;{player.Id};{slot};{player.Name}");
        }
    }

    private void Leave(Player player)
    {
        lock (_slots)
        {
            if (_bySlot.Where(p => p.Value == player).Select(p => (int?)p.Key).FirstOrDefault() is not { } slot) return;
            _bySlot.TryRemove(slot, out _);
            SaveSlots();
            WriteLog($"Q;{player.Id};{slot};{player.Name}");
        }
    }

    private void SaveSlots()
    {
        var all = new Dictionary<int, Remembered>(_remembered);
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
            foreach (var (id, was) in _remembered) WriteLog($"Q;{id};{was.Slot};{was.Name}");
            _remembered.Clear();
            SaveSlots();
        }
    }

    private int? SlotOf(int id) => _bySlot.Where(p => p.Value.Id == id).Select(p => (int?)p.Key).FirstOrDefault();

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
                if (Translate(line.TrimEnd('\r')) is { } translated) WriteLog(translated);
        }
    }

    /// <summary>
    /// Null for lines that would mislead: a switch looks like a quit and a join, and one
    /// server changing maps is not the network doing so.
    /// </summary>
    private string? Translate(string line)
    {
        var fields = line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..].Split(';');
        switch (fields[0])
        {
            case "K" or "D" when fields.Length > 6:
                // Who did it. Empty for falls and the like.
                if (fields[5].Length > 0 && !Renumber(fields, 5)) return null;
                return Renumber(fields, 1) ? string.Join(';', fields) : null;
            case "say" or "sayteam" or "JT" or "Weapon" when fields.Length > 3:
                return Renumber(fields, 1) ? string.Join(';', fields) : null;
            default:
                return null;
        }
    }

    // "id;slot"
    private bool Renumber(string[] fields, int at)
    {
        if (!int.TryParse(fields[at], CultureInfo.InvariantCulture, out var id) || SlotOf(id) is not { } slot) return false;
        fields[at + 1] = slot.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private void WriteLog(string text)
    {
        lock (_file) _log?.Write($"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} {text}\n");
    }

    // ---- RCON ----

    private async Task ListenAsync(AdminViewConfig view, byte[] password, CancellationToken ct)
    {
        using var udp = new UdpClient(view.Listen);
        LogListening(view.Listen);
        var refused = new Dictionary<IPAddress, DateTimeOffset>();
        while (true)
        {
            UdpReceiveResult request;
            try { request = await udp.ReceiveAsync(ct); }
            catch (SocketException) { continue; }
            if (!Protocol.IsOutOfBand(request.Buffer, out var body)) continue;
            var text = Encoding.Latin1.GetString(body).TrimEnd('\0', '\n');

            string reply;
            if (text.StartsWith("rcon ", StringComparison.Ordinal))
            {
                var from = request.RemoteEndPoint.Address;
                if (refused.TryGetValue(from, out var since) && DateTimeOffset.UtcNow - since < LockOut) continue;
                if (text.Split(' ', 3) is not [_, var given, var command] || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given.Trim('"')), password))
                {
                    if (refused.Count > 1000) refused.Clear();
                    refused[from] = DateTimeOffset.UtcNow;
                    LogRefused(from);
                    reply = "print\nInvalid password.\n";
                }
                else reply = "print\n" + await RunAsync(command.Trim(), view, ct);
            }
            else if (text.StartsWith("getinfo", StringComparison.Ordinal))
                reply = $@"infoResponse{'\n'}\challenge\{text.Split(' ').ElementAtOrDefault(1)}\protocol\101\hostname\{view.Name}\mapname\{Map}\clients\{_bySlot.Count}\sv_maxclients\{Slots}\gametype\{Mode}";
            else continue;

            // Longer replies go out in pieces, each with the header, as the game does.
            var header = reply[..(reply.IndexOf('\n', StringComparison.Ordinal) + 1)];
            foreach (var piece in reply[header.Length..].Chunk(1200).DefaultIfEmpty([]))
                udp.Send(Protocol.OutOfBand(header + new string(piece)), request.RemoteEndPoint);
        }
    }

    private async Task<string> RunAsync(string command, AdminViewConfig view, CancellationToken ct)
    {
        var words = command.Split(' ', 3);
        switch (words[0].ToLowerInvariant())
        {
            case "status": return Status();
            case "say" when words.Length > 1:
                await Task.WhenAll(_bySlot.Values.Select(p => p.SendMessageAsync(command[4..].Trim('"'), ct)));
                return "";
            case "tell" when words.Length > 2:
                return Find(words[1]) is not { } listener ? NoClient(words[1]) : await listener.SendMessageAsync(words[2].Trim('"'), ct) ? "" : "Client is not ready\n";
            case "clientkick" or "tempbanclient" or "banclient" when words.Length > 1:
                if (Find(words[1]) is not { } target) return NoClient(words[1]);
                LogKick(target);
                return await target.DisconnectAsync(words.ElementAtOrDefault(2)?.Trim('"') ?? "Player kicked", ct) ? "" : "Could not be kicked\n";
            case "map" or "map_rotate" or "map_restart" or "fast_restart" or "quit":
                return "Not possible for the whole network, only on one of its servers\n";
        }
        var value = words[0].ToLowerInvariant() switch
        {
            "version" => "Plutonium T4 Multiplayer (Plulocity)",
            "sv_running" => "1",
            "sv_hostname" => view.Name,
            "mapname" => Map,
            "g_gametype" => Mode,
            "sv_maxclients" => Slots.ToString(CultureInfo.InvariantCulture),
            "g_log" => Path.GetFileName(view.Log),
            "g_logsync" => "1",
            "logfile" => "2",
            "sv_privateclients" => "0",
            "net_ip" => "localhost",
            "fs_basepath" or "fs_basegame" or "fs_homepath" or "fs_localappdata" or "fs_game" or "g_password" => "",
            _ => null,
        };
        return value is null ? $"Unknown command \"{words[0]}\"\n" : $"\"{words[0]}\" is: \"{value}^7\" default: \"^7\"\n";
    }

    private Player? Find(string slot) => int.TryParse(slot, CultureInfo.InvariantCulture, out var number) ? _bySlot.GetValueOrDefault(number) : null;
    private static string NoClient(string slot) => $"Client {slot} is not active\n";

    private string Status()
    {
        var text = new StringBuilder($"map: {Map}\nnum score ping guid       name            lastmsg address               qport  rate\n--- ----- ---- ---------- --------------- ------- --------------------- ------ -----\n");
        foreach (var (slot, p) in _bySlot.OrderBy(p => p.Key))
            text.Append(CultureInfo.InvariantCulture, $"{slot,3} {p.Score,5} {p.Ping,4} {p.Id,10} {p.Name + "^7",-17} {50,7} {p.Session.Client,-21} {p.Session.QPort,6} {25000,5}\n");
        return text.Append('\n').ToString();
    }

    [LoggerMessage(LogLevel.Information, "admin view of the whole network on {Address}")]
    private partial void LogListening(IPEndPoint address);
    [LoggerMessage(LogLevel.Warning, "admin view: wrong password from {Address}")]
    private partial void LogRefused(IPAddress address);
    [LoggerMessage(LogLevel.Information, "admin view: kicking {Player}")]
    private partial void LogKick(Player player);
}
