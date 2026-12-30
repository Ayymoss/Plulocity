using System.Net;
using Plulocity.Api.Servers;

namespace Plulocity.Api.Players;

/// <summary>Someone in the game. The same object stays with them as they move between servers.</summary>
public interface IPlayer
{
    /// <summary>Who they are to the game's own login service, such as their Plutonium user id. Stays the same between visits.</summary>
    string Id { get; }

    /// <summary>
    /// Whether <see cref="Id"/> is certain. If not, someone else may have claimed it. False in a network in offline mode, in games
    /// that do not check it, and for someone without an id. Ask this before you give anyone rights by their id.
    /// </summary>
    bool IsConfirmed { get; }

    /// <summary>Their name. Some games let them change it while they play: see <see cref="Events.PlayerRenamed"/>.</summary>
    string Name { get; }

    /// <summary>Their real address. Treat it as personal data.</summary>
    IPAddress Address { get; }

    /// <summary>Their ping to the current server, in milliseconds.</summary>
    int Ping { get; }

    /// <summary>Their score on the current server. Starts again when they move.</summary>
    int Score { get; }

    /// <summary>Where they are.</summary>
    IGameServer Server { get; }

    /// <summary>False once they have left the network.</summary>
    bool IsConnected { get; }

    /// <summary>
    /// Whether they may do something. Plugins decide, see <see cref="INetwork.AddPermissionSource"/>.
    /// </summary>
    /// <param name="permission">A name such as <c>myplugin.kick</c>.</param>
    /// <param name="otherwise">The answer if no plugin has one.</param>
    bool HasPermission(string permission, bool otherwise = false);

    /// <summary>
    /// Moves them to another server. They see a map change. If it fails they stay where they are. If that server is just
    /// starting a map, this tries again for up to 10 seconds, while they play on.
    /// </summary>
    Task<MoveResult> MoveToAsync(IGameServer target, CancellationToken cancellationToken = default);

    /// <summary>The same, for a move that they have asked for.</summary>
    /// <param name="target">Where to.</param>
    /// <param name="whenWaiting">Called once if they have to wait, to tell them so.</param>
    /// <param name="cancellationToken">Gives up.</param>
    Task<MoveResult> MoveToAsync(IGameServer target, Func<Task>? whenWaiting, CancellationToken cancellationToken = default);

    /// <summary>Moves them into a reserved slot. If it fails, the slot stays reserved.</summary>
    Task<MoveResult> MoveToAsync(IReservation reservation, CancellationToken cancellationToken = default);

    /// <summary>Shows them a line of text. Returns false if they are not able to see it, such as while loading.</summary>
    Task<bool> SendMessageAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends text to the game scripts about this player, on the server they are on. A script collects it with
    /// <c>player plulocity_receive(channel)</c>; it waits while they load. Returns false if it could not be delivered,
    /// such as when no script has collected the last 64 messages on the channel.
    /// </summary>
    /// <param name="channel">Lower case letters, digits and underscores, so scripts can tell messages apart.</param>
    /// <param name="text">One line of at most 1000 characters.</param>
    /// <param name="cancellationToken">Gives up.</param>
    /// <exception cref="ArgumentException">The channel or text is not valid.</exception>
    Task<bool> SendToScriptsAsync(string channel, string text, CancellationToken cancellationToken = default);

    /// <summary>Removes them from the network with a message.</summary>
    Task<bool> DisconnectAsync(string reason, CancellationToken cancellationToken = default);
}
