using System.Net;

namespace Plulocity.Core.Networking;

/// <summary>
/// Those who claim to be somebody in the game, and are not. A real player whose router gave them another port says who they are
/// at the first try, so an address that is wrong several times has to wait. For one thread.
/// </summary>
internal sealed class Guesses
{
    private const int MostWrong = 5, MostKept = 50_000;
    private static readonly TimeSpan Counts = TimeSpan.FromSeconds(30);

    private readonly Dictionary<uint, (HashSet<(long, int)> Wrong, long Last)> _of = [];

    /// <summary>True for an address that has been wrong too often lately.</summary>
    public bool HasToWait(SocketAddress from) => _of.TryGetValue(from.Host, out var known) && known.Wrong.Count >= MostWrong && !IsOver(known.Last);

    /// <summary>Takes note of a claim that was wrong. The same one again does not count, as a game that was forgotten goes on with it.</summary>
    /// <param name="from">Who claims it.</param>
    /// <param name="connection">Whom they claim to be.</param>
    /// <param name="counters">What else they said, if that was what was wrong. Otherwise 0.</param>
    public void Note(SocketAddress from, long connection, int counters)
    {
        if (_of.Count >= MostKept) _of.Clear();
        if (!_of.TryGetValue(from.Host, out var known) || IsOver(known.Last)) known = ([], 0);
        if (known.Wrong.Count < MostWrong) known.Wrong.Add((connection, counters));
        _of[from.Host] = (known.Wrong, Environment.TickCount64);
    }

    private static bool IsOver(long last) => Environment.TickCount64 - last > Counts.TotalMilliseconds;
}
