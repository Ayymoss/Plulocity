using System.Collections.Concurrent;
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
internal sealed class TurnedBack
{
    // Long enough to download a map, while the game says nothing.
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(10);

    // A game may ask more than once for one answer.
    private static readonly TimeSpan OneQuestion = TimeSpan.FromSeconds(3), ThenJoins = TimeSpan.FromSeconds(30);

    // Before the download and after it. Whoever still cannot join then is better off where new players start.
    private const int MostQuestions = 2;

    private sealed class Entry(GameServer server, long told)
    {
        public GameServer Server => server;
        public long Told => told;
        public long Since { get; } = Environment.TickCount64;
        public long Asked { get; set; } = long.MinValue / 2;
        public int Questions { get; set; }

        /// <summary>They got what they need from the server itself, and just log in when they have it.</summary>
        public bool AsksNothing { get; init; }
        public bool IsOver => Environment.TickCount64 - Since > Longest.TotalMilliseconds;
    }

    // Changed by the one thread that handles newcomers, except that old ones are removed by another.
    private readonly ConcurrentDictionary<SocketAddress, Entry> _entries = new();

    /// <summary>The server whose map this client has to be told, or null if the usual answer is right.</summary>
    /// <param name="from">Who asks.</param>
    /// <param name="session">Theirs, if there is one.</param>
    /// <param name="usual">The server that the usual answer is from.</param>
    public GameServer? ForQuestion(SocketAddress from, Session? session, GameServer usual)
    {
        // Only for those a server knew, so nobody can fill this up with forged addresses.
        if (session is { Identified: true, HasTurnedBack: true } && session.Server != usual
            && !(_entries.TryGetValue(from, out var known) && known.Told == session.ToldToLoad)) _entries[session.ClientAddress] = new(session.Server, session.ToldToLoad);
        if (!_entries.TryGetValue(from, out var entry) || entry.IsOver || entry.Server is not { TakesPlayers: true, FreeSlots: > 0 }) return null;
        if (Environment.TickCount64 - entry.Asked > OneQuestion.TotalMilliseconds)
        {
            if (entry.Questions == MostQuestions) return null;
            entry.Questions++;
            entry.Asked = Environment.TickCount64;
        }
        return entry.Server;
    }

    /// <summary>Someone in a game whose clients fetch mods has sent something that is not play.</summary>
    /// <param name="session">Theirs.</param>
    /// <param name="usual">Where they would go otherwise.</param>
    public void Note(Session session, GameServer usual)
    {
        if (session is { Identified: true, HasTurnedBack: true } && session.Server != usual) _entries[session.ClientAddress] = new(session.Server, session.ToldToLoad) { AsksNothing = true };
    }

    /// <summary>The server that a client who joins was just told the map of, or whose mod it has fetched, or null.</summary>
    public GameServer? ForLogin(SocketAddress from) =>
        _entries.TryGetValue(from, out var entry) && (entry.AsksNothing ? !entry.IsOver : Environment.TickCount64 - entry.Asked < ThenJoins.TotalMilliseconds) ? entry.Server : null;

    /// <summary>They are in the game again.</summary>
    public void Forget(SocketAddress who) => _entries.TryRemove(who, out _);

    public void ForgetOld()
    {
        foreach (var (who, entry) in _entries) if (entry.IsOver) _entries.TryRemove(who, out _);
    }
}
