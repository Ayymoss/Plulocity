using System.Diagnostics.CodeAnalysis;
using System.Net;
using Plulocity.Api.Players;

namespace Plulocity.Api.Servers;

/// <summary>A game server behind the proxy.</summary>
public interface IGameServer
{
    /// <summary>Its unique name.</summary>
    string Name { get; }

    /// <summary>False once the server has stopped responding.</summary>
    bool IsOnline { get; }

    /// <summary>
    /// True while the game runs but the agent in it does not, as after an update of the game that the agent does not know. Then
    /// <see cref="IsOnline"/> is false. People may be playing there, but nobody can be moved there or away, and nothing is known of it.
    /// </summary>
    bool IsWithoutAgent { get; }

    /// <summary>Where the proxy reaches the game.</summary>
    IPEndPoint Address { get; }

    /// <summary>Where the proxy reaches the server's agent.</summary>
    IPEndPoint AgentAddress { get; }

    /// <summary>
    /// Set to false to keep more players from coming, such as before an update. Those already
    /// there stay. Not remembered if the proxy restarts.
    /// </summary>
    bool IsOpen { get; set; }

    /// <summary>
    /// True from when the final scoreboard appears until the next map starts. A good time to
    /// move players, who are about to see a loading screen anyway. Never true with nobody on, though bots alone are enough.
    /// </summary>
    bool IsMatchOver { get; }

    /// <summary>How many players it can hold. 0 until it has first been heard from.</summary>
    int Slots { get; }

    /// <summary>
    /// How many more players may come: not taken by anyone, bots included, and not reserved.
    /// Slots that players leave may take a second to count.
    /// </summary>
    int FreeSlots { get; }

    /// <summary>
    /// How many bots it has. They take up slots, are not in <see cref="Players"/>, and never
    /// count in the server list.
    /// </summary>
    int Bots { get; }

    /// <summary>
    /// Keeps slots for players you are about to send, or returns null if there are not enough.
    /// Others are then turned away as if the server were that much smaller. Only players
    /// rescued from a server that died may still take them. Dispose it to give up what is left.
    /// Not remembered if the proxy restarts.
    /// </summary>
    /// <param name="slots">How many, at least 1.</param>
    /// <param name="time">How long at most, up to an hour.</param>
    IReservation? Reserve(int slots, TimeSpan time);

    /// <summary>The map's internal name, such as <c>mp_castle</c>.</summary>
    string Map { get; }

    /// <summary>The game type's internal name, such as <c>dm</c>.</summary>
    string Mode { get; }

    /// <summary>
    /// The folder of the mod that players need there, such as <c>mods/mymod</c>. Empty if there is none. In some games
    /// whoever goes to a server with another one has to join again: see <see cref="Moved.HasToJoinAgain"/>.
    /// </summary>
    [SuppressMessage("Naming", "CA1716", Justification = "It is only a keyword in Visual Basic.")]
    string Mod { get; }

    /// <summary>
    /// The round of a zombies game, from 1. Null in other modes, and until it is known. It stays what it was once the game is
    /// over, and is 1 with nobody on.
    /// </summary>
    int? Round { get; }

    /// <summary>Who is on it.</summary>
    IReadOnlyCollection<IPlayer> Players { get; }

    /// <summary>
    /// Whether it can keep what somebody writes from the others: see <see cref="IPlayer.SetMutedAsync"/>. True in all games, unless
    /// its game was changed in a way that the agent does not know. False while the server is down.
    /// </summary>
    bool CanMute { get; }

    /// <summary>
    /// Sends text to the game scripts on this server. A script collects it with
    /// <c>plulocity_receive(channel)</c>. Returns false if it could not be delivered,
    /// such as when no script has collected the last 64 messages on the channel.
    /// </summary>
    /// <param name="channel">Lower case letters, digits and underscores, so scripts can tell messages apart.</param>
    /// <param name="text">One line of at most 1000 characters, of those in Latin-1.</param>
    /// <param name="cancellationToken">Gives up.</param>
    /// <exception cref="ArgumentException">The channel or text is not valid.</exception>
    Task<bool> SendToScriptsAsync(string channel, string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks the game scripts on this server, and waits for the answer. A script collects it with
    /// <c>plulocity_receive(channel)</c> and answers with <c>plulocity_answer(channel, text)</c>. Returns null if there is no
    /// answer in time, or it could not be delivered. One that comes later is dropped, but see the documentation for scripts that take
    /// more than 10 seconds longer. Answers raise no <see cref="Events.ScriptMessage"/>.
    /// </summary>
    /// <param name="channel">Lower case letters, digits and underscores, so scripts can tell questions apart.</param>
    /// <param name="text">One line of at most 1000 characters, of those in Latin-1. Empty if the channel says it all.</param>
    /// <param name="patience">How long to wait.</param>
    /// <param name="cancellationToken">Gives up.</param>
    /// <exception cref="ArgumentException">The channel or text is not valid.</exception>
    Task<string?> AskScriptsAsync(string channel, string text, TimeSpan patience, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs a command in the server's console. One at a time: the next one waits for this, which can take a minute at most. The
    /// proxy's log has each, with the plugin's name.
    /// </summary>
    /// <param name="command">One line of at most 1000 characters, of those in Latin-1. Never put in what players wrote: a semicolon begins another command.</param>
    /// <param name="wantsOutput">Whether to return what the game prints. In Modern Warfare 3 that takes half a second longer.</param>
    /// <param name="cancellationToken">Stops waiting. A command that is on its way may still run.</param>
    /// <exception cref="ArgumentException">The command is not valid.</exception>
    Task<ConsoleResult> RunCommandAsync(string command, bool wantsOutput = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads one of the server's settings. Null if it has none of that name, or did not answer. Call of Duty, United Offensive and
    /// Call of Duty 4 do not tell one that they do not have from an empty one, so that is empty as well there.
    /// </summary>
    /// <param name="name">Such as <c>g_gametype</c>.</param>
    /// <param name="cancellationToken">Gives up.</param>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    Task<string?> GetDvarAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes one of the server's settings, in turn with <see cref="RunCommandAsync"/>. Returns false if the server did not say
    /// that it has, such as for a value that its console cannot take. The game may have its own mind about what it does with it.
    /// </summary>
    /// <param name="name">Such as <c>g_gametype</c>.</param>
    /// <param name="value">What to set it to, with the characters in Latin-1.</param>
    /// <param name="cancellationToken">Stops waiting. It may still be set.</param>
    /// <exception cref="ArgumentException">The name or value is not valid.</exception>
    Task<bool> SetDvarAsync(string name, string value, CancellationToken cancellationToken = default);
}
