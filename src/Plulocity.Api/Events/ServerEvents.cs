using Plulocity.Api.Servers;

namespace Plulocity.Api.Events;

/// <summary>A plugin added a server. It may not be up yet.</summary>
public sealed record ServerAdded(IGameServer Server) : NetworkEvent;

/// <summary>A plugin removed a server. Nobody is on it any more.</summary>
public sealed record ServerRemoved(IGameServer Server) : NetworkEvent;

/// <summary>A server stopped responding. Its players are about to be rescued.</summary>
public sealed record ServerDown(IGameServer Server) : NetworkEvent;

/// <summary>A server is responding again, or for the first time if a plugin added it.</summary>
public sealed record ServerUp(IGameServer Server) : NetworkEvent;
