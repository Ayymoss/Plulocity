using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.T5;

/// <summary>
/// The <c>getinfo</c> query, which is the only one T5 answers. It gives a number of players and
/// not who they are, and in Plutonium's version the first key has no backslash before it.
/// </summary>
internal sealed class T5Status() : OutOfBandStatus("getinfo")
{
    private const string Header = "infoResponse\n";

    // What the listed server tells the game's own browser: this, its session id, then its settings. No players.
    private const byte BrowserAnswer = 3;
    private const int BrowserHeader = 1 + 8;

    public override ReadOnlyMemory<byte> Query { get; } = OutOfBand.Create("getinfo x");

    /// <summary>Always null, because the players are not in it.</summary>
    public override ServerStatus? Read(ReadOnlySpan<byte> reply) => null;

    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        if (!OutOfBand.Is(packet.Span, out var body)) return packet;
        if (body.Length > BrowserHeader && body[0] == BrowserAnswer) return ReplaceSlots(body, status);
        if (!body.StartsWith("infoResponse\n"u8)) return packet;
        var info = '\\' + Encoding.Latin1.GetString(body)[Header.Length..];
        info = InfoString.Replace(info, "hostname", status.Name);
        info = InfoString.Set(info, "clients", status.Players.Count.ToString(CultureInfo.InvariantCulture));
        info = InfoString.Set(info, "com_maxclients", status.Slots.ToString(CultureInfo.InvariantCulture));
        return OutOfBand.Create(Header + info[1..]);
    }

    private static byte[] ReplaceSlots(ReadOnlySpan<byte> body, ServerStatus status)
    {
        var info = InfoString.Set(Encoding.Latin1.GetString(body[BrowserHeader..]), "sv_maxclients", status.Slots.ToString(CultureInfo.InvariantCulture));
        return OutOfBand.Create(Encoding.Latin1.GetString(body[..BrowserHeader]) + info);
    }
}
