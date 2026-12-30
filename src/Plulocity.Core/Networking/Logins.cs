using System.Net;
using System.Security.Cryptography;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Plulocity.Contract;

namespace Plulocity.Core.Networking;

/// <summary>Who someone is, by the game's own service.</summary>
internal sealed record Confirmed(uint Account, byte[] Name);

/// <param name="Who">Null if they are not let in, or not yet.</param>
/// <param name="Refusal">What to tell them. Null to say nothing: their game asks again by itself.</param>
internal readonly record struct Verdict(Confirmed? Who, string? Refusal);

/// <summary>
/// Lets in only those whose game has a genuine ticket from its service. The servers' agents can ask that service, and any of
/// them will do. If none can, nobody new gets in: this never lets anyone in unchecked.
/// </summary>
/// <remarks>
/// Not for several threads at once, except for <see cref="CheckAsync"/>. What is known belongs to an address, a ticket and an
/// account together, as someone who logs in can get a new session between two packets. Tickets are kept as keyed hashes only.
/// </remarks>
internal sealed partial class Logins(NetworkConfig config, IGame game, ServerRegistry servers, ILogger<Logins> log)
{
    private const string LanMode = "You are in LAN mode. Start Plutonium online to play here.", RunOut = "Your login has run out. Join again.", NotChecked = "Your login could not be checked. Restart Plutonium and join again.",
        Outdated = "Your game is outdated. Update Plutonium.", CannotCheck = "This network cannot check logins right now. Try again in a minute.", AlreadyOn = "You are already on this network.", Again = "Join again.";

