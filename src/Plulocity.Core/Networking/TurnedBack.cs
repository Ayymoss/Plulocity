using System.Collections.Concurrent;
using System.Globalization;
using System.Net;

namespace Plulocity.Core.Networking;

/// <summary>
/// Players who were sent to a map their game does not have. It leaves, asks the address it joined which map is on, gets that
/// one and joins again. Or it asks the server it was moved to for its mod, and joins again without a question. For all it knows
/// this is the server it was on, so for them it has to be, and not where new players start.
/// </summary>
/// <remarks>
/// By address and port, which the game keeps while it runs. Two people at one address differ in the port, and nobody but
/// them is told anything else than before.
/// </remarks>
internal sealed class TurnedBack(IGame game, ServerRegistry servers)
{
    // Long enough to download a map, while the game says nothing. Black Ops III's can have 7 GB. Tests shorten it.
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(AppContext.GetData("Plulocity.LongestDownloadSeconds") is string s ? double.Parse(s, CultureInfo.InvariantCulture) : 3600);

    // How often they are sent there. Whoever has not got in by then, or does not want the download, starts where new players do.
    private const int MostTries = 3;

    // What a game asks in a row belongs to one try.
    private static readonly TimeSpan OneQuestion = TimeSpan.FromSeconds(3), OneModRequest = TimeSpan.FromSeconds(15);

    // Black Ops III also asks as soon as it is told of a map, whether it has that or not, and not in order to join.
    private static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(2);

    // From an answer to the download, as a game may ask the player first.
    private static readonly TimeSpan ThenDownloads = TimeSpan.FromMinutes(3);

    // From an answer to the login, for a game that takes long to get ready.
    private static readonly TimeSpan ThenJoins = TimeSpan.FromMinutes(5);

    // From when someone who was made to leave does, to their login. Their game first waits in its menu for a few seconds, and may
    // have to ask twice. Whoever takes longer has quit, and starts where everyone does.
    private static readonly TimeSpan ThenReturns = TimeSpan.FromSeconds(30);

    // Since the last piece of a file. Meanwhile, questions are not new tries, and may come from others with a forged address.
    private static readonly TimeSpan StillAtIt = TimeSpan.FromSeconds(30);

    // Between two files of one download.
    private static readonly TimeSpan NextFile = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan ThenLogsIn = TimeSpan.FromSeconds(10);

    // Longer than what a game still sends as it leaves.
    private static readonly TimeSpan Plays = TimeSpan.FromSeconds(5);

    /// <param name="session">Who.</param>
    /// <param name="sentTo">Where their next login is to go, if they have been made to leave. That server knows nothing of them.</param>
    /// <param name="isUnsure">True if they may not leave after all, as something came in between.</param>
    private sealed class Entry(Session session, GameServer? sentTo = null, bool isUnsure = false)
    {
        public GameServer Server { get; } = sentTo ?? session.Server;
        public bool IsSent => sentTo is not null;
        // Whoever was told to join again was not handed over, so that server does not have them.
        public long? Connection { get; } = sentTo is null && !session.IsRejoining ? session.ConnectionId : null;
        public long Told { get; } = session.ToldToLoad;
        public long Since { get; } = Environment.TickCount64;
        public long Asked { get; set; } = long.MinValue / 2;
        /// <summary>When they last heard an answer, whether that was a try or not. A download can follow each.</summary>
        public long Answered { get; set; } = long.MinValue / 2;
        public int Tries { get; set; }
        public long Downloaded { get; set; } = long.MinValue / 2;

        /// <summary>
        /// The last answer was the usual one, so that is where they join. Only an answer changes this, not the time: their
        /// game has prepared for the map or mod it was told, and fails with any other.
        /// </summary>
        public bool ToldUsual { get; private set; }
        private long _toldUsualAt;

        /// <summary>They ask, and that is a new try or not. True if they are to hear the usual answer.</summary>
        /// <param name="isNewTry">False for what belongs to the last one.</param>
        /// <param name="mayForget">False if they may still be acting on the usual answer.</param>
        public bool Ask(bool isNewTry, bool mayForget)
        {
            // Whoever hears that joins at once, and this is gone. If not, the tries were not theirs: others can ask in their name.
            if (mayForget && ToldUsual && Environment.TickCount64 - _toldUsualAt > ThenLogsIn.TotalMilliseconds) Tries = 0;
            if (isNewTry) Tries++;
            var isOver = IsOver;
            if (isOver && !ToldUsual) _toldUsualAt = Environment.TickCount64;
            return ToldUsual = isOver;
        }

