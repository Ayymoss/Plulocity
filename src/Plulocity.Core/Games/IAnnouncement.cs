using System.Net;

namespace Plulocity.Core.Games;

/// <summary>
/// How a game's servers get themselves listed, for games where the list goes by the address it hears from. The proxy
/// then does it in the network's place. Shared by several threads.
/// </summary>
public interface IAnnouncement
{
    /// <summary>How often to repeat it. Lists forget those they do not hear from.</summary>
    TimeSpan Interval { get; }

    /// <summary>Finds whom to tell.</summary>
    Task<IReadOnlyCollection<IPEndPoint>> FindAsync(HttpClient http, CancellationToken ct);

    /// <summary>What to tell each: that there is a server at the address this comes from.</summary>
    /// <param name="port">The port it is sent from.</param>
    IReadOnlyList<ReadOnlyMemory<byte>> Introduce(int port);

    /// <summary>
    /// For games whose servers tell each other. True if a packet is from another one, or made to look so. None of those
    /// are for the servers behind the proxy.
    /// </summary>
    /// <param name="answer">What to answer, if they asked. Must not be much longer than the question, whose sender may be forged.</param>
    bool TryAnswer(ReadOnlySpan<byte> packet, int port, out ReadOnlyMemory<byte> answer)
    {
        answer = default;
        return false;
    }

    /// <summary>
    /// For lists that have a server ask someone else about them, and enter the address which that question came from. So it
    /// has to be the proxy's, not the server's. True if a packet is from such a list.
    /// </summary>
    /// <param name="question">What to ask. Must not be much longer than the packet, whose sender may be forged.</param>
    bool TryProve(ReadOnlySpan<byte> packet, IPEndPoint from, out ReadOnlyMemory<byte> question, out IPEndPoint? whom)
    {
        question = default;
        whom = null;
        return false;
    }
}
