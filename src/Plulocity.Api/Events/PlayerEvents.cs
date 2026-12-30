using System.Net;
using Plulocity.Api.Players;
using Plulocity.Api.Servers;

namespace Plulocity.Api.Events;

/// <summary>
/// Someone is arriving and needs a server. Raised before they have logged in, so only their
/// address is known, and also for people looking at the server in a list. Keep it quick.
/// </summary>
/// <param name="Address">Where they are connecting from.</param>
public sealed record ChoosingServer(IPAddress Address) : NetworkEvent
{
    /// <summary>Where they will go. Handlers may change it. One that is offline, closed or full is ignored.</summary>
    public required IGameServer Server { get; set; }
}

/// <summary>
/// Someone is about to log in, and it is known who. For bans and whitelists, as no server has let them in yet. Raised for each
/// login, also when someone joins again for a mod, but not for a move. Only in Plutonium's games: with others, servers find
/// out who someone is, and <see cref="PlayerJoined"/> is the first to tell. If a handler fails, or takes more than 5 seconds,
/// nobody gets in, as it may be the one that knows who is banned.
/// </summary>
/// <param name="Address">Where they are connecting from.</param>
/// <param name="Id">As in <see cref="IPlayer.Id"/>.</param>
/// <param name="Name">Their name.</param>
/// <param name="IsConfirmed">As in <see cref="IPlayer.IsConfirmed"/>. If not, both are only what they say.</param>
/// <param name="Server">Where they will be.</param>
public sealed record LoggingIn(IPAddress Address, string Id, string Name, bool IsConfirmed, IGameServer Server) : NetworkEvent
{
    /// <summary>
    /// Set to turn them away. They are shown this text, up to 900 characters of it, and after it the number that the proxy's
    /// log has for them, such as <c>(#12)</c>.
    /// </summary>
    public string? RefusedBecause { get; set; }
}

/// <summary>A player is in the game for the first time since joining the network.</summary>
public sealed record PlayerJoined(IPlayer Player) : NetworkEvent;

/// <summary>
/// A player was already in the game when the proxy started, because it was updated or
/// restarted under them. Raised instead of <see cref="PlayerJoined"/>.
/// </summary>
public sealed record PlayerRestored(IPlayer Player) : NetworkEvent;

/// <summary>
/// A player wrote in chat. The server has shown it already, within the last quarter of a second.
/// </summary>
/// <param name="Player">Who.</param>
/// <param name="Text">What they wrote, so do not trust it.</param>
/// <param name="ToTeam">True if only their team saw it.</param>
public sealed record PlayerChat(IPlayer Player, string Text, bool ToTeam) : NetworkEvent;

/// <summary>
/// A player's server died, and they are about to be moved to another. They are standing still
/// meanwhile, so be quick. May be raised again if they could not be moved.
/// </summary>
/// <param name="Player">Who.</param>
/// <param name="From">The server that died.</param>
public sealed record ChoosingRescue(IPlayer Player, IGameServer From) : NetworkEvent
{
    /// <summary>
    /// Where to try first. Null leaves it to the proxy, which also decides if this one cannot take them:
    /// see <c>rescue</c> in <c>network.json</c>, then servers with the same game mode.
    /// </summary>
    public IGameServer? To { get; set; }
}

/// <summary>
/// A player goes by another name than before. The oldest games let them change it while they play.
/// </summary>
/// <param name="Player">Who, with the new name.</param>
/// <param name="Before">What they were called.</param>
public sealed record PlayerRenamed(IPlayer Player, string Before) : NetworkEvent;

/// <summary>A player has left the network.</summary>
public sealed record PlayerLeft(IPlayer Player) : NetworkEvent;

/// <summary>A player is about to be moved. Not raised for rescues, which cannot be refused.</summary>
/// <param name="Player">Who.</param>
/// <param name="From">Where they are.</param>
/// <param name="To">Where they are going.</param>
public sealed record PlayerMoving(IPlayer Player, IGameServer From, IGameServer To) : NetworkEvent
{
    /// <summary>Set to refuse the move. The player is shown this text.</summary>
    public string? RefusedBecause { get; set; }
}

/// <summary>A player has been moved and is loading the new map.</summary>
/// <param name="Player">Who.</param>
/// <param name="From">Where they were.</param>
/// <param name="To">Where they are now. The same, if that server died and they are back on it.</param>
/// <param name="Rescued">True if they were moved because their server went down.</param>
public sealed record PlayerMoved(IPlayer Player, IGameServer From, IGameServer To, bool Rescued) : NetworkEvent;
