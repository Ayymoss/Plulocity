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
/// <param name="keys">Who knows whose key is whose.</param>
/// <param name="noMod">What servers tell them for a mod if they have none.</param>
internal sealed class ActivisionMasters(string game, (string Host, int Port) keys, string noMod, params IReadOnlyList<(string Host, int Port)> lists) : IAnnouncement
{
    // Where they are, as of the last announcement.
    private volatile IReadOnlyList<IPEndPoint> _lists = [];
    private volatile IPEndPoint? _keys;

    // As often as the games' own servers.
    public TimeSpan Interval => TimeSpan.FromMinutes(3);

    public async Task<IReadOnlyCollection<IPEndPoint>> FindAsync(HttpClient http, CancellationToken ct)
    {
        var found = new List<IPEndPoint>();
        SocketException? failure = null;
        foreach (var (host, port) in lists)
        {
            try { found.AddRange(await ResolveAsync(host, port, ct)); }
            catch (SocketException e) { failure = e; } // the other list may still be there
        }
        _lists = found;
        try { _keys = (await ResolveAsync(keys.Host, keys.Port, ct)).FirstOrDefault() ?? _keys; }
        catch (SocketException) { } // the one from last time will do
        return found.Count > 0 || failure is null ? found : throw failure;
    }

    private static async Task<IEnumerable<IPEndPoint>> ResolveAsync(string host, int port, CancellationToken ct) =>
        (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)).Take(1).Select(a => new IPEndPoint(a, port));

    /// <summary>
    /// Activision's lists ask for a login, as a player does. A server then asks about them as about any player, and they enter
    /// the port that came from.
    /// </summary>
    public bool TryProve(ReadOnlySpan<byte> packet, IPEndPoint from, out ReadOnlyMemory<byte> question, out IPEndPoint? whom)
    {
        question = default;
        whom = null;
        if (!OutOfBand.Is(packet, out var body) || !OutOfBand.TryReadCommand(body, out var name, out _) || !OutOfBand.Same(name, "getchallenge"u8)) return false;
        var address = from.Address.IsIPv4MappedToIPv6 ? from.Address.MapToIPv4() : from.Address;
        if (!_lists.Any(list => list.Port == from.Port && list.Address.Equals(address))) return false;
        whom = _keys;
        question = OutOfBand.Create($"getIpAuthorize {Random.Shared.Next()} {address} {noMod} 0");
        return true;
    }

    public IReadOnlyList<ReadOnlyMemory<byte>> Introduce(int port) => [OutOfBand.Create($"heartbeat {game}\n")];
}
