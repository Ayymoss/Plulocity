namespace Plulocity.Core.Games;

/// <summary>
/// Finds out from what one client sends to log in by which number its server will know it. It must not use another afterwards,
/// as that could be somebody else's. One for each login, as it can come in pieces.
/// </summary>
public interface ILoginReader
{
    /// <summary>Reads a <c>connect</c> packet. Has to read exactly what the server does, or say that it cannot.</summary>
    LoginNumber Read(ReadOnlySpan<byte> login);

    /// <summary>Whether that takes long enough that nobody may have it done often.</summary>
    bool IsCostly => false;
}

/// <param name="Kind">What the packet is.</param>
/// <param name="Value">As in <see cref="ClientPacket.ConnectionId"/>. Null if it cannot be read.</param>
public readonly record struct LoginNumber(LoginNumberKind Kind, long? Value = null);

/// <summary>What is known after a packet.</summary>
public enum LoginNumberKind
{
    /// <summary>The login is there as a whole.</summary>
    Whole,

    /// <summary>More of it has to come.</summary>
    Piece,

    /// <summary>A server could put it together differently. Not to be passed on.</summary>
    Refused,
}
