using System.ComponentModel;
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
    /// <param name="players">Who.</param>
    /// <param name="target">A server, or slots reserved on one: as many as there are players who are not there already.</param>
    /// <param name="cancellationToken">Gives up. Whoever has gone by then stays gone.</param>
    Task<GroupMoveResult> MoveGroupAsync(IEnumerable<IPlayer> players, MoveTarget target, CancellationToken cancellationToken = default);

    /// <summary>
    /// Calls a handler whenever something happens. Handlers run one after the other. So do the events about one player, and those
    /// about one server. What waits for them is said at each event that can be answered, such as <see cref="PlayerMoving"/>;
    /// nothing waits for the others. Dispose the result to unsubscribe.
    /// </summary>
    /// <typeparam name="TEvent">One of the event types in <c>Plulocity.Api.Events</c>, or <see cref="NetworkEvent"/> for all.</typeparam>
    /// <param name="handler">
    /// It has 5 seconds. Then its token is cancelled, and the others go on without it. Start what takes longer without awaiting
    /// it.
    /// </param>
    /// <param name="order">
    /// Where several change the same event, the last one's word counts. So <see cref="HandlerOrder.Late"/> is for whoever knows
    /// best, and <see cref="HandlerOrder.Last"/> to see what came of it.
    /// </param>
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler, HandlerOrder order = HandlerOrder.Normal) where TEvent : NetworkEvent;

    /// <summary>The same, for a handler that has nothing to wait for.</summary>
    /// <param name="handler">Everyone else waits for it, so it has to be quick.</param>
    /// <param name="order">See the other one.</param>
    IDisposable Subscribe<TEvent>(Action<TEvent> handler, HandlerOrder order = HandlerOrder.Normal) where TEvent : NetworkEvent;

    /// <summary>Without this, a handler that forgets the token would be taken for one that has nothing to wait for.</summary>
    [Obsolete("A handler that waits for something has to take a CancellationToken too: async (e, ct) => ...", error: true), EditorBrowsable(EditorBrowsableState.Never)]
    IDisposable Subscribe<TEvent>(Func<TEvent, Task> handler, HandlerOrder order = HandlerOrder.Normal) where TEvent : NetworkEvent;

    /// <summary>
    /// Waits for something to happen once, such as for a server's next match after a command that changes the map. Counts from
    /// when this is called, so call it before you do what brings it about, and await it afterwards. Returns null if it has
    /// not happened in time.
    /// </summary>
    /// <typeparam name="TEvent">As with <see cref="Subscribe{TEvent}(Func{TEvent, CancellationToken, ValueTask}, HandlerOrder)"/>.</typeparam>
    /// <param name="isIt">Whether this is the one. It has to be quick.</param>
    /// <param name="patience">How long to wait.</param>
    /// <param name="cancellationToken">Gives up.</param>
    Task<TEvent?> WaitForAsync<TEvent>(Func<TEvent, bool> isIt, TimeSpan patience, CancellationToken cancellationToken = default) where TEvent : NetworkEvent;

    /// <summary>
    /// Has a say in where someone new starts. The first answer counts that is online, open and has room. Without one they go to
    /// <see cref="DefaultServer"/>. Not asked for someone who comes back for a map or mod, as their game has prepared for a
    /// server already. Dispose the result to stop.
    /// </summary>
    /// <param name="choose">
    /// Answers with a server, or null if it does not mind. Whoever is new waits for it, and after a second in all starts on the default
    /// server instead. It is called for whoever asks, before they have logged in, and several times at once.
    /// </param>
    /// <param name="order">When it is asked. Whoever knows best is to be <see cref="HandlerOrder.Early"/>, as the first answer counts.</param>
    IDisposable AddServerChooser(Func<Newcomer, IGameServer?> choose, HandlerOrder order = HandlerOrder.Normal);

    /// <summary>The same, for one that has to look something up. It is cancelled when nobody waits for it any more.</summary>
    /// <param name="choose">See the other one.</param>
    /// <param name="order">See the other one.</param>
    IDisposable AddServerChooser(Func<Newcomer, CancellationToken, ValueTask<IGameServer?>> choose, HandlerOrder order = HandlerOrder.Normal);

    /// <summary>
    /// Adds a command players can type in the chat or their console, on every server. Names are lower case
    /// letters, digits and underscores. It hides any game command of the same name. If two plugins have one of the same name, the first has it, and the other
    /// is typed with its plugin in front, such as <c>/duel:duel</c>, which always works. Dispose the result to remove it.
    /// </summary>
    /// <param name="name">What players type after the slash.</param>
    /// <param name="description">A few words for <c>/help</c>.</param>
    /// <param name="handler">Runs the command.</param>
    /// <param name="permission">What players need to use it. Null if anyone may. Others do not see it in <c>/help</c>.</param>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="InvalidOperationException">This plugin has one of that name already.</exception>
    IDisposable AddCommand(string name, string description, Func<CommandCall, CancellationToken, ValueTask> handler, string? permission = null);

    /// <param name="name">See the other one.</param>
    /// <param name="description">See the other one.</param>
    /// <param name="usage">For <c>/help name</c>: each way to use it, such as <c>/duel &lt;name&gt; [map]</c>.</param>
    /// <param name="handler">See the other one.</param>
    /// <param name="permission">See the other one.</param>
    IDisposable AddCommand(string name, string description, IReadOnlyList<string> usage, Func<CommandCall, CancellationToken, ValueTask> handler, string? permission = null);

    /// <summary>
    /// Gives every server of the network a script of this plugin's, which runs with each map from the next one on. Nothing has to be copied to the
    /// servers, and it is taken out again when the plugin stops for good. Talk to it with <see cref="IGameServer.SendToScriptsAsync"/> and the like.
    /// Dispose the result to take it back.
    /// </summary>
    /// <param name="name">Lower case letters, digits and underscores.</param>
    /// <param name="source">The script, as in a <c>.gsc</c> file of this game. Its <c>init()</c> is called when a map starts.</param>
    /// <exception cref="ArgumentException">The name is not valid, or the script is too long.</exception>
    /// <exception cref="NotSupportedException">The game does not load scripts that it was not made for.</exception>
    /// <exception cref="InvalidOperationException">The plugin has one of that name.</exception>
    IDisposable AddScript(string name, string source);

    /// <summary>
    /// Has a say in what players may do. It is given the player and the permission's name, and
    /// answers true, false, or null if it does not know. The first answer counts. Called often, so
    /// keep it quick. If it fails, the answer is no. Dispose the result to stop.
    /// </summary>
    /// <param name="source">Answers.</param>
    /// <param name="order">When it is asked.</param>
    IDisposable AddPermissionSource(Func<IPlayer, string, bool?> source, HandlerOrder order = HandlerOrder.Normal);

    /// <summary>
    /// Offers something to the other plugins of this network, which call it by its name with <see cref="CallAsync"/>, and to admin
    /// tools if you say so. What is sent and answered is up to both sides. Plugins do not know each other's types, so it is bytes,
    /// such as JSON. Dispose the result to remove it.
    /// </summary>
    /// <param name="name">Lower case letters, digits, underscores and dots. Begin with your plugin's name, so that no other has it.</param>
    /// <param name="handler">Is given what was sent, and returns the answer. Whoever called is told the message of an exception.</param>
    /// <param name="forTools">
    /// True if admin tools may call it too. They connect to the network's <c>tools</c> address and send it as <c>x.name</c>. Only
    /// those that may run commands can.
    /// </param>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="InvalidOperationException">Another plugin has the name.</exception>
    IDisposable AddFunction(string name, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> handler, bool forTools = false);

    /// <summary>
    /// Calls what another plugin offers with <see cref="AddFunction"/>. Returns null if there is no such function, as when
    /// that plugin is not in use, or has yet to start: they start by their names. So call it when you need it, not in <c>StartAsync</c>.
    /// </summary>
    /// <param name="name">Its name.</param>
    /// <param name="sent">What it is given.</param>
    /// <param name="cancellationToken">Gives up. The other plugin may still go on with it.</param>
    /// <exception cref="InvalidOperationException">The other plugin failed. The message says how.</exception>
    Task<byte[]?> CallAsync(string name, ReadOnlyMemory<byte> sent, CancellationToken cancellationToken = default);
}
