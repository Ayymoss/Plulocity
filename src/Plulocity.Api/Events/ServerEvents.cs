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

/// <summary>
/// A line of a server's game log, such as a kill. Only for those who subscribe to this and not to all events, as there are many.
/// If a plugin cannot keep up, the oldest are left out. They have names, ids and all that was said in them: never make them public.
/// </summary>
/// <param name="Server">Whose.</param>
/// <param name="Line">As the game wrote it, with its time in front.</param>
public sealed record GameLogged(IGameServer Server, string Line) : NetworkEvent;
