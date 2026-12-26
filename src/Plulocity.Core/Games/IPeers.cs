using System.Net;

namespace Plulocity.Core.Games;

/// <summary>A game's servers among each other, where anyone who knows one can ask it for more. Shared by several threads.</summary>
public interface IPeers
{
    /// <summary>How often to tell the others. They forget those they do not hear from.</summary>
    TimeSpan Interval { get; }

    /// <summary>Finds servers to tell. Any that can be reached will do, as they pass it on.</summary>
    Task<IReadOnlyCollection<IPEndPoint>> FindAsync(HttpClient http, CancellationToken ct);

    /// <summary>What to tell each: that there is a server at the address this comes from.</summary>
    /// <param name="port">The port it is sent from.</param>
    IReadOnlyList<ReadOnlyMemory<byte>> Introduce(int port);

    /// <summary>True if a packet is from another server, or made to look so. None of those are for the servers behind the proxy.</summary>
    /// <param name="answer">What to answer, if they asked. Must not be much longer than the question, whose sender may be forged.</param>
    bool TryAnswer(ReadOnlySpan<byte> packet, int port, out ReadOnlyMemory<byte> answer);
}
