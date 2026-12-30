using System.Net;

namespace Plulocity.Core.Servers;

/// <summary>Someone a server says it has.</summary>
/// <param name="Id">Who they are, or <see cref="NotKnownYet"/>.</param>
/// <param name="Arriving">True if they have been handed over but not shown up yet.</param>
/// <param name="Address">Their real address, or null if the server has not been told.</param>
/// <param name="IsConfirmed">True if the proxy said who they are when they logged in, and that had been checked.</param>
internal sealed record Occupant(string Id, string Name, long ConnectionId, int Ping, int Score, bool IsEmulated, bool Arriving, IPEndPoint? Address, bool IsConfirmed = false)
{
    /// <summary>In place of the id of someone who has only just connected, in games where that takes a moment.</summary>
    public const string NotKnownYet = "-";

    // Test players skip the login, so nobody has vouched for their address.
    public bool Matches(IPEndPoint client, long connection) =>
        ConnectionId == connection && (Address is null ? IsEmulated : Address.Address.Equals(client.Address));
}
