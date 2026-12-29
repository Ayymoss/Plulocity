using System.Diagnostics.CodeAnalysis;

namespace Plulocity.Core.Games;

/// <summary>What a server said about itself to a query.</summary>
/// <param name="Slots">How many it has.</param>
/// <param name="Players">Its players, in the form the query gives them.</param>
/// <param name="Name">What to call it. Null to leave the name as it is.</param>
/// <param name="Map">A plugin's text for the map in the server list, or null. Only for answers that no game goes by when someone joins.</param>
/// <param name="Mode">The same for the game mode.</param>
/// <param name="Description">A few words on the network, for browsers that show them. Null to leave them as they are.</param>
/// <param name="Modded">Whether to call it modded, in games that say so. Null to leave it as it is.</param>
public sealed record ServerStatus(int Slots, IReadOnlyList<string> Players, string? Name = null, string? Map = null, string? Mode = null, string? Description = null, bool? Modded = null);

/// <summary>A game's server queries, as in server browsers.</summary>
public interface IStatusProtocol
{
    /// <summary>Asks a server for its slots and players.</summary>
    ReadOnlyMemory<byte> Query { get; }

    /// <summary>Reads the answer. Null if it is something else.</summary>
    ServerStatus? Read(ReadOnlySpan<byte> reply);

    /// <summary>The queries that anyone may ask, and that get everyone the same answer apart from a text of their own in it.</summary>
    IReadOnlyList<string> PublicQueries { get; }

    /// <summary>Whether this one of <see cref="PublicQueries"/> is also what a game asks a server just before it joins.</summary>
    bool IsToJoin(string query) => query == "getinfo";

    /// <summary>Writes one of <see cref="PublicQueries"/>.</summary>
    /// <param name="text">What the answer repeats.</param>
    byte[] Ask(string query, string text);

    /// <summary>Reads one of <see cref="PublicQueries"/>. False if the packet is anything else.</summary>
    /// <param name="text">What the answer has to repeat. Empty if there is nothing that could safely be.</param>
    bool TryReadPublic(ReadOnlySpan<byte> packet, [NotNullWhen(true)] out string? query, out ReadOnlySpan<byte> text);

    /// <summary>Puts other numbers, and a name if there is one, into a server's answer to someone. Returns anything else unchanged.</summary>
    ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status);
}
