using System.Net;

namespace Plulocity.Api;

/// <summary>Something that happened on the network.</summary>
public abstract record ProxyEvent;

/// <summary>
/// Someone is arriving and needs a server. Raised before they have logged in, so only their
/// address is known, and also for people looking at the server in a list. Keep it quick.
/// </summary>
/// <param name="Address">Where they are connecting from.</param>
public sealed record ChoosingServer(IPAddress Address) : ProxyEvent
{
    /// <summary>Where they will go. Handlers may change it. One that is offline, closed or full is ignored.</summary>
    public required IGameServer Server { get; set; }
}

/// <summary>A player is in the game for the first time since joining the network.</summary>
public sealed record PlayerJoined(IPlayer Player) : ProxyEvent;

/// <summary>
/// A player was already in the game when the proxy started, because it was updated or
/// restarted under them. Raised instead of <see cref="PlayerJoined"/>.
/// </summary>
public sealed record PlayerRestored(IPlayer Player) : ProxyEvent;

/// <summary>A player has left the network.</summary>
public sealed record PlayerLeft(IPlayer Player) : ProxyEvent;

/// <summary>A player is about to be moved. Not raised for rescues, which cannot be refused.</summary>
/// <param name="Player">Who.</param>
/// <param name="From">Where they are.</param>
/// <param name="To">Where they are going.</param>
public sealed record PlayerMoving(IPlayer Player, IGameServer From, IGameServer To) : ProxyEvent
{
    /// <summary>Set to refuse the move. The player is shown this text.</summary>
    public string? RefusedBecause { get; set; }
}

/// <summary>A player has been moved and is loading the new map.</summary>
/// <param name="Player">Who.</param>
/// <param name="From">Where they were.</param>
/// <param name="To">Where they are now.</param>
/// <param name="Rescued">True if they were moved because their server went down.</param>
public sealed record PlayerMoved(IPlayer Player, IGameServer From, IGameServer To, bool Rescued) : ProxyEvent;

/// <summary>
/// A match finished and the final scoreboard is up. The next map starts some seconds later.
/// Not raised if nobody is on, or if the map is changed by hand.
/// </summary>
public sealed record MatchEnded(IGameServer Server) : ProxyEvent;

/// <summary>A server started a new map, or the same one again. Rounds within a match do not count.</summary>
public sealed record MatchStarted(IGameServer Server) : ProxyEvent;

/// <summary>
/// A game script called <c>plulocity_send(channel, text)</c>. Those about the same player
/// arrive in order, within about a quarter of a second.
/// </summary>
/// <param name="Server">Where the script runs.</param>
/// <param name="Player">Who it was called on, or null if it was not called on a player.</param>
/// <param name="Channel">What kind of message it is.</param>
/// <param name="Text">What it says. Players may be able to influence it, depending on the script.</param>
public sealed record ScriptMessage(IGameServer Server, IPlayer? Player, string Channel, string Text) : ProxyEvent;

/// <summary>A plugin added a server. It may not be up yet.</summary>
public sealed record ServerAdded(IGameServer Server) : ProxyEvent;

/// <summary>A plugin removed a server. Nobody is on it any more.</summary>
public sealed record ServerRemoved(IGameServer Server) : ProxyEvent;

/// <summary>A server stopped responding. Its players are about to be rescued.</summary>
public sealed record ServerDown(IGameServer Server) : ProxyEvent;

/// <summary>A server is responding again, or for the first time if a plugin added it.</summary>
public sealed record ServerUp(IGameServer Server) : ProxyEvent;
