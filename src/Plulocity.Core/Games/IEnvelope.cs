namespace Plulocity.Core.Games;

/// <summary>What a packet turned out to be, still in its envelope.</summary>
public enum EnvelopeKind
{
    /// <summary>Malformed, or not from whom it claims. Never passed on.</summary>
    Refused,

    /// <summary>The client is connecting from scratch. For the online server, as is.</summary>
    Start,

    /// <summary>Anything else for the online server, as is.</summary>
    Greeting,

    /// <summary>
    /// Like <see cref="Greeting"/>, but for a session the online server does not have. The server
    /// list may still give out the last one for a while after it restarts.
    /// </summary>
    UnknownSession,

    /// <summary>A packet for the client's server.</summary>
    Packet,
}

/// <param name="Kind">What it is.</param>
/// <param name="Content">For a <see cref="EnvelopeKind.Packet"/>, where in the buffer it now is.</param>
public readonly record struct Opened(EnvelopeKind Kind, Range Content = default);

/// <summary>
/// One client's connection to the online server, which some games' clients
/// greet before playing. From then on everything they send is wrapped for that server. The
/// proxy lets it do the greeting, and unwraps the rest for the server they really play on.
/// </summary>
/// <remarks>Client packets come from one thread, the others from any.</remarks>
public interface IEnvelope
{
    /// <summary>Reads a packet from the client, unwrapping it in place.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="sessions">What the online server's agent answered to <c>session</c>, the latest last.</param>
    Opened FromClient(Span<byte> packet, IReadOnlyList<byte[]> sessions);

    /// <summary>Notes a packet from the online server. False if the client should not get it.</summary>
    bool FromOnlineServer(ReadOnlySpan<byte> packet);

    /// <summary>Wraps a packet for the client. Returns its length, or 0 if they cannot be sent anything yet.</summary>
    int Wrap(ReadOnlySpan<byte> packet, Span<byte> into);

    /// <summary>
    /// What <see cref="IGame.RestoreEnvelope"/> needs to carry on from here, or null if there is
    /// nothing to carry on with yet. It may be a few seconds old by then.
    /// </summary>
    byte[]? Save();

    /// <summary>The most that wrapping adds.</summary>
    int Overhead { get; }
}
