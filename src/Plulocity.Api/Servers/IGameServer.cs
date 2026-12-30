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
    /// The round of a zombies game, from 1. Null in other modes, and until it is known. It stays what it was once the game is
    /// over, and is 1 with nobody on.
    /// </summary>
    int? Round { get; }

    /// <summary>Who is on it.</summary>
    IReadOnlyCollection<IPlayer> Players { get; }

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
}