        /// <summary>True if they have had their time or their tries, or their server cannot take them.</summary>
        public bool IsOver => IsOld || Tries > MostTries || !Server.TakesPlayers || Server.FreeSlots < 1 && !HasSlot;
        // It may still have them from the move, and that slot is theirs.
        private bool HasSlot => Server.Occupants?.Any(o => o.ConnectionId == Connection) == true;
        /// <summary>They had the map after all, as they play. Black Ops III asks for it either way.</summary>
        public bool HasIt => (!IsSent || isUnsure && Environment.TickCount64 - session.InGameIdle.TotalMilliseconds - Since > Plays.TotalMilliseconds) && session.PlayedOn > Plays;
        public bool IsUnsure => isUnsure;
        public bool IsDownloading => Environment.TickCount64 - Downloaded < StillAtIt.TotalMilliseconds;
        public bool IsLate => Environment.TickCount64 - Since > ThenJoins.TotalMilliseconds;
        public bool HasQuit => session.InGameIdle > ThenReturns;
        public bool IsOld => Environment.TickCount64 - Since > Longest.TotalMilliseconds;
    }

    // Changed by the one thread that handles newcomers, except that old ones are removed by another.
    private readonly ConcurrentDictionary<SocketAddress, Entry> _entries = new();

    /// <summary>The server whose map this client has to be told, or null if the usual answer is right.</summary>
    /// <param name="from">Who asks.</param>
    /// <param name="session">Theirs, if there is one.</param>
    /// <param name="asksForMod">True if their game then asks the server for its mod, which is the same try: see <see cref="Note"/>.</param>
    public GameServer? ForQuestion(SocketAddress from, Session? session, bool asksForMod)
    {
        if (Find(from, session) is not { } entry) return null;
        var isNewTry = !entry.IsDownloading && Environment.TickCount64 - entry.Told > AtOnce.TotalMilliseconds && Environment.TickCount64 - entry.Asked > (asksForMod ? OneModRequest : OneQuestion).TotalMilliseconds;
        entry.Answered = Environment.TickCount64;
        if (isNewTry) entry.Asked = entry.Answered;
        return entry.Ask(isNewTry, !UsualTakesLong) ? null : entry.Server;
    }

    /// <summary>True if whoever is sent to where everyone starts may have to download something for that first.</summary>
    private bool UsualTakesLong => servers.Entry is var entry && (entry.Mod.Length > 0 || game.Downloads is not null && entry.More.Length > 0);

    /// <summary>
    /// Someone in a game whose clients fetch mods has sent something that is not play. True if they have had their tries, and
    /// are to start where everyone does.
    /// </summary>
    /// <param name="from">Who.</param>
    /// <param name="session">Theirs, if there is one.</param>
    /// <param name="isLogin">True if they log in, after whatever they were told.</param>
    public bool Note(SocketAddress from, Session? session, bool isLogin)
    {
        if (Find(from, session) is not { } entry) return false;
        var isNewTry = !entry.IsDownloading && Environment.TickCount64 - entry.Asked > OneModRequest.TotalMilliseconds;
        entry.Asked = entry.Answered = Environment.TickCount64;
        return entry.Ask(isNewTry, !isLogin && !UsualTakesLong);
    }

    /// <summary>What is known about someone, if they have turned back or just do. Also from where new players start, which may still have them too.</summary>
    /// <remarks>
    /// Where a game only fetches mods, only those who were told to join again leave for a download. Someone else who leaves has
    /// just left.
    /// </remarks>
    private Entry? Find(SocketAddress from, Session? session)
    {
        var entry = Current(from);
        // Only for those a server knew, so nobody can fill this up with forged addresses.
        return session is { Identified: true, HasTurnedBack: true } && (game.ClientsFetchMaps || session.IsRejoining) && entry?.Told != session.ToldToLoad ? _entries[session.ClientAddress] = new(session) : entry;
    }

    /// <summary>True for someone who has left in order to join again, as they were moved to a server whose mod, map or files their game lacks.</summary>
    public bool IsExpectedBack(Session session) => session.IsRejoining || session.LeavesForAnother || session.HasTurnedBack && game.ClientsFetchMaps;

