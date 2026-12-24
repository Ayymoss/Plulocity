namespace Plulocity.Games.Quake3;

/// <summary>The engine's \key\value\key\value strings.</summary>
internal static class InfoString
{
    public static string? Get(string info, string key)
    {
        var parts = info.Split('\\');
        return Find(parts, key) is >= 0 and var at ? parts[at] : null;
    }

    public static string Set(string info, string key, string value)
    {
        var parts = info.Split('\\');
        if (Find(parts, key) is not (>= 0 and var at)) return $"{info}\\{key}\\{value}";
        parts[at] = value;
        return string.Join('\\', parts);
    }

    private static int Find(string[] parts, string key)
    {
        for (var i = 1; i + 1 < parts.Length; i += 2) if (parts[i] == key) return i + 1;
        return -1;
    }
}
