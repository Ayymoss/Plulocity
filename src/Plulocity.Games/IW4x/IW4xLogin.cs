using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.IW4x;

/// <summary><c>connect</c> with a signed message, in which is once more <c>connect id "\key\value..."</c>, as the game itself has it.</summary>
internal sealed class IW4xLogin : ILoginReader
{
    private static readonly LoginText Text = new(isSigned: true, hasIdBefore: true);

    public LoginNumber Read(ReadOnlySpan<byte> login)
    {
        if (!OutOfBand.Is(login, out var body)) return default;
        return body.Length > Command.Length && Field(body[Command.Length..]) is { IsEmpty: false } text ? Text.Read([.. login[..4], .. text]) : default;
    }

    private static ReadOnlySpan<byte> Command => "connect "u8;

    // Signature, key, token and text. Only from its own place, as whoever logs in can write what looks like it into the others.
    // Empty if there is anything else, or if it is there twice.
    private static ReadOnlySpan<byte> Field(ReadOnlySpan<byte> message)
    {
        const int text = 4, bytes = 2;
        ReadOnlySpan<byte> found = default;
        while (!message.IsEmpty)
        {
            var tag = message[0];
            if ((tag & 7) != bytes || tag >> 3 is 0 or > text) return default;
            var (length, at, shift) = (0, 1, 0);
            while (true)
            {
                if (at >= message.Length || shift > 14) return default;
                length |= (message[at] & 0x7F) << shift;
                shift += 7;
                if (message[at++] < 0x80) break;
            }
            if (length > message.Length - at) return default;
            if (tag >> 3 == text)
            {
                if (!found.IsEmpty) return default;
                found = message.Slice(at, length);
            }
            message = message[(at + length)..];
        }
        return found;
    }
}
