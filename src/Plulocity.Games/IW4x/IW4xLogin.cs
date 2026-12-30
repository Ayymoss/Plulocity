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
        var command = "connect "u8;
        // The one that opens the packet, and one in it. If there seem to be more, it is not certain which of them the server takes.
        var at = body.Length > 1 ? body[1..].IndexOf(command) + 1 : 0;
        return at < 1 || body[(at + 1)..].IndexOf(command) >= 0 ? default : Text.Read([.. login[..4], .. body[at..]]);
    }
}
