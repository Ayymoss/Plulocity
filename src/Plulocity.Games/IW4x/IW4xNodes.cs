using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.IW4x;

/// <summary>
/// IW4x servers call each other nodes, and exchange the addresses of those they know. The server list finds them that
/// way. They also send a heartbeat to dp.iw4x.io, but in our tests it had no effect.
/// </summary>
internal sealed class IW4xNodes : IAnnouncement
{
    private const int Protocol = 153;
    private const string List = "https://master.iw4x.io/v1/servers/iw4x?protocol=153";

    private static readonly byte[] Question = OutOfBand.Create("nodeListRequest\n");

    // Three minutes in the game too, and they forget a server after six.
    public TimeSpan Interval => TimeSpan.FromMinutes(3);

    public async Task<IReadOnlyCollection<IPEndPoint>> FindAsync(HttpClient http, CancellationToken ct)
    {
        using var list = JsonDocument.Parse(await http.GetByteArrayAsync(List, ct));
        var found = new HashSet<IPEndPoint>();
        foreach (var server in list.RootElement.GetProperty("servers").EnumerateArray())
            if (server.TryGetProperty("ip", out var ip) && ip.ValueKind == JsonValueKind.String && IPAddress.TryParse(ip.GetString(), out var address) && address.AddressFamily == AddressFamily.InterNetwork
                && server.TryGetProperty("port", out var number) && number.TryGetUInt16(out var port) && port != 0)
                found.Add(new(address, port));
        return found;
    }

    public IReadOnlyList<ReadOnlyMemory<byte>> Introduce(int port) => [Question, Describe(port)];

    public bool TryAnswer(ReadOnlySpan<byte> packet, int port, out ReadOnlyMemory<byte> answer)
    {
        answer = default;
        if (!OutOfBand.Is(packet, out var body)) return false;
        var name = OutOfBand.Name(body);
        if (OutOfBand.Same(name, "nodeListResponse"u8)) return true;
        if (!OutOfBand.Same(name, "nodeListRequest"u8)) return false;
        answer = Describe(port);
        return true;
    }

    // A Protocol Buffers message: its port (field 2), that it is a server (3), and the game's version (4). The game's
    // servers add others they know (1), which would make this long enough to flood someone with.
    private static byte[] Describe(int port) => [.. OutOfBand.Create("nodeListResponse\n"), 2 << 3, .. Number(port), 3 << 3, 1, 4 << 3, .. Number(Protocol)];

    private static byte[] Number(int value) => value < 0x80 ? [(byte)value] : [(byte)(value | 0x80), .. Number(value >> 7)];
}
