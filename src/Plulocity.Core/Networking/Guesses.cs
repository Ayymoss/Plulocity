using System.Net;

namespace Plulocity.Core.Networking;

/// <summary>
/// Those who claim to be somebody in the game, and are not. A real player whose router gave them another port says who they are
/// at the first try, so an address that is wrong several times has to wait. For one thread.
/// </summary>
internal sealed class Guesses
{
    // A number that nobody has can be that of somebody whom their server has yet to report, and many people can be behind one
    // address. There are 65,536, so it still takes hours to go through them.
    private const int MostWrong = 5, MostUnknown = 100, MostKept = 50_000;
    private static readonly TimeSpan Counts = TimeSpan.FromSeconds(30);

    private sealed class Known
    {
        public HashSet<(long, int)> Wrong { get; } = [];
        public HashSet<long> Unknown { get; } = [];
        public long Last;
    }
    private readonly Dictionary<uint, Known> _of = [];

    /// <summary>True for an address that has been wrong too often lately.</summary>
    public bool HasToWait(SocketAddress from) => _of.TryGetValue(from.Host, out var known) && (known.Wrong.Count >= MostWrong || known.Unknown.Count >= MostUnknown) && !IsOver(known.Last);

    /// <summary>Takes note of a claim that was wrong. The same one again does not count, as a game that was forgotten goes on with it.</summary>
    /// <param name="from">Who claims it.</param>
    /// <param name="connection">Whom they claim to be.</param>
    /// <param name="counters">What else they said, if somebody has that number and it did not fit. Null if nobody has.</param>
    public void Note(SocketAddress from, long connection, int? counters)
    {
        if (_of.Count >= MostKept) _of.Clear();
        if (!_of.TryGetValue(from.Host, out var known) || IsOver(known.Last)) _of[from.Host] = known = new();
        if (counters is { } those) known.Wrong.Add((connection, those)); else known.Unknown.Add(connection);
        known.Last = Environment.TickCount64;
    }

    private static bool IsOver(long last) => Environment.TickCount64 - last > Counts.TotalMilliseconds;
}
