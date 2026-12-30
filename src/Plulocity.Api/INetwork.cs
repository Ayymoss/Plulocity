using System.Net;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Servers;

namespace Plulocity.Api;

/// <summary>
/// The network a plugin runs in: the servers players can move between. One proxy can have several, and each
/// has its own copy of the plugin, which knows nothing of the others. Safe to use from any thread.
/// </summary>
public interface INetwork
{
    /// <summary>What people see it called.</summary>
    string Name { get; }

    /// <summary>The game its servers run, as in <c>network.json</c>, such as <c>t4mp</c>.</summary>
    string Game { get; }

    /// <summary>Whether it checks who its players are, which is <c>onlineMode</c> in <c>network.json</c>.</summary>
    bool IsOnlineMode { get; }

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
    /// it first answers, which raises <see cref="ServerUp"/>.
    /// </summary>
    /// <param name="name">A new name: letters, digits, dashes and underscores.</param>
    /// <param name="game">Where the proxy reaches the game.</param>
    /// <param name="agent">Where the proxy reaches the server's Plulocity agent.</param>
    /// <param name="permanent">
    /// True writes it to <c>network.json</c>, as if the owner had. False is for one that comes and goes: the network
    /// remembers it by itself until it is removed. Players on either stay on when the proxy restarts.
    /// </param>
    /// <param name="cancellationToken">Stops waiting for other plugins to be told. The server is still added.</param>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="InvalidOperationException">
    /// Another server has the name or an address, or <c>network.json</c> cannot be changed. The server is not added.
    /// </exception>
    Task<IGameServer> AddServerAsync(string name, IPEndPoint game, IPEndPoint agent, bool permanent = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes a server, moves everyone on it elsewhere, and forgets it. Returns false if someone
    /// could not be moved; the server is then kept, but stays closed. This does not stop the
    /// server itself.
    /// </summary>
    /// <param name="server">The server.</param>
    /// <param name="permanent">
    /// True also takes it out of <c>network.json</c>. With false, one that is in there is back when the network
    /// restarts. For one that was added without being permanent it makes no difference: it stays gone.
    /// </param>
    /// <param name="cancellationToken">Stops moving players, or waiting for other plugins to be told.</param>
    /// <exception cref="InvalidOperationException">It is the default server, or <c>network.json</c> cannot be changed.</exception>
    Task<bool> RemoveServerAsync(IGameServer server, bool permanent = false, CancellationToken cancellationToken = default);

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
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler) where TEvent : NetworkEvent;

    /// <summary>
    /// Adds a command players can type in their console, on every server. Names are lower case
    /// letters, digits and underscores. It hides any game command of the same name.
    /// </summary>
    /// <param name="name">What players type after the slash.</param>
    /// <param name="description">A few words for <c>/commands</c>.</param>
    /// <param name="handler">Runs the command.</param>
    /// <param name="permission">What players need to use it. Null if anyone may.</param>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="InvalidOperationException">Another plugin has the name.</exception>
    void RegisterCommand(string name, string description, Func<CommandCall, CancellationToken, ValueTask> handler, string? permission = null);

    /// <summary>
    /// Has a say in what players may do. It is given the player and the permission's name, and
    /// answers true, false, or null if it does not know. The first answer counts, in the order
    /// sources were added. Called often, so keep it quick. Dispose the result to stop.
    /// </summary>
    IDisposable AddPermissionSource(Func<IPlayer, string, bool?> source);

    /// <summary>
    /// Adds a command for admin tools, which connect to the network's <c>tools</c> address. They send it as
    /// <c>x.name</c>, and what is sent and answered is up to both. Only tools that may run commands can. Dispose the
    /// result to remove it.
    /// </summary>
    /// <param name="name">Lower case letters, digits, underscores and dots. Begin with your plugin's name, so that no other has it.</param>
    /// <param name="handler">Is given what the tool sent, and returns the answer. The tool is told the message of an exception.</param>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="InvalidOperationException">Another plugin has the name.</exception>
    IDisposable AddToolCommand(string name, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> handler);
}
