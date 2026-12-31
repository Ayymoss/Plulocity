using System.Globalization;
using System.Net;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Servers;
using Plulocity.Contract;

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

    public async Task<MoveResult> MoveToAsync(MoveTarget target, MoveOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (server, reservation) = GameServer.Of(target);
        if (!IsConnected) return new NotMoved(NotMovedKind.Left, "no longer connected");
        return await switcher.MoveAsync(this, server, cancellationToken, reservation, options?.WhenWaiting) switch
        {
            Switched switched => new Moved(switched.IsLeaving),
            Refused refused => new NotMoved(refused.Kind, refused.Reason),
        };
    }

    // It waits for the end of a map change, and their server holds it until they are in.
    private static readonly TimeSpan MessageLimit = TimeSpan.FromSeconds(30);

    public async Task<bool> SendMessageAsync(string text, CancellationToken cancellationToken = default) =>
        IsConnected && await _session.Server.Link.SendAsync("tell", cancellationToken, Connection, GameText.ToRead(text), MessageLimit) is AgentOk;

    public async Task<bool> SendToScriptsAsync(string channel, string text, CancellationToken cancellationToken = default) =>
        IsConnected && await ScriptChannel.SendAsync(_session.Server.Link, Connection, channel, text, cancellationToken);

    public Task<string?> AskScriptsAsync(string channel, string text, TimeSpan patience, CancellationToken cancellationToken = default) =>
        IsConnected ? _session.Server.Questions.AskAsync(Connection, channel, text, patience, cancellationToken) : Task.FromResult<string?>(null);

    public async Task<bool> DisconnectAsync(string reason, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) return false;
        _wasKicked = true; // it can be over before the answer is here
        return await _session.Server.Link.SendAsync("kick", cancellationToken, Connection, GameText.ToRead(reason)) is AgentOk || (_wasKicked = false);
    }

    private volatile bool _wasKicked;

    private volatile bool _isMuted;
    public bool IsMuted { get => _isMuted; set => _isMuted = value; }

    public async Task<MuteResult> SetMutedAsync(bool isMuted, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) return new MuteNotSet(MuteNotSetKind.Left, "no longer connected");
        var server = _session.Server;
        if (server.Health.IsDown) return new MuteNotSet(MuteNotSetKind.Offline, $"{server} is offline");
        if (!server.CanMute) return new MuteNotSet(MuteNotSetKind.CannotMute, $"{server} cannot mute anyone");
        _isMuted = isMuted;
        return await TellMutedAsync(server, cancellationToken) ? new MuteSet() : new MuteNotSet(MuteNotSetKind.Later, $"{server} did not answer, and is told again until it does");
    }

    /// <summary>The server that was last said to be unable to mute them, so that it is said once.</summary>
    public GameServer? HeardOn { get; set; }

    /// <summary>Has a server do what is wanted now.</summary>
    public async Task<bool> TellMutedAsync(GameServer server, CancellationToken ct) => await server.Link.SendAsync("mute", ct, Connection, IsMuted ? "1"u8.ToArray() : "0"u8.ToArray()) is AgentOk;

    /// <summary>Where they were last seen, and what that server calls their stay.</summary>
    public (GameServer Server, ulong Visit)? Seen { get; set; }

    /// <summary>Why they left, for plugins.</summary>
    /// <param name="isExpected">True if they were made to join again.</param>
    public LeaveReason WhyLeft(bool isExpected) => _wasKicked ? LeaveReason.Kicked : isExpected ? LeaveReason.JoiningAgain
        : Seen is var (server, visit) ? server.Link.WhyLeft(visit) switch
        {
            Reason.Quit => LeaveReason.Quit,
            Reason.Kicked => LeaveReason.Kicked,
            _ => LeaveReason.LostConnection,
        } : LeaveReason.LostConnection;

    public override string ToString() => $"{Name} ({id})";
}
