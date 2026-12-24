using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.T5;

/// <summary>
/// The <c>getinfo</c> query, which is the only one T5 answers. It gives a number of players and
/// not who they are, and in Plutonium's version the first key has no backslash before it.
/// </summary>
internal sealed class T5Status : IStatusProtocol
{
    private const string Header = "infoResponse\n";

    public ReadOnlyMemory<byte> Query { get; } = OutOfBand.Create("getinfo x");

    /// <summary>Always null, because the players are not in it.</summary>
    public ServerStatus? Read(ReadOnlySpan<byte> reply) => null;

    public ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        if (!OutOfBand.Is(packet.Span, out var body) || !body.StartsWith("infoResponse\n"u8)) return packet;
        var info = '\\' + Encoding.Latin1.GetString(body)[Header.Length..];
        info = InfoString.Set(info, "clients", status.Players.Count.ToString(CultureInfo.InvariantCulture));
        info = InfoString.Set(info, "com_maxclients", status.Slots.ToString(CultureInfo.InvariantCulture));
        return OutOfBand.Create(Header + info[1..]);
    }
}
