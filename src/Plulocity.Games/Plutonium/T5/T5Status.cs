using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.T5;

/// <summary>
/// The <c>getinfo</c> query, which is the only one T5 answers. It gives a number of players and
/// not who they are, and in Plutonium's version the first key has no backslash before it.
/// </summary>
internal sealed class T5Status() : OutOfBandStatus("getinfo")
{
    private const string Header = "infoResponse\n";

    // What the online server tells the game's own browser: one of these, its session id, then its settings or its players.
    private enum BrowserAnswer : byte { Summary = 3, Settings = 5, Scoreboard = 7, QuickMatch = 9 }
    private const int BrowserHeader = 1 + 8;

    public override ReadOnlyMemory<byte> Query { get; } = OutOfBand.Create("getinfo x");

    /// <summary>Always null, because the players are not in it.</summary>
    public override ServerStatus? Read(ReadOnlySpan<byte> reply) => null;

    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        if (!OutOfBand.Is(packet.Span, out var body)) return packet;
        if (body.Length >= BrowserHeader)
        {
            if ((BrowserAnswer)body[0] is BrowserAnswer.Summary or BrowserAnswer.Settings or BrowserAnswer.QuickMatch) return ReplaceSettings(body, status);
            if ((BrowserAnswer)body[0] is BrowserAnswer.Scoreboard) return ReplacePlayers(body, status);
        }
        if (!body.StartsWith("infoResponse\n"u8)) return packet;
        var info = '\\' + Encoding.Latin1.GetString(body)[Header.Length..];
        info = InfoString.Replace(info, "hostname", status.Name);
        info = InfoString.Set(info, "clients", status.Players.Count.ToString(CultureInfo.InvariantCulture));
        info = InfoString.Set(info, "com_maxclients", status.Slots.ToString(CultureInfo.InvariantCulture));
        return OutOfBand.Create(Header + info[1..]);
    }

    private static byte[] ReplaceSettings(ReadOnlySpan<byte> body, ServerStatus status)
    {
        var slots = status.Slots.ToString(CultureInfo.InvariantCulture);
        var info = InfoString.Set(Encoding.Latin1.GetString(body[BrowserHeader..]), "sv_maxclients", slots);
        info = InfoString.Replace(info, "com_maxclients", slots);
        // A quick match is picked by these, so they stay the real ones there.
        if ((BrowserAnswer)body[0] is not BrowserAnswer.QuickMatch)
        {
            foreach (var key in (ReadOnlySpan<string>)["mapname", "ui_mapname"]) info = InfoString.Replace(info, key, status.Map);
            foreach (var key in (ReadOnlySpan<string>)["g_gametype", "gametype", "ui_gametype"]) info = InfoString.Replace(info, key, status.Mode);
        }
        return OutOfBand.Create(Encoding.Latin1.GetString(body[..BrowserHeader]) + info);
    }

    // Seven numbers, of which the first is their team, and their name, with their clan's before it in brackets.
    private const int NumbersBeforeName = 7;
    private const string Elsewhere = "3 1 0 0 0 0 0 "; // on no team, as the game itself says of those it has no score of

    /// <summary>Leaves out bots, and adds those on other servers.</summary>
    private static byte[] ReplacePlayers(ReadOnlySpan<byte> body, ServerStatus status)
    {
        var missing = status.Players.ToList();
        var text = new StringBuilder(Encoding.Latin1.GetString(body[..BrowserHeader]));
        foreach (var line in Encoding.Latin1.GetString(body[BrowserHeader..]).TrimEnd('\0').Split('\n'))
        {
            if (line.Split(' ', NumbersBeforeName + 1) is not { Length: NumbersBeforeName + 1 } fields) continue;
            var name = fields[^1];
            var at = missing.FindIndex(p => name == p || name.StartsWith('[') && name.EndsWith(']' + p, StringComparison.Ordinal));
            if (at < 0) continue;
            missing.RemoveAt(at);
            text.Append(line).Append('\n');
        }
        foreach (var player in missing) text.Append(Elsewhere).Append(player).Append('\n');
        return OutOfBand.Create(text.ToString());
    }
}