    /// <summary>To be called before the session of someone is given up, as what they are about to ask is about that.</summary>
    public void Remember(Session session) => Find(session.ClientAddress, session);

    private Entry? Current(SocketAddress who)
    {
        if (!_entries.TryGetValue(who, out var entry) || !entry.HasIt) return entry;
        _entries.TryRemove(new(who, entry));
        return null;
    }

    /// <summary>
    /// True if this client was told what is on where everyone starts, having had their tries, and not on this server. Their
    /// game has prepared for that then, so it is where they have to log in.
    /// </summary>
    public bool IsToldOther(SocketAddress who, GameServer server) => game.ClientsFetchMaps && Current(who) is { ToldUsual: true, IsSent: false } entry && entry.Server == server;

    /// <summary>The server that a client who joins was just told the map of, or whose mod it has fetched, or null.
    /// With what that server knows them by from before.</summary>
    public (GameServer Server, long? Connection)? ForLogin(SocketAddress from) =>
        Current(from) is { } entry && !(entry.IsSent ? entry.IsLate || entry.HasQuit || entry.IsOver : entry.ToldUsual) ? (entry.Server, entry.Connection) : null;

    /// <summary>Someone's server has them leave and log in again, and that login is to go to another server.</summary>
    /// <param name="session">Who.</param>
    /// <param name="target">Which one.</param>
    /// <param name="isUnsure">True if their server may not have got to it, as when it changed maps just then. If they play on, this is over.</param>
    public void Send(Session session, GameServer target, bool isUnsure = false)
    {
        session.ToldToLeave = Environment.TickCount64;
        _entries[session.ClientAddress] = new(session, target, isUnsure);
    }

    /// <summary>True if they were made to leave a short while ago, and have not logged in since.</summary>
    public bool IsSent(SocketAddress who) => Current(who) is { IsSent: true, IsLate: false };

    /// <summary>True if they are still about to leave. Someone who plays on for long has not done so, and will not.</summary>
    public bool IsAboutToLeave(Session session) => _entries.TryGetValue(session.ClientAddress, out var entry) && entry is { IsSent: true, IsLate: false, IsUnsure: false } && session.PlayedOn < Plays;

    /// <summary>
    /// Whose files someone at this address wants. A download is another connection, which only has the address in common. So if
    /// two people there are on their way to different servers, it is the one that was asked about last, but not while files of
    /// another are still being fetched. Whoever has neither asked nor downloaded for a while does not count, so that they do not
    /// stand in the way of others there.
    /// </summary>
    /// <param name="from">Where they are.</param>
    /// <param name="alsoAfterTries">True to count those too who have had their tries.</param>
    public GameServer? ForDownload(IPAddress from, bool alsoAfterTries = false) => Downloading(from, alsoAfterTries)?.Server;

    /// <summary>True if someone is to come to this server, once they have what it takes or have asked again.</summary>
    public bool IsAwaited(GameServer server) => _entries.Values.Any(e => e.Server == server && e is { IsOld: false, HasIt: false } && (e.IsDownloading || !e.IsLate));

    /// <summary>They are still at it.</summary>
    public void StillDownloads(IPAddress from) => Downloading(from)?.Downloaded = Environment.TickCount64;

    private Entry? Downloading(IPAddress from, bool alsoAfterTries = true)
    {
        var host = new IPEndPoint(from, 0).Serialize().Host;
        Entry[] theirs = [.. _entries.Where(e => e.Key.Host == host && !e.Value.HasIt && (alsoAfterTries || !e.Value.ToldUsual || e.Value.IsDownloading)
            && Environment.TickCount64 - Math.Max(e.Value.Answered, e.Value.Downloaded) < ThenDownloads.TotalMilliseconds).Select(e => e.Value)];
        return theirs.Where(e => Environment.TickCount64 - e.Downloaded < NextFile.TotalMilliseconds).MaxBy(e => e.Downloaded) ?? theirs.MaxBy(e => e.Answered);
    }

    /// <summary>They are in the game again.</summary>
    public void Forget(SocketAddress who) => _entries.TryRemove(who, out _);

    public void ForgetOld()
    {
        foreach (var (who, entry) in _entries) if (entry is { IsSent: true, IsLate: true } || entry.IsOld && Environment.TickCount64 - entry.Asked > ThenJoins.TotalMilliseconds) _entries.TryRemove(who, out _);
    }
}
