using System.Net;

namespace Plulocity.Api.Players;

/// <summary>
/// Someone who needs a server to start on: see <see cref="INetwork.AddServerChooser(Func{Newcomer, Servers.IGameServer}, HandlerOrder)"/>. They have not logged in yet, so who they
/// are is not known. It may also be somebody who looks at the server in a list.
/// </summary>
/// <param name="Address">Where they are connecting from. Personal data.</param>
public sealed record Newcomer(IPAddress Address);
