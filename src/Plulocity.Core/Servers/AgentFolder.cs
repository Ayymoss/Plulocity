using System.Text;

namespace Plulocity.Core.Servers;

/// <summary>The agents that this proxy hands out. Laid out as in their image. There are none if the proxy was built without.</summary>
internal static class AgentFolder
{
    public static readonly string Path = System.IO.Path.Combine(AppContext.BaseDirectory, "agents");

    public static string Of(string game) => System.IO.Path.Combine(Path, game);

    /// <summary>What people call it. The same for all games, and for every build that somebody makes for themselves.</summary>
    public static string? Version()
    {
        try { return File.ReadAllText(System.IO.Path.Combine(Path, "VERSION")).Trim(); }
        catch (IOException) { return null; }
    }

    /// <summary>
    /// Which one it is: the SHA-256 that the build of the agents writes into each file, by which an agent also knows itself. Null if
    /// there is none for this game.
    /// </summary>
    public static string? BuildFor(string game)
    {
        const int length = 64;
        var mark = "plulocity build "u8;
        try
        {
            foreach (var file in Directory.EnumerateFiles(Of(game)))
            {
                var content = File.ReadAllBytes(file).AsSpan();
                if (content.IndexOf(mark) is >= 0 and var at && content.Length >= at + mark.Length + length) return Encoding.ASCII.GetString(content.Slice(at + mark.Length, length));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }
}
