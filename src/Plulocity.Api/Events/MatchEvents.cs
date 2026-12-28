using Plulocity.Api.Servers;

namespace Plulocity.Api.Events;

/// <summary>
/// A match finished and the final scoreboard is up. The next map starts some seconds later.
/// Not raised if nobody is on, or if the map is changed by hand.
/// </summary>
public sealed record MatchEnded(IGameServer Server) : NetworkEvent;

/// <summary>A server started a new map, or the same one again. Rounds within a match do not count.</summary>
public sealed record MatchStarted(IGameServer Server) : NetworkEvent;

/// <summary>
/// Another round of a zombies game began, or a new game went back to the first one. <see cref="IGameServer.Round"/> has it as well.
/// </summary>
public sealed record RoundStarted(IGameServer Server, int Round) : NetworkEvent;
