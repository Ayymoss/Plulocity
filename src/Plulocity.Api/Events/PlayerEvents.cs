using System.Net;
using Plulocity.Api.Players;
using Plulocity.Api.Servers;

namespace Plulocity.Api.Events;

/// <summary>
/// Someone is about to log in, which waits for this, and it is known who. For bans and whitelists, as no server has let them in yet. Raised for each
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
/// A player wrote in chat. The server has shown it already, within the last quarter of a second, unless they are muted.
/// </summary>
/// <param name="Player">Who.</param>
/// <param name="Text">What they wrote, so do not trust it.</param>
/// <param name="ToTeam">True if only their team saw it, or would have.</param>
/// <param name="WasMuted">True if nobody saw it: see <see cref="IPlayer.SetMutedAsync"/>. Do not pass it on to others then.</param>
public sealed record PlayerChat(IPlayer Player, string Text, bool ToTeam, bool WasMuted) : NetworkEvent;

/// <summary>
/// A player's server died, and they are about to be moved to another, which waits for this. They are standing still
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
/// <param name="Player">Who. Their <see cref="IPlayer.Server"/> is where they were last.</param>
/// <param name="Reason">Why, as far as anybody can tell.</param>
public sealed record PlayerLeft(IPlayer Player, LeaveReason Reason) : NetworkEvent;

/// <summary>Why somebody left.</summary>
public enum LeaveReason
{
    /// <summary>They quit.</summary>
    Quit,
    /// <summary>They were not heard of any more, their game was started again without a word, or their server died and no other could take them.</summary>
    LostConnection,
    /// <summary>A plugin, an admin or the game itself removed them.</summary>
    Kicked,
    /// <summary>
    /// They are expected back in a moment, or once they have downloaded something: they were moved to a server with another
    /// mod, or a map that they do not have. Nothing tells if they do not come.
    /// </summary>
    JoiningAgain,
}

/// <summary>
/// A player is about to be moved, which waits for this. Not raised for rescues, which cannot be refused. If a handler fails, or
/// takes more than 5 seconds, they are not moved, as it may be the one that would have refused.
/// </summary>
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
