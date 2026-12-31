using System.Net;

namespace Plulocity.Core.Networking;

/// <summary>
/// Those who claim to be somebody in the game, and are not. A real player whose router gave them another port says who they are
/// at the first try, so what is wrong several times has to wait. For one thread.
/// </summary>
internal sealed class Guesses
{
    // For each player, and only at the address that it comes from: packets can be forged, and nobody else there is to wait for it.
    private const int MostWrong = 5, MostKept = 50_000;

    // For numbers that nobody has, for each address. Such a one can be that of somebody whom their server has yet to report, and
    // many people can be behind one address. There are 65,536, so it still takes hours to go through them.
    private const int MostUnknown = 100;
    private static readonly TimeSpan Counts = TimeSpan.FromSeconds(30);

    private sealed class Known
    {
        public HashSet<long> Different { get; } = [];
        public long Last = Environment.TickCount64;
        public bool IsOver => Environment.TickCount64 - Last > Counts.TotalMilliseconds;
    }
    private readonly Dictionary<(uint, long), Known> _wrong = [];
    private readonly Dictionary<uint, Known> _unknown = [];

    /// <summary>True if an address has been wrong about this player too often lately.</summary>
    public bool HasToWait(SocketAddress from, long connection) => _wrong.TryGetValue((from.Host, connection), out var known) && known.Different.Count >= MostWrong && !known.IsOver;

    /// <summary>True for an address that has tried too many numbers lately which nobody has.</summary>
    public bool HasTriedTooMany(SocketAddress from) => _unknown.TryGetValue(from.Host, out var known) && known.Different.Count >= MostUnknown && !known.IsOver;

    /// <summary>Takes note of a claim that did not fit. The same one again does not count, as a game that was forgotten goes on with it.</summary>
    /// <param name="from">Who claims it.</param>
    /// <param name="connection">Whom they claim to be.</param>
    /// <param name="counters">What else they said.</param>
    public void Note(SocketAddress from, long connection, int counters) => Note(_wrong, (from.Host, connection), counters, MostWrong);

    /// <summary>Takes note of a number that nobody has.</summary>
    public void NoteUnknown(SocketAddress from, long connection) => Note(_unknown, from.Host, connection, MostUnknown);

    private static void Note<TKey>(Dictionary<TKey, Known> all, TKey who, long what, int most) where TKey : notnull
    {
        if (all.Count >= MostKept) all.Clear();
        if (!all.TryGetValue(who, out var known) || known.IsOver) all[who] = known = new();
        if (known.Different.Count < most) known.Different.Add(what);
        known.Last = Environment.TickCount64;
    }
}
