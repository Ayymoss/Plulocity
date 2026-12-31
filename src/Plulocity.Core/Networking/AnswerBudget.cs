using System.Net;

namespace Plulocity.Core.Networking;

/// <summary>
/// How much is sent to those nobody knows. What they ask is far shorter than the answer, and the address they give can be somebody
/// else's, who would get it all. Counted in bytes, for each neighbourhood of addresses and for all together. For any thread.
/// </summary>
/// <remarks>
/// Nothing shorter could be said instead: lists count the players in the answer, so it is the whole one or none. When there is not
/// enough for all who ask, a part is left for those who asked before that, such as the lists, and for those who ask for the first
/// time in some seconds. Somebody who forges very many addresses can use that up as well, and then it is a matter of luck.
/// </remarks>
internal sealed class AnswerBudget
{
    // Many people behind one address can still look at the server list all at once. All together is about what 100 players take up.
    private const int AtOnce = 256 << 10, PerSecond = 64 << 10, MostKept = 50_000;

    // A private address is most likely where a router or a container's network puts everyone's packets, and nobody elsewhere.
    private const int PrivateTimes = 16;

    private sealed class Pool(int atOnce, int perSecond)
    {
        private double _left = atOnce;
        private long _at = Environment.TickCount64;

        public bool Take(int length, long now)
        {
            Refill(now);
            if (_left < length) return false;
            _left -= length;
            return true;
        }
        private void Refill(long now) => (_left, _at) = (Math.Min(atOnce, _left + (now - _at) / 1000.0 * perSecond), now);
    }

    private readonly Pool _all = new(4 << 20, 2 << 20), _ofRegulars = new(2 << 20, 1 << 20), _ofFirst = new(2 << 20, 1 << 20);
    private static readonly TimeSpan BetweenRegular = TimeSpan.FromSeconds(0.5), BetweenFirst = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan Calm = TimeSpan.FromSeconds(30), BeforeFlood = TimeSpan.FromSeconds(5);
    private long _shortSince, _lastShort = long.MinValue / 2;

    private struct Place
    {
        public double Left;
        public long Since, At, LastReserved;
    }

    private readonly Lock _lock = new();
    private Dictionary<uint, Place> _of = [], _before = []; // by the first three numbers of the address

    /// <summary>False if it is not to be sent.</summary>
    public bool Allows(SocketAddress to, int length)
    {
        length += 28; // what every packet has before its content
        lock (_lock)
        {
            var now = Environment.TickCount64;
            // This many are forged. Those from before are kept once more, so that the regulars are not forgotten.
            if (_of.Count >= MostKept) (_before, _of) = (_of, []);
            var times = to.IsPrivate ? PrivateTimes : 1;
            if (!_of.TryGetValue(to.Network, out var place) && !_before.TryGetValue(to.Network, out place)) place = new() { Left = AtOnce * times, Since = now, At = now, LastReserved = long.MinValue / 2 };
            place.Left = Math.Min(AtOnce * times, place.Left + (now - place.At) / 1000.0 * PerSecond * times);
            place.At = now;
            var isFine = place.Left >= length && TakeFor(ref place, length, now);
            if (isFine) place.Left -= length;
            _of[to.Network] = place;
            return isFine;
        }
    }

    private bool TakeFor(ref Place place, int length, long now)
    {
        if (_all.Take(length, now)) return true;
        if (now - _lastShort > Calm.TotalMilliseconds) _shortSince = now;
        _lastShort = now;
        // Whoever has asked well before that may be a list, which asks again and again. A flood begins just before it.
        var isRegular = _shortSince - place.Since > BeforeFlood.TotalMilliseconds;
        var since = now - place.LastReserved;
        if (!(isRegular && since >= BetweenRegular.TotalMilliseconds && _ofRegulars.Take(length, now)) && !(since >= BetweenFirst.TotalMilliseconds && _ofFirst.Take(length, now))) return false;
        place.LastReserved = now;
        return true;
    }
}
