using System.Net;

namespace Plulocity.Core.Networking;

/// <summary>
/// How much is sent to those nobody knows. What they ask is far shorter than the answer, and the address they give can be somebody
/// else's, who would get it all. Counted in bytes, for each neighbourhood of addresses and for all together. For any thread.
/// </summary>
internal sealed class AnswerBudget
{
    // Many people behind one address can still look at the server list all at once. All together is about what 100 players take up.
    private const int AtOnce = 256 << 10, PerSecond = 64 << 10, AllAtOnce = 8 << 20, AllPerSecond = 4 << 20, MostKept = 50_000;

    private readonly Lock _lock = new();
    private readonly Dictionary<uint, (double Left, long At)> _of = []; // by the first three numbers of the address
    private (double Left, long At) _all = (AllAtOnce, Environment.TickCount64);

    /// <summary>False if it is not to be sent.</summary>
    public bool Allows(SocketAddress to, int length)
    {
        length += 28; // what every packet has before its content
        lock (_lock)
        {
            var now = Environment.TickCount64;
            // This many are forged. The limit for all is still there.
            if (_of.Count >= MostKept) _of.Clear();
            var place = to.Network;
            var own = Refill(_of.TryGetValue(place, out var known) ? known : (AtOnce, now), PerSecond, AtOnce, now);
            _all = Refill(_all, AllPerSecond, AllAtOnce, now);
            var isFine = own.Left >= length && _all.Left >= length;
            if (isFine) (own.Left, _all.Left) = (own.Left - length, _all.Left - length);
            _of[place] = own;
            return isFine;
        }
    }

    private static (double Left, long At) Refill((double Left, long At) budget, int perSecond, int most, long now) => (Math.Min(most, budget.Left + (now - budget.At) / 1000.0 * perSecond), now);
}
