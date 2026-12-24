using System.Net;

namespace Plulocity.Core.Servers;

/// <summary>Someone a server says it has.</summary>
/// <param name="Arriving">True if they have been handed over but not shown up yet.</param>
/// <param name="Address">Their real address, or null if the server has not been told.</param>
internal sealed record Occupant(string Id, string Name, long ConnectionId, int Ping, int Score, bool IsEmulated, bool Arriving, IPEndPoint? Address)
{
    // Test players skip the login, so nobody has vouched for their address.
    public bool Matches(IPEndPoint client, long connection) =>
        ConnectionId == connection && (Address is null ? IsEmulated : Address.Address.Equals(client.Address));
}
