using System.Net;

namespace Plulocity.Api;

/// <summary>The running proxy. Safe to use from any thread.</summary>
public interface IProxy
{
    /// <summary>Every server, whether or not it is up.</summary>
    IReadOnlyCollection<IGameServer> Servers { get; }

    /// <summary>Everyone in the game on any server.</summary>
    IReadOnlyCollection<IPlayer> Players { get; }

    /// <summary>The server new players start on unless a plugin chooses another.</summary>
    IGameServer DefaultServer { get; }

    /// <summary>Every command plugins have added so far.</summary>
    IReadOnlyCollection<CommandInfo> Commands { get; }

    /// <summary>What the network's server list entry says.</summary>
    IListing Listing { get; }

    /// <summary>Finds a server by name, ignoring case.</summary>
    IGameServer? FindServer(string name);

    /// <summary>
    /// Adds a server while the proxy runs. It may still be starting: it counts as offline until
    /// it first answers, which raises <see cref="ServerUp"/>. It is remembered if the proxy restarts.
    /// </summary>
    /// <param name="name">A new name: letters, digits, dashes and underscores.</param>
    /// <param name="game">Where the proxy reaches the game.</param>
    /// <param name="agent">Where the proxy reaches the server's Plulocity agent.</param>
    /// <param name="cancellationToken">Stops waiting for other plugins to be told. The server is still added.</param>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="InvalidOperationException">Another server has the name or an address.</exception>
    Task<IGameServer> AddServerAsync(string name, IPEndPoint game, IPEndPoint agent, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes a server, moves everyone on it elsewhere, and forgets it. Returns false if someone
    /// could not be moved; the server is then kept, but stays closed. This does not stop the
    /// server itself. One from the proxy's configuration is back when the proxy restarts.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is the default server.</exception>
    Task<bool> RemoveServerAsync(IGameServer server, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves several players to one server together. Nobody is moved if there is not room for
    /// all of them, a plugin refuses one, or one is not ready within 10 seconds, such as while
    /// loading. Those already there count as moved.
    /// </summary>
    Task<GroupMoveResult> MoveGroupAsync(IEnumerable<IPlayer> players, IGameServer target, CancellationToken cancellationToken = default);

    /// <summary>The same, using slots reserved earlier. It needs one for each player who is not already there.</summary>
    Task<GroupMoveResult> MoveGroupAsync(IEnumerable<IPlayer> players, IReservation reservation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Calls a handler whenever something happens. Handlers run one at a time in the order
    /// they subscribed, and the proxy waits for them, so start anything slow without awaiting it.
    /// Dispose the result to unsubscribe.
    /// </summary>
    /// <typeparam name="TEvent">One of the event types in this namespace.</typeparam>
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler) where TEvent : ProxyEvent;

    /// <summary>
    /// Adds a command players can type in their console, on every server. Names are lower case
    /// letters, digits and underscores. It hides any game command of the same name.
    /// </summary>
    /// <param name="name">What players type after the slash.</param>
    /// <param name="description">A few words for <c>/commands</c>.</param>
    /// <param name="handler">Runs the command.</param>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="InvalidOperationException">Another plugin has the name.</exception>
    void RegisterCommand(string name, string description, Func<CommandCall, CancellationToken, ValueTask> handler);
}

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
    /// move players, who are about to see a loading screen anyway. Never true with nobody on.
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

    /// <summary>Who is on it.</summary>
    IReadOnlyCollection<IPlayer> Players { get; }

    /// <summary>
    /// Sends text to the game scripts on this server. A script collects it with
    /// <c>plulocity_receive(channel)</c>. Returns false if it could not be delivered,
    /// such as when no script has collected the last 64 messages on the channel.
    /// </summary>
    /// <param name="channel">Lower case letters, digits and underscores, so scripts can tell messages apart.</param>
    /// <param name="text">One line of at most 1000 characters.</param>
    /// <param name="cancellationToken">Gives up.</param>
    /// <exception cref="ArgumentException">The channel or text is not valid.</exception>
    Task<bool> SendToScriptsAsync(string channel, string text, CancellationToken cancellationToken = default);
}

/// <summary>Someone in the game. The same object stays with them as they move between servers.</summary>
public interface IPlayer
{
    /// <summary>Who they are to the game's own login service, such as their Plutonium user id. Stays the same between visits.</summary>
    string Id { get; }

    /// <summary>Their name.</summary>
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

    /// <summary>Moves them to another server. They see a map change. If it fails they stay where they are.</summary>
    Task<MoveResult> MoveToAsync(IGameServer target, CancellationToken cancellationToken = default);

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

/// <summary>The player was moved.</summary>
public sealed record Moved;

/// <summary>The player was not moved.</summary>
/// <param name="Reason">Why, in words fit to show the player.</param>
public sealed record NotMoved(string Reason);

/// <summary>How an attempt to move a player went.</summary>
public union MoveResult(Moved, NotMoved);

/// <summary>Some of a group were moved, but others then failed, such as by losing their connection.</summary>
/// <param name="NotMoved">Who was not, and why.</param>
public sealed record PartlyMoved(IReadOnlyDictionary<IPlayer, NotMoved> NotMoved);

/// <summary>How an attempt to move a group went.</summary>
public union GroupMoveResult(Moved, NotMoved, PartlyMoved);

/// <summary>Slots kept on a server for a while.</summary>
public interface IReservation : IDisposable
{
    /// <summary>The server.</summary>
    IGameServer Server { get; }

    /// <summary>How many are left. 0 once the time is up.</summary>
    int Left { get; }
}

/// <summary>
/// The text of the network's server list entry. Player and slot counts are always the real
/// ones and cannot be set. Changes show up within about a minute.
/// </summary>
public interface IListing
{
    /// <summary>Shown as the map. Null for the value from the proxy's configuration.</summary>
    string? Map { get; set; }

    /// <summary>Shown as the game mode. Null for the value from the proxy's configuration.</summary>
    string? Mode { get; set; }
}

/// <summary>A command players can use.</summary>
/// <param name="Name">What they type after the slash.</param>
/// <param name="Description">What it does.</param>
/// <param name="Plugin">The plugin that added it.</param>
public sealed record CommandInfo(string Name, string Description, string Plugin);

/// <summary>A command a player typed.</summary>
/// <param name="Player">Who typed it.</param>
/// <param name="Name">The command.</param>
/// <param name="Arguments">What followed it, at most 9 words. Written by the player, so do not trust it.</param>
public sealed record CommandCall(IPlayer Player, string Name, IReadOnlyList<string> Arguments)
{
    /// <summary>Answers the player.</summary>
    public Task<bool> ReplyAsync(string text, CancellationToken cancellationToken = default) => Player.SendMessageAsync(text, cancellationToken);
}