    // The service takes a ticket for about five minutes. Until then, whoever has seen it could use it as well.
    private static readonly TimeSpan TicketLife = TimeSpan.FromMinutes(6), VerdictLife = TimeSpan.FromSeconds(60), OneAnswer = TimeSpan.FromSeconds(1.5), SilentFor = TimeSpan.FromSeconds(15), StillPlays = TimeSpan.FromSeconds(5);
    private const int MostKept = 4096, PerSecond = 100, ForStrangers = 50, MostTried = 2, MostKnown = 50_000;

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32); // for the hashes, another with each start
    private readonly Dictionary<Id, (uint Host, Confirmed Who, long Since)> _valid = [];
    private readonly Dictionary<Id, (string Refusal, string Why, long Since)> _refused = [];
    private readonly Dictionary<uint, long> _known = []; // addresses that had a genuine ticket in the last day
    private readonly AddressLimit _limit = new(perSecond: 5);
    private readonly Dictionary<uint, long> _logged = [];
    private long _second, _minute, _saidCannot = long.MinValue / 2, _saidOlder = long.MinValue / 2;
    private int _thisSecond, _loggedThisMinute, _notLogged;

    private readonly record struct Id(UInt128 Hash);

    /// <summary>False if people are taken by their word, or by the servers themselves.</summary>
    public bool IsUsed => config.OnlineMode && game.Logins is not null;

    /// <summary>What to do with the first packet of a login. Null if its ticket has to be checked first, with <see cref="CheckAsync"/>.</summary>
    public Verdict? Begin(Session session, ReadOnlySpan<byte> packet, out TicketClaim claim)
    {
        claim = null!;
        var now = Environment.TickCount64;
        if (game.Logins!.ReadTicket(packet) is not { } read) return Refuse(session, NotChecked, "no ticket");
        claim = read;
        if (read.IsOffline) return Refuse(session, LanMode, "LAN mode");
        if (read.Revision > 0 && int.TryParse(session.Server.Platform, out var servers) && read.Revision < servers) return Refuse(session, Outdated, $"r{read.Revision}");
        if (session.Server is { IsOnline: true, ExpectsLogins: false, Link.Now: not null })
        {
            LogOlder(session.Server);
            return Refuse(session, CannotCheck, "that server's agent is older than the check of logins");
        }
        var id = Hash(read.Ticket);
        if (_valid.TryGetValue(id, out var valid) && now - valid.Since < TicketLife.TotalMilliseconds)
        {
            if (valid.Host != session.ClientAddress.Host) return Refuse(session, NotChecked, "a ticket that was used at another address");
            if (now - valid.Since < VerdictLife.TotalMilliseconds) return Compare(session, read, valid.Who);
        }
        if (_refused.TryGetValue(id, out var refused) && now - refused.Since < VerdictLife.TotalMilliseconds) return Refuse(session, refused.Refusal, refused.Why);
        if (session.IsBeingChecked || !MayAsk(session.ClientAddress)) return new Verdict(null, null);
        return null;
    }

    private Verdict Compare(Session session, TicketClaim claim, Confirmed who) =>
        claim.Account is null || claim.Account == who.Account ? new(who, null) : Refuse(session, NotChecked, "a ticket of another account");

    /// <summary>Whether someone may ask to be let in as who they say.</summary>
    /// <param name="session">Theirs.</param>
    /// <param name="packet">What asks for it.</param>
    /// <param name="others">Everyone a server knows.</param>
    /// <returns>What to tell them if not. Null if they may.</returns>
    public string? FindProblem(Session session, ReadOnlySpan<byte> packet, IEnumerable<Session> others)
    {
        if (session.Confirmed is not { } who) return Again;
        var claim = game.Logins!.ReadLogin(packet);
        // If it cannot be read here, the server's agent still compares what the game has made of it.
        if (claim.IsMalformed || claim.Account is { } account && account != who.Account || claim.Name is { } name && !name.AsSpan().SequenceEqual(who.Name))
            return Refuse(session, NotChecked, "another id or name than the ticket's").Refusal;
        if (others.FirstOrDefault(o => o.Player is { } player && !o.ClientAddress.Equals(session.ClientAddress) && !o.IsRejoining && o.InGameIdle < StillPlays && game.Logins.AccountOf(player.Id) == who.Account) is { } twin)
            return Refuse(session, AlreadyOn, $"already on {twin.Server}").Refusal;
        return null;
    }

    private void LogOlder(GameServer server)
    {
        if (Environment.TickCount64 - _saidOlder < 60_000) return;
        _saidOlder = Environment.TickCount64;
        LogOlder(server.Name);
    }

    /// <summary>Has a server's agent ask the service about a ticket.</summary>
    public async Task<Func<Verdict>> CheckAsync(Session session, TicketClaim claim, CancellationToken ct)
    {
        var body = new CheckTicket { Ticket = UnsafeByteOperations.UnsafeWrap(claim.Ticket) }.ToByteArray();
        GameServer[] able = [.. servers.All.Where(CanCheck).OrderBy(s => s != session.Server).ThenBy(s => s.Link.Delay)];
        foreach (var server in able.Where(s => !s.Health.IsLoading).Take(MostTried))
        {
            if (await server.Link.SendAsync("login.check", ct, payload: body, timeout: OneAnswer) is not AgentOk { Payload: var answer }) continue;
            var said = CheckedTicket.Parser.ParseFrom(answer);
            return () => Learn(session, claim, said);
        }
        // While a map loads, nothing else can be asked of that server. Their game goes on asking.
        var isPassing = able.Length > 0 || servers.All.Any(s => s.Health.IsDown || s.Link.Now is null);
        return () =>
        {
            session.UncheckedSince ??= Environment.TickCount64;
            if (isPassing && Environment.TickCount64 - session.UncheckedSince < SilentFor.TotalMilliseconds) return new(null, null);
            if (Environment.TickCount64 - _saidCannot > 60_000)
            {
                _saidCannot = Environment.TickCount64;
                LogCannot(able.Length > 0 ? "their agents do not answer" : "no server's agent can ask this Plutonium who players are. Update the proxy and restart the servers");
            }
            return new(null, CannotCheck);
        };
    }

    /// <summary>Has a server's agent let in someone who is about to log in. False if it cannot, so that they are not to be sent there.</summary>
    /// <param name="session">Who.</param>
    /// <param name="isMarked">False if their login does not have their key in it, as it has a form that is not known.</param>
    /// <param name="ct">Stops waiting.</param>
    public static async Task<bool> AnnounceAsync(Session session, bool isMarked, CancellationToken ct)
    {
        var server = session.Server;
        var who = session.Confirmed;
        var body = new ExpectLogin { Key = isMarked ? session.LoginKey : "", Account = who?.Account ?? 0, Name = ByteString.CopyFrom(who?.Name ?? []), Address = session.Client.ToString(), Seconds = 15 }.ToByteArray();
        for (var i = 0; i < 3 && !session.IsClosed; i++)
        {
            if (server.IsPlain) return true; // nobody there to tell. Who they are has been checked all the same
            if (await server.Link.SendAsync("login.expect", ct, payload: body, timeout: TimeSpan.FromSeconds(1)) is AgentOk) return true;
            await Task.Delay(100, ct);
        }
        return false;
    }

    private static bool CanCheck(GameServer server) => server is { IsOnline: true, Link.Now.State.ChecksTickets: true };

    private Verdict Learn(Session session, TicketClaim claim, CheckedTicket said)
    {
        var id = Hash(claim.Ticket);
        var now = Environment.TickCount64;
        if (_valid.Count >= MostKept) foreach (var old in _valid.Where(v => now - v.Value.Since > TicketLife.TotalMilliseconds).Select(v => v.Key).ToArray()) _valid.Remove(old);
        if (!said.Valid || said.Account == 0)
        {
            var hasRunOut = said.Reason.Contains("expired", StringComparison.OrdinalIgnoreCase);
            if (_refused.Count >= MostKept) _refused.Clear();
            _refused[id] = (hasRunOut ? RunOut : NotChecked, said.Valid ? "a ticket of nobody" : Printable(said.Reason), now);
            return Refuse(session, _refused[id].Refusal, _refused[id].Why);
        }
        // Someone else may have been quicker, while this was asked.
        if (_valid.TryGetValue(id, out var before) && now - before.Since < TicketLife.TotalMilliseconds && before.Host != session.ClientAddress.Host) return Refuse(session, NotChecked, "a ticket that was used at another address");
        var who = new Confirmed(said.Account, said.Name.ToByteArray());
        _valid[id] = (session.ClientAddress.Host, who, now);
        if (_known.Count >= MostKnown) _known.Clear();
        _known[session.ClientAddress.Host] = now;
        session.UncheckedSince = null;
        return Compare(session, claim, who);
    }

    /// <summary>Made-up tickets must not take up the time that games need, nor that of people who have been here before.</summary>
    private bool MayAsk(SocketAddress from)
    {
        if (!_limit.Allows(from)) return false;
        var now = Environment.TickCount64;
        if (_second != now / 1000) (_second, _thisSecond) = (now / 1000, 0);
        return ++_thisSecond <= (_known.TryGetValue(from.Host, out var since) && now - since < TimeSpan.FromDays(1).TotalMilliseconds ? PerSecond : ForStrangers);
    }

    private Id Hash(ReadOnlySpan<byte> ticket)
    {
        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(_key, ticket, hash);
        return new(System.Buffers.Binary.BinaryPrimitives.ReadUInt128BigEndian(hash));
    }

    private Verdict Refuse(Session session, string text, string why)
    {
        var now = Environment.TickCount64;
        if (_minute != now / 60_000)
        {
            if (_notLogged > 0) LogMore(_notLogged);
            (_minute, _loggedThisMinute, _notLogged) = (now / 60_000, 0, 0);
            _logged.Clear();
        }
        var host = session.ClientAddress.Host;
        if (_logged.TryGetValue(host, out var last) && now - last < 10_000) return new(null, text);
        if (_loggedThisMinute++ >= 30) _notLogged++;
        else
        {
            _logged[host] = now;
            LogRefused(session.Id, session.Client, why);
        }
        return new(null, text);
    }

    private static string Printable(string text) => new([.. text.Where(c => c is >= ' ' and <= '~').Take(100)]);

    [LoggerMessage(LogLevel.Information, "#{Session} {Client} was not let in: {Why}")]
    private partial void LogRefused(int session, IPEndPoint client, string why);
    [LoggerMessage(LogLevel.Information, "and {Count} more were not let in")]
    private partial void LogMore(int count);
    [LoggerMessage(LogLevel.Error, "nobody new can join on {Server}: its agent is older than the check of who players are. Restart that server")]
    private partial void LogOlder(string server);
    [LoggerMessage(LogLevel.Error, "nobody new can join: {Why}")]
    private partial void LogCannot(string why);
}
