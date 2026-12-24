namespace Plulocity.Core.Games;

/// <summary>What a server said about itself to a query.</summary>
/// <param name="Slots">How many it has.</param>
/// <param name="Players">Its players, in the form the query gives them.</param>
public sealed record ServerStatus(int Slots, IReadOnlyList<string> Players);

/// <summary>A game's server queries, as in server browsers.</summary>
public interface IStatusProtocol
{
    /// <summary>Asks a server for its slots and players.</summary>
    ReadOnlyMemory<byte> Query { get; }

    /// <summary>Reads the answer. Null if it is something else.</summary>
    ServerStatus? Read(ReadOnlySpan<byte> reply);

    /// <summary>Puts other numbers into a server's answer to someone. Returns anything else unchanged.</summary>
    ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status);
}
