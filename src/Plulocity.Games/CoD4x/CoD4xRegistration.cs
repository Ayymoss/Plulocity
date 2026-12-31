using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.CoD4x;

/// <summary>
/// Registers a network with CoD4x's lists as its servers do (<c>sv_main.c</c> of CoD4x_Server): each is sent what a server
/// answers Steam's query with, over TCP. One that asks for the token gets a hash of it and of a text of the list's own.
/// </summary>
internal sealed class CoD4xRegistration : IRegistration
{
    private const int FirstOfToken = 8, SecretLength = 31, LongestReply = 16384;
    private const int Info = 1, Token = 2, End = 0; // what the parts of a message are
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(3), Limit = TimeSpan.FromSeconds(20), Politeness = TimeSpan.FromSeconds(3);
    private static readonly string[] Lists = (Environment.GetEnvironmentVariable("PLULOCITY_TEST_COD4X") ?? "cod4master.cod4x.ovh:20810;cod4master.ax-servers.hu:20810").Split(';');

    private readonly Dictionary<string, string> _challenges = []; // of the lists that want the token
    private readonly int _id = RandomNumberGenerator.GetInt32(int.MaxValue);
    private readonly string _secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(SecretLength));
    private int _sent;

    public string Key => "token from http://cod4master.cod4x.ovh";

    /// <param name="Asks">For the token, as each does the first time.</param>
    private sealed record Reply(string? Problem, TimeSpan Again, bool Asks = false);

    public async Task<RegistrationResult> RegisterAsync(ListEntry entry, string key, CancellationToken ct)
    {
        if (Describe(entry) is not { } info) return new("its default server does not answer queries", TimeSpan.FromSeconds(5));
        var replies = await Task.WhenAll(Lists.Select(async list =>
        {
            var reply = await RegisterAsync(list, entry.Listen, info, key.Trim(), ct);
            if (!reply.Asks) return reply;
            await Task.Delay(Politeness, ct);
            return await RegisterAsync(list, entry.Listen, info, key.Trim(), ct);
        }));
        // Browsers ask one of them, and they are often not all there.
        return new(replies.Any(r => r.Problem is null) ? null : string.Join("; ", replies.Select(r => r.Problem).Distinct()), replies.Min(r => r.Again));
    }

    private async Task<Reply> RegisterAsync(string list, IPEndPoint listen, byte[] info, string key, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            // The entry's address is the one this comes from.
            var address = new Uri($"tcp://{list}");
            using var tcp = new TcpClient(new IPEndPoint(listen.Address, 0));
            await tcp.ConnectAsync(address.Host, address.Port, limit.Token);
            var stream = tcp.GetStream();
            await stream.WriteAsync(Compose(listen.Port, info, key, _challenges.GetValueOrDefault(list)), limit.Token);
            var reply = new byte[LongestReply];
            var length = await stream.ReadAtLeastAsync(reply, reply.Length, throwOnEndOfStream: false, limit.Token);
            return Understand(list, reply.AsSpan(0, length));
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested) { return new($"{list} cannot be reached", Interval); }
    }

    /// <summary>What a server answers Steam's query with, and at the end what only lists are told.</summary>
    private byte[]? Describe(ListEntry entry)
    {
        // The port is the last thing before the asker's text.
        if (entry.Answer("TSource Engine Query") is not ({ Length: > 7 } before, { } after) || entry.Answer("getstatus") is not { } status) return null;
        BinaryPrimitives.WriteUInt16LittleEndian((before = [.. before]).AsSpan(^2), (ushort)entry.Listen.Port);
        _ = int.TryParse(InfoString.Get(Encoding.Latin1.GetString(status.Before).Split('\n').ElementAtOrDefault(1) ?? "", "build"), out var build);
        return [.. before, .. after, .. Number(_id), .. Number(build), .. Text(_secret)];
    }

    private byte[] Compose(int port, byte[] info, string key, string? challenge) =>
    [
        .. OutOfBand.Create("heartbeat COD-4\0"), .. BitConverter.GetBytes((ushort)port), .. Number(_sent++),
        .. challenge is null ? [] : Part([.. Number(Token), .. Encoding.Latin1.GetBytes(key[..Math.Min(FirstOfToken, key.Length)]), .. Text(Convert.ToHexString(SHA256.HashData(Encoding.Latin1.GetBytes($"{key}.{challenge}"))))]),
        .. Part([.. Number(Info), .. info]), .. Part(Number(End)),
    ];

    private static byte[] Number(int value) => BitConverter.GetBytes(value);
    private static byte[] Text(string text) => [.. Encoding.Latin1.GetBytes(text), 0];
    private static byte[] Part(byte[] content) => [.. Number(content.Length), .. content];

    // A name, a number, and then parts, of which the first number says what they are. Those that order a server to restart
    // or to show a text are not for a proxy.
    private Reply Understand(string list, ReadOnlySpan<byte> reply)
    {
        ReadOnlySpan<byte> expected = [0xFF, 0xFF, 0xFF, 0xFF, .. "masterHeartbeatResponse\0"u8];
        if (!reply.StartsWith(expected)) return new($"{list} gave no answer", Interval);
        reply = reply[expected.Length..];
        if (reply.Length < 4) return new($"{list} gave no answer", Interval);
        reply = reply[4..];
        while (reply.Length >= 8 && BinaryPrimitives.ReadInt32LittleEndian(reply) is >= 4 and var length && length <= reply.Length - 4)
        {
            var part = reply.Slice(4, length);
            reply = reply[(4 + length)..];
            if (BinaryPrimitives.ReadInt32LittleEndian(part) != 1 || length < 8) continue;
            var text = part[8..];
            var rest = Encoding.Latin1.GetString(text.IndexOf((byte)0) is >= 0 and var end ? text[..end] : text);
            switch (BinaryPrimitives.ReadInt32LittleEndian(part[4..]))
            {
                case 1: return new(null, Interval);
                case 2: return new($"{list} has banned this address: {rest}", Interval);
                case 3: _challenges[list] = rest; return new($"{list} asks for the token", Interval, Asks: true);
                case 5: _challenges[list] = rest; return new($"{list} is not ready", TimeSpan.FromMinutes(5));
                case 4 when _challenges.GetValueOrDefault(list) == rest: return new($"{list} does not accept its token", TimeSpan.FromHours(1));
                case 4: _challenges[list] = rest; return new($"{list} asks for the token again", Interval, Asks: true);
                default: return new($"{list} did not register it", Interval);
            }
        }
        return new($"{list} gave no answer", Interval);
    }
}
