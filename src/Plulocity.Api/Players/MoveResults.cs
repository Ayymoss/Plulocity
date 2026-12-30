using Plulocity.Api.Servers;

namespace Plulocity.Api.Players;

/// <summary>Where to move someone: to a server, or into slots reserved on one. Either can be given as it is.</summary>
public union MoveTarget(IGameServer, IReservation);

/// <summary>How to move someone.</summary>
public sealed record MoveOptions
{
    /// <summary>Called once if they have to wait for the server, such as to tell them so.</summary>
    public Func<CancellationToken, ValueTask>? WhenWaiting { get; init; }
}

/// <summary>The player was moved.</summary>
/// <param name="HasToJoinAgain">
/// True if their game has to leave and join again at the new server, as that has another mod or other files. They go by themselves,
/// and may first have to download something. For plugins they leave, with <see cref="Events.LeaveReason.JoiningAgain"/>, and join as a new
/// <see cref="IPlayer"/> with the same id. Of a group, it is enough if one of them has to.
/// </param>
public sealed record Moved(bool HasToJoinAgain);

/// <summary>The player was not moved.</summary>
/// <param name="Kind">Why, for the plugin.</param>
/// <param name="Reason">Why, in words fit to show the player.</param>
public sealed record NotMoved(NotMovedKind Kind, string Reason);

/// <summary>Why someone was not moved.</summary>
public enum NotMovedKind
{
    /// <summary>Something else, such as that the server turned them away. The reason says what.</summary>
    Failed,
    /// <summary>The server has no room, or the reserved slots are used up or have expired.</summary>
    Full,
    /// <summary>The server is down, or did not come back from a map change in time.</summary>
    Offline,
    /// <summary><see cref="IGameServer.IsOpen"/> is false.</summary>
    Closed,
    /// <summary>A plugin refused it, or could not be asked: see <see cref="Events.PlayerMoving"/>.</summary>
    Refused,
    /// <summary>They cannot go right now, as they are loading or already being moved. It may work in a moment.</summary>
    Busy,
    /// <summary>Another move began while this one waited, so there is nothing to tell them.</summary>
    Replaced,
    /// <summary>They are on that server.</summary>
    AlreadyThere,
    /// <summary>They have left the network.</summary>
    Left,
}

/// <summary>How an attempt to move a player went.</summary>
public union MoveResult(Moved, NotMoved);

/// <summary>Some of a group were moved, but others then failed, such as by losing their connection.</summary>
/// <param name="NotMoved">Who was not, and why.</param>
public sealed record PartlyMoved(IReadOnlyDictionary<IPlayer, NotMoved> NotMoved);

/// <summary>How an attempt to move a group went.</summary>
public union GroupMoveResult(Moved, NotMoved, PartlyMoved);
