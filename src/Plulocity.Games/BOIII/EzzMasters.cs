using System.Net;
using System.Net.Sockets;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.BOIII;

/// <summary>BOIII's master servers. They list the address a heartbeat comes from, once that answers their question.</summary>
internal sealed class EzzMasters : IAnnouncement
{
    private const int Port = 20810;
    private static readonly string[] Hosts = ["master.ezz.lol", "m.ezz.lol"];
    private static readonly byte[] Heartbeat = OutOfBand.Create("heartbeat T7");

    // As the game's servers do.
    public TimeSpan Interval => TimeSpan.FromMinutes(5);

    public async Task<IReadOnlyCollection<IPEndPoint>> FindAsync(HttpClient http, CancellationToken ct)
    {
        // Both may be the same machine, and one of them gone.
        var found = new HashSet<IPEndPoint>();
        SocketException? failure = null;
        foreach (var host in Hosts)
        {
            try { found.UnionWith((await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)).Select(a => new IPEndPoint(a, Port))); }
            catch (SocketException e) { failure = e; }
        }
        return found.Count > 0 || failure is null ? found : throw failure;
    }

    public IReadOnlyList<ReadOnlyMemory<byte>> Introduce(int port) => [Heartbeat];
}
