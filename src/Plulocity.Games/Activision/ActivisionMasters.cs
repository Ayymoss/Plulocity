using System.Net;
using System.Net.Sockets;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Activision;

/// <summary>
/// The server lists these games came with, which Activision still runs, and CoD2x's own. A list that hears "heartbeat" asks
/// that address who is there, as a player's browser does, and shows what it is told.
/// </summary>
/// <param name="game">What the servers call the game there.</param>
internal sealed class ActivisionMasters(string game, params IReadOnlyList<(string Host, int Port)> lists) : IAnnouncement
{
    // As often as the games' own servers.
    public TimeSpan Interval => TimeSpan.FromMinutes(3);

    public async Task<IReadOnlyCollection<IPEndPoint>> FindAsync(HttpClient http, CancellationToken ct)
    {
        var found = new List<IPEndPoint>();
        SocketException? failure = null;
        foreach (var (host, port) in lists)
        {
            try { found.AddRange((await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)).Take(1).Select(a => new IPEndPoint(a, port))); }
            catch (SocketException e) { failure = e; } // the other list may still be there
        }
        return found.Count > 0 || failure is null ? found : throw failure;
    }

    public IReadOnlyList<ReadOnlyMemory<byte>> Introduce(int port) => [OutOfBand.Create($"heartbeat {game}\n")];
}
