using System.Net;
using System.Runtime.InteropServices;

namespace Plulocity.Core.Networking;

/// <summary>Lets each address do something so many times a second. For one thread.</summary>
internal sealed class AddressLimit(int perSecond)
{
    private readonly Dictionary<uint, int> _counts = [];
    private long _second;

    public bool Allows(SocketAddress address) => Count(address) <= perSecond;

    /// <summary>How often it is in this second, with this time.</summary>
    public int Count(SocketAddress address)
    {
        var second = Environment.TickCount64 / 1000;
        // This many addresses at once are forged, and counting those is no use.
        if (second != _second || _counts.Count > 50_000) _counts.Clear();
        _second = second;
        return ++CollectionsMarshal.GetValueRefOrAddDefault(_counts, address.Host, out _);
    }
}
