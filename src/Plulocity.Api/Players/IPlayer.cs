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
    /// Whether they are to be muted: see <see cref="SetMutedAsync"/>. It stays true on a server that cannot do it, where everyone sees
    /// what they write: see <see cref="IGameServer.CanMute"/>.
    /// </summary>
    bool IsMuted { get; }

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
    /// <param name="target">A server, or slots reserved on one, of which this takes one. If it fails, that stays reserved.</param>
    /// <param name="options">Null for the usual.</param>
    /// <param name="cancellationToken">Gives up, unless they are already on their way.</param>
    Task<MoveResult> MoveToAsync(MoveTarget target, MoveOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Shows them a line of text. If they are still loading, they see it as soon as they are in the game. Returns false if it
    /// cannot be delivered, such as when they have left. Games only have the characters of Western European languages: of
    /// others, those with a mark lose it, and what is left becomes a question mark. What is beyond 900 characters is cut off, and
    /// a game may show less.
    /// </summary>
    Task<bool> SendMessageAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends text to the game scripts about this player, on the server they are on. A script collects it with
    /// <c>player plulocity_receive(channel)</c>; it waits while they load. Returns false if it could not be delivered,
    /// such as when no script has collected the last 64 messages on the channel.
    /// </summary>
    /// <param name="channel">Lower case letters, digits and underscores, so scripts can tell messages apart.</param>
    /// <param name="text">One line of at most 1000 characters, of those in Latin-1.</param>
    /// <param name="cancellationToken">Gives up.</param>
    /// <exception cref="ArgumentException">The channel or text is not valid.</exception>
    Task<bool> SendToScriptsAsync(string channel, string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks the game scripts about this player, on the server they are on, and waits for the answer. A script collects it with
    /// <c>player plulocity_receive(channel)</c> and answers with <c>player plulocity_answer(channel, text)</c>. Returns null if there is no
    /// answer in time, or it could not be delivered. One that comes later is dropped, but see the documentation for scripts that take
    /// more than 10 seconds longer. Answers raise no <see cref="Events.ScriptMessage"/>.
    /// </summary>
    /// <param name="channel">Lower case letters, digits and underscores, so scripts can tell questions apart.</param>
    /// <param name="text">One line of at most 1000 characters, of those in Latin-1. Empty if the channel says it all.</param>
    /// <param name="patience">How long to wait. Scripts only run once somebody has loaded the map.</param>
    /// <param name="cancellationToken">Gives up.</param>
    /// <exception cref="ArgumentException">The channel or text is not valid.</exception>
    Task<string?> AskScriptsAsync(string channel, string text, TimeSpan patience, CancellationToken cancellationToken = default);

    /// <summary>
    /// Has nobody see what they write in chat, themselves included, or ends that. It goes with them to other servers and
    /// lasts until they leave, also if the proxy restarts. Those who leave to join again, as for another mod, have left. To have it
    /// for longer, do it again on <see cref="Events.PlayerJoined"/>.
    /// The server's log still has what they write, so admin tools do too, and commands still work. Voice is not muted.
    /// </summary>
    Task<MuteResult> SetMutedAsync(bool isMuted, CancellationToken cancellationToken = default);

    /// <summary>Removes them from the network with a message, which has the same characters and length as others.</summary>
    Task<bool> DisconnectAsync(string reason, CancellationToken cancellationToken = default);
}
