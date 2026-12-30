using System.Text;

namespace Plulocity.Core;

/// <summary>Text for games, which have one byte for each character.</summary>
internal static class GameText
{
    private static readonly Dictionary<char, string> Others = new()
    {
        ['‘'] = "'", ['’'] = "'", ['‚'] = ",", ['“'] = "\"", ['”'] = "\"", ['„'] = "\"", ['–'] = "-", ['—'] = "-", ['−'] = "-", ['…'] = "...", ['•'] = "*", ['€'] = "EUR", ['\u202F'] = " ", ['\u2009'] = " ",
        ['ł'] = "l", ['Ł'] = "L", ['đ'] = "d", ['Đ'] = "D", ['ı'] = "i", ['œ'] = "oe", ['Œ'] = "OE", ['ẞ'] = "SS",
    };

    // Without a system's own tables, as the proxy runs without them, .NET cannot take the marks off.
    private const string Marked =
        "ĀāĂăĄąĆćĈĉĊċČčĎďĒēĔĕĖėĘęĚěĜĝĞğĠġĢģĤĥĨĩĪīĬĭĮįİĴĵĶķĹĺĻļĽľŃńŅņŇňŌōŎŏŐőŔŕŖŗŘřŚśŜŝŞşŠšŢţŤťŨũŪūŬŭŮůŰűŲųŴŵŶŷŸŹźŻżŽžȘș" +
        "ȚțẠạẢảẤấẦầẨẩẪẫẬậẮắẰằẲẳẴẵẶặẸẹẺẻẼẽẾếỀềỂểỄễỆệỈỉỊịỌọỎỏỐốỒồỔổỖỗỘộỚớỜờỞởỠỡỢợỤụỦủỨứỪừỬửỮữỰựỲỳỴỵỶỷỸỹ";
    private const string Plain =
        "AaAaAaCcCcCcCcDdEeEeEeEeEeGgGgGgGgHhIiIiIiIiIJjKkLlLlLlNnNnNnOoOoOoRrRrRrSsSsSsSsTtTtUuUuUuUuUuUuWwYyYZzZzZzSs" +
        "TtAaAaAaAaAaAaAaAaAaAaAaAaEeEeEeEeEeEeEeEeIiIiOoOoOoOoOoOoOoOoOoOoOoOoUuUuUuUuUuUuUuYyYyYyYy";

    /// <summary>For people to read: what a game does not have becomes what is closest to it.</summary>
    public static byte[] ToRead(string text)
    {
        if (text.All(IsKnown)) return Encoding.Latin1.GetBytes(text);
        var known = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value <= 0xFF) known.Append((char)rune.Value);
            else if (rune.IsBmp && Others.TryGetValue((char)rune.Value, out var other)) known.Append(other);
            else if (rune.IsBmp && Marked.IndexOf((char)rune.Value, StringComparison.Ordinal) is >= 0 and var at) known.Append(Plain[at]);
            else if (Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.NonSpacingMark) known.Append('?');
        }
        return Encoding.Latin1.GetBytes(known.ToString());
    }

    /// <summary>For games to work with, where another character would be a mistake.</summary>
    /// <exception cref="ArgumentException">There is one that they do not have.</exception>
    public static byte[] Exactly(string text, string parameter) => text.All(IsKnown) ? Encoding.Latin1.GetBytes(text)
        : throw new ArgumentException($"games do not have the character '{text.First(c => !IsKnown(c))}'. Use those in Latin-1", parameter);

    public static string From(ReadOnlySpan<byte> text) => Encoding.Latin1.GetString(text);

    private static bool IsKnown(char c) => c <= '\xFF';
}
