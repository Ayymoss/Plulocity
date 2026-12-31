using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Plulocity.Contract;

namespace Plulocity.Core.Networking;

/// <summary>Who someone is, by the game's own service.</summary>
internal sealed record Confirmed(uint Account, byte[] Name);

/// <param name="Who">Null if they are not let in, or not yet.</param>
/// <param name="Refusal">What to tell them, which ends with the number of the line in the log that says why. Null to say nothing: their game asks again by itself.</param>
/// <param name="Challenge">What to have their game send back, to see whether they are at the address they say.</param>
internal readonly record struct Verdict(Confirmed? Who, string? Refusal, int? Challenge = null);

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
        Outdated = "Your game is outdated. Update Plutonium.", CannotCheck = "This network cannot check logins right now. Try again in a minute.", AlreadyOn = "You are already on this network.", Again = "Join again.", Crowded = "Many people are joining right now. Join again.";

    private const string UnknownForm = "a login in a form that no game is known to send";

    // The service takes a ticket for about five minutes. Until then, whoever has seen it could use it as well.
    private static readonly TimeSpan TicketLife = TimeSpan.FromMinutes(6), VerdictLife = TimeSpan.FromSeconds(60), OneAnswer = TimeSpan.FromSeconds(1.5), SilentFor = TimeSpan.FromSeconds(15), StillPlays = TimeSpan.FromSeconds(5), TwinMayLeave = TimeSpan.FromSeconds(8);
    private const int MostKept = 4096, MostTried = 2, MostKnown = 50_000;

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32); // for the hashes, another with each start
    private readonly Dictionary<Id, (uint Host, Confirmed Who, long Since)> _valid = [];
    private readonly Dictionary<Id, (string Refusal, string Why, long Since)> _refused = [];
    private readonly Dictionary<uint, long> _known = []; // addresses that had a genuine ticket in the last day
    private readonly Dictionary<uint, long> _real = []; // addresses that got an answer of ours, and so are not forged
    private readonly AddressLimit _limit = new(PerAddress);
    private readonly Dictionary<uint, (long Second, int InARow)> _over = []; // addresses from which more came than may ask
    private readonly Dictionary<ulong, (long Since, long Second, int Times)> _proven = []; // by address and port: those who got an answer of ours there
    private static readonly TimeSpan ProofCounts = TimeSpan.FromMinutes(10);
    private const int PerAddress = 5; // enough for a household, as games ask again after two or three

    // How many tickets may be asked about in a second. Each group has its own share, so that nobody can use up another's.
    private const int ForKnown = 40, ForReal = 40, ForStrangers = 20, CrowdedAfter = 3;
    private int _fromKnown, _fromReal, _fromStrangers, _crowdedFor;
    private readonly Dictionary<ulong, (int Number, string Why, long Since)> _logged = []; // by address and port, as many people can be behind one address
    private readonly Dictionary<uint, int> _linesOf = []; // in this minute, by address
    private const int LinesInAll = 30, LinesPerAddress = 5;
    private long _second, _minute, _saidCannot = long.MinValue / 2, _saidOlder = long.MinValue / 2;
    private int _loggedThisMinute, _notLogged;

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
        return session.IsBeingChecked ? new Verdict(null, null) : MayAsk(session.ClientAddress);
    }

    private Verdict Compare(Session session, TicketClaim claim, Confirmed who) =>
        claim.Account == who.Account ? new(who, null) : Refuse(session, NotChecked, claim.OtherUpperHalf is { } half ? OtherHalf(half) : "a ticket of another account");

    private static string OtherHalf(uint half) => $"an id that begins with {half:x8}, unlike any known one";

    /// <summary>Whether someone may ask to be let in as who they say.</summary>
    /// <param name="session">Theirs.</param>
    /// <param name="packet">What asks for it.</param>
    /// <param name="others">Everyone a server knows.</param>
    /// <returns>What to tell them if not. Null if they may.</returns>
    public Verdict? FindProblem(Session session, ReadOnlySpan<byte> packet, IEnumerable<Session> others)
    {
        var claim = game.Logins!.ReadLogin(packet);
        if (session.Confirmed is not { } who)
        {
            if (claim.Challenge is not { } back || back != ChallengeFor(session.ClientAddress, 0) && back != ChallengeFor(session.ClientAddress, 1)) return Refuse(session, Again, "a login that did not begin here, or a while ago");
            if (_real.Count >= MostKnown) _real.Clear();
            _real[session.ClientAddress.Host] = Environment.TickCount64;
            if (_proven.Count >= MostKnown) _proven.Clear();
            _proven[session.ClientAddress.HostAndPort] = (Environment.TickCount64, 0, 0);
            return Refuse(session, Crowded, "many people are joining, and they are let through first when they come again");
        }
        if (!claim.IsMalformed && (!claim.IsReadable || game.Logins.Mark(packet, session.LoginKey) is null)) return Refuse(session, NotChecked, UnknownForm, game.Logins.Describe(packet, who.Account));
        if (claim.IsMalformed || claim.Account is { } account && account != who.Account)
            return Refuse(session, NotChecked, claim.OtherUpperHalf is { } half ? OtherHalf(half) : claim.IsMalformed ? "an id that is none, or something said twice" : "another id than the ticket's", game.Logins.Describe(packet, who.Account));
        if (claim.Name is { } name && !name.AsSpan().SequenceEqual(who.Name)) return Refuse(session, NotChecked, "another name than the ticket's");
        if (others.FirstOrDefault(o => o.Player is { } player && !o.ClientAddress.Equals(session.ClientAddress) && !o.IsRejoining && o.InGameIdle < StillPlays && game.Logins.AccountOf(player.Id) == who.Account) is { } twin)
        {
            // Most likely the same person, whose game has just started anew. It asks again, and by then the old one has been silent for long enough.
            var since = Environment.TickCount64 - (session.TwinSince ??= Environment.TickCount64);
            return twin.ClientAddress.Host == session.ClientAddress.Host && since < TwinMayLeave.TotalMilliseconds ? new(null, null) : Refuse(session, AlreadyOn, $"already on {twin.Server}");
        }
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
            var why = able.Length > 0 ? "the servers' agents do not answer" : "no server's agent can ask this Plutonium who players are";
            if (Environment.TickCount64 - _saidCannot > 60_000)
            {
                _saidCannot = Environment.TickCount64;
                LogCannot(able.Length > 0 ? why : $"{why}. Update the proxy and restart the servers");
            }
            return Refuse(session, CannotCheck, why);
        };
    }

    /// <summary>Has a server's agent let in someone who is about to log in. False if it cannot, so that they are not to be sent there.</summary>
    /// <param name="session">Where they are.</param>
    /// <param name="who">Who they were when they sent it. They may have begun another login since.</param>
    /// <param name="ct">Stops waiting.</param>
    public static async Task<bool> AnnounceAsync(Session session, Confirmed? who, CancellationToken ct)
    {
        var server = session.Server;
        var body = new ExpectLogin { Key = session.LoginKey, Account = who?.Account ?? 0, Name = ByteString.CopyFrom(who?.Name ?? []), Address = session.Client.ToString(), Seconds = 15 }.ToByteArray();
        for (var i = 0; i < 3 && !session.IsClosed; i++)
        {
            if (server.IsPlain) return true; // nobody there to tell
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
    /// <returns>Null if they may.</returns>
    private Verdict? MayAsk(SocketAddress from)
    {
        var times = _limit.Count(from);
        var now = Environment.TickCount64;
        if (_proven.TryGetValue(from.HostAndPort, out var proof) && now - proof.Since < ProofCounts.TotalMilliseconds)
        {
            // What comes from the same address and another port may be forged, and is not theirs.
            times = proof.Second == now / 1000 ? proof.Times + 1 : 1;
            _proven[from.HostAndPort] = (proof.Since, now / 1000, times);
        }
        if (times > PerAddress) return new(null, null, IsOverForLong(from.Host, now / 1000) ? ChallengeFor(from, 0) : null);
        if (_second != now / 1000)
        {
            _crowdedFor = _fromStrangers >= ForStrangers && _second == now / 1000 - 1 ? _crowdedFor + 1 : 0;
            (_second, _fromKnown, _fromReal, _fromStrangers) = (now / 1000, 0, 0, 0);
        }
        bool IsIn(Dictionary<uint, long> group) => group.TryGetValue(from.Host, out var since) && now - since < TimeSpan.FromDays(1).TotalMilliseconds;
        // The second half of a share is only for the first ticket of each address in a second, or a few addresses could use all of it.
        bool Fits(ref int used, int share) => (times == 1 || used < share / 2) && ++used <= share;
        if (IsIn(_known)) return Fits(ref _fromKnown, ForKnown) ? null : new(null, null);
        if (IsIn(_real)) return Fits(ref _fromReal, ForReal) ? null : new(null, null);
        if (Fits(ref _fromStrangers, ForStrangers)) return null;
        // For a moment it may just be many people, whose games ask again. If it goes on, those who can hear us get in before those who cannot.
        return new(null, null, _crowdedFor >= CrowdedAfter ? ChallengeFor(from, 0) : null);
    }

    /// <summary>True if too much has come from an address for some seconds. For a moment it may just be a household, whose games ask again.</summary>
    private bool IsOverForLong(uint host, long second)
    {
        if (_over.Count >= MostKnown) _over.Clear();
        ref var over = ref CollectionsMarshal.GetValueRefOrAddDefault(_over, host, out _);
        if (over.Second != second) over = (second, second - over.Second <= 2 ? over.InARow + 1 : 1);
        return over.InARow >= CrowdedAfter;
    }

    /// <summary>What only someone who hears us there can know. Nothing has to be kept for that.</summary>
    private int ChallengeFor(SocketAddress address, int minutesAgo)
    {
        Span<byte> text = stackalloc byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(text, address.HostAndPort);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(text[8..], Environment.TickCount64 / 60_000 - minutesAgo);
        return (int)(uint)(Hash(text).Hash >> 97); // not negative
    }

    private Id Hash(ReadOnlySpan<byte> ticket)
    {
        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(_key, ticket, hash);
        return new(System.Buffers.Binary.BinaryPrimitives.ReadUInt128BigEndian(hash));
    }

    /// <summary>For a login without their key in it, which the server's agent does not take. Only in offline mode, where nobody has read it before.</summary>
    public Verdict TurnAwayUnmarked(Session session) => Refuse(session, NotChecked, UnknownForm);

    /// <summary>The same for a reason from elsewhere, such as a plugin.</summary>
    public Verdict TurnAway(Session session, string text, string why) => Refuse(session, text, why);

    private Verdict Refuse(Session session, string text, string why, string? form = null)
    {
        var now = Environment.TickCount64;
        if (_minute != now / 60_000)
        {
            if (_notLogged > 0) LogMore(_notLogged);
            (_minute, _loggedThisMinute, _notLogged) = (now / 60_000, 0, 0);
            foreach (var old in _logged.Where(l => now - l.Value.Since >= 10_000).Select(l => l.Key).ToArray()) _logged.Remove(old);
            _linesOf.Clear();
        }
        var from = session.ClientAddress.HostAndPort;
        // Their game asks again, maybe with another session by now. What they read has to be the number that is in the log.
        if (_logged.TryGetValue(from, out var last) && last.Why == why && now - last.Since < 10_000) return new(null, Numbered(text, last.Number));
        // Nobody can use up the lines of others by giving ever new reasons.
        ref var lines = ref CollectionsMarshal.GetValueRefOrAddDefault(_linesOf, session.ClientAddress.Host, out _);
        if (_loggedThisMinute >= LinesInAll || lines >= LinesPerAddress)
        {
            _notLogged++;
            // Their last line is still a better one to look for than none.
            return new(null, Numbered(text, last.Number > 0 ? last.Number : session.Id));
        }
        else
        {
            (lines, _loggedThisMinute) = (lines + 1, _loggedThisMinute + 1);
            _logged[from] = (session.Id, why, now);
            LogRefused(session.Id, session.Client, why);
            if (form is not null) LogForm(session.Id, form);
        }
        return new(null, Numbered(text, session.Id));
    }

    /// <summary>A text for a player with the number that the log has for them.</summary>
    public static string Numbered(string text, int number) => $"{(text.Length > LongestText ? text[..LongestText] : text)} (#{number})";

    // Only a plugin's can be this long. Games show up to 4095 characters, but it all has to fit into one packet.
    private const int LongestText = 900;

    private static string Printable(string text) => new([.. text.Where(c => c is >= ' ' and <= '~').Take(100)]);

    [LoggerMessage(LogLevel.Information, "#{Session} {Client} was not let in: {Why}")]
    private partial void LogRefused(int session, IPEndPoint client, string why);
    [LoggerMessage(LogLevel.Information, "#{Session} the form of that login, for a report: {Form}")]
    private partial void LogForm(int session, string form);
    [LoggerMessage(LogLevel.Information, "and {Count} more were not let in")]
    private partial void LogMore(int count);
    [LoggerMessage(LogLevel.Error, "nobody new can join on {Server}: its agent is older than the check of who players are. Restart that server")]
    private partial void LogOlder(string server);
    [LoggerMessage(LogLevel.Error, "nobody new can join: {Why}")]
    private partial void LogCannot(string why);
}
