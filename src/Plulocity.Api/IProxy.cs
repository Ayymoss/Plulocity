using System.Net;

namespace Plulocity.Api;

/// <summary>The running proxy. Safe to use from any thread.</summary>
public interface IProxy
{
    /// <summary>Every configured server, whether or not it is up.</summary>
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
    /// <summary>The name from the proxy's configuration.</summary>
    string Name { get; }

    /// <summary>False once the server has stopped responding.</summary>
    bool IsOnline { get; }

    /// <summary>How many players it can hold. 0 until it has first been heard from.</summary>
    int Slots { get; }

    /// <summary>The map's internal name, such as <c>mp_castle</c>.</summary>
    string Map { get; }

    /// <summary>The game type's internal name, such as <c>dm</c>.</summary>
    string Mode { get; }

    /// <summary>Who is on it.</summary>
    IReadOnlyCollection<IPlayer> Players { get; }
}

/// <summary>Someone in the game. The same object stays with them as they move between servers.</summary>
public interface IPlayer
{
    /// <summary>Their Plutonium user id.</summary>
    int Id { get; }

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

    /// <summary>Shows them a line of text. Returns false if they are not able to see it, such as while loading.</summary>
    Task<bool> SendMessageAsync(string text, CancellationToken cancellationToken = default);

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
