using System.Text.RegularExpressions;

namespace Plulocity.Core.Servers;

/// <summary>Messages from plugins to game scripts. The other direction arrives with players' commands.</summary>
internal static partial class ScriptChannel
{
    private const int MaxText = 1000; // the agent's limit

    public static async Task<bool> SendAsync(AgentLink agent, string to, string channel, string text, CancellationToken ct)
    {
        Check(channel, text, MaxText);
        return await agent.SendAsync("script", ct, $"{to},{channel}", GameText.Exactly(text, nameof(text))) is AgentOk;
    }

    /// <exception cref="ArgumentException">One of them is not valid.</exception>
    public static void Check(string channel, string text, int longest)
    {
        if (!ValidName.IsMatch(channel)) throw new ArgumentException("use 1 to 32 lower case letters, digits and underscores", nameof(channel));
        if (text.Length > longest || text.Any(char.IsControl)) throw new ArgumentException($"use one line of at most {longest} characters", nameof(text));
        _ = GameText.Exactly(text, nameof(text));
    }

    [GeneratedRegex("^[a-z0-9_]{1,32}$")]
    private static partial Regex ValidName { get; }
}
