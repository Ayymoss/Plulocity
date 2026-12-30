using System.Globalization;
using System.Net;
using System.Text;
using Plulocity.Api.Players;
using Plulocity.Api.Servers;

namespace Plulocity.Core.Players;

/// <summary>A player as plugins see them. Outlives the session if their address changes.</summary>
internal sealed class Player(string id, string name, Session session, Switcher switcher, Permissions permissions) : IPlayer
{
    private volatile Session _session = session;
    private volatile bool _connected = true;
    private volatile string _name = name;

    public Session Session { get => _session; set => _session = value; }
    public string Id => id;
    public string Name { get => _name; set => _name = value; }
    public IPAddress Address => _session.Client.Address;
    public int Ping { get; set; }
    public int Score { get; set; }
    public IGameServer Server => _session.Server;
    public bool IsConnected => _connected;

    /// <summary>True for whoever is first to say that they have left.</summary>
    public bool Leave()
    {
        lock (_leaving) return _connected && !(_connected = false);
    }

    private readonly Lock _leaving = new();

    /// <summary>The number of a move that begins. One that still waits for its server ends then.</summary>
    public int NextMove() => Interlocked.Increment(ref _lastMove);
    public int LastMove => Volatile.Read(ref _lastMove);
    private int _lastMove;

    public required bool IsConfirmed { get; init; }

    /// <summary>From the test tools. Never listed.</summary>
    public required bool IsEmulated { get; init; }

    private string Connection => _session.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture);

    public bool HasPermission(string permission, bool otherwise = false) => permissions.Check(this, permission) ?? otherwise;

    public async Task<MoveResult> MoveToAsync(IGameServer target, Func<Task>? whenWaiting, CancellationToken cancellationToken = default) =>
        !IsConnected ? new NotMoved("no longer connected")
        : target is not GameServer server ? throw new ArgumentException("not a server of this proxy", nameof(target))
        : await switcher.MoveAsync(this, server, cancellationToken, whenWaiting: whenWaiting) is Refused refused ? new NotMoved(refused.Reason) { IsReplaced = refused.IsReplaced } : new Moved();

    public Task<MoveResult> MoveToAsync(IGameServer target, CancellationToken cancellationToken = default) => MoveToAsync(target, null, cancellationToken);

    public async Task<MoveResult> MoveToAsync(IReservation reservation, CancellationToken cancellationToken = default) =>
        !IsConnected ? new NotMoved("no longer connected")
        : reservation is not Reservation reserved ? throw new ArgumentException("not a reservation of this proxy", nameof(reservation))
        : await switcher.MoveAsync(this, reserved.Target, cancellationToken, reserved) is Refused refused ? new NotMoved(refused.Reason) { IsReplaced = refused.IsReplaced } : new Moved();

    public async Task<bool> SendMessageAsync(string text, CancellationToken cancellationToken = default) =>
        IsConnected && await _session.Server.Link.SendAsync("tell", cancellationToken, Connection, Encoding.Latin1.GetBytes(text)) is AgentOk;

    public async Task<bool> SendToScriptsAsync(string channel, string text, CancellationToken cancellationToken = default) =>
        IsConnected && await ScriptChannel.SendAsync(_session.Server.Link, Connection, channel, text, cancellationToken);

    public async Task<bool> DisconnectAsync(string reason, CancellationToken cancellationToken = default) =>
        IsConnected && await _session.Server.Link.SendAsync("kick", cancellationToken, Connection, Encoding.Latin1.GetBytes(reason)) is AgentOk;

    public override string ToString() => $"{Name} ({id})";
}
