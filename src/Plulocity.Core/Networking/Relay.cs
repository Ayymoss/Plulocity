using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;

namespace Plulocity.Core.Networking;

/// <summary>
/// Forwards datagrams between clients and backends. Each client gets its own
/// upstream socket, so a backend tells clients apart by source port.
/// </summary>
internal sealed partial class Relay(
    IGame game, ListedServer listed, PublicAnswers answers, RememberedEnvelopes remembered, NetworkConfig config, ServerRegistry servers, NetworkStatus status, PacketCapture capture, EventBus events, ILogger<Relay> log) : BackgroundService
{
    private const int MaxDatagram = 65535;
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(15), PlayerTimeout = TimeSpan.FromSeconds(90);

    private readonly Socket _listener = CreateSocket(config.Listen);
    private readonly ConcurrentDictionary<SocketAddress, Session> _sessions = new();
    /// <summary>How long a connection must be silent before a claim to replace it is believed.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StartupTime = TimeSpan.FromSeconds(10);
    private readonly long _started = Stopwatch.GetTimestamp();
    private long _warned = long.MinValue / 2, _faulted = long.MinValue / 2, _looked = long.MinValue / 2;
    private readonly AddressLimit _othersLimit = new(perSecond: 5), _ownAnswerLimit = new(perSecond: 5);
    private int _nextId;
    private Strangers _strangers = null!; // set at the start, as it needs this

    /// <summary>Finishes a move that the last proxy began, and then resumes the session.</summary>
    public Action<Session, GameServer>? FinishMove { get; set; }

    /// <summary>Told of everyone who starts playing, before their server can have announced them.</summary>
    public Action<Session>? StartedPlaying { get; set; }

    // Those a server knows. There are never many, while anyone can add to the others, and this is searched for every newcomer.
    private readonly ConcurrentDictionary<Session, bool> _known = new();
    private IEnumerable<Session> Known => _known.Select(s => s.Key);

    public IEnumerable<Session> Sessions => _sessions.Values.OrderBy(s => s.Id);

    /// <summary>The player a server knows by this id. Not someone who only claims to be.</summary>
    public Session? Find(GameServer server, long connection) => Known.Where(s => s.Identified && s.ConnectionId == connection && s.Server == server).MaxBy(s => s.Id);

    /// <summary>
    /// How many slots people take up on a server: those known to be on it, and those on their
    /// way in. Only logins the server accepted count, or strangers could make it look full.
    /// </summary>
    public int Taken(GameServer server) => Known.Count(s =>
        s.Server == server && (s.Player is not null || (s.Identified || s.LoggedIn) && s.Idle < TimeSpan.FromSeconds(5)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _strangers = new(Close);
        LogListening(config.Listen, servers.Default);
        if (listed.IsUsed) remembered.Load();
        await Together.RunAsync(ReceiveAsync(stoppingToken), SweepAsync(stoppingToken), listed.IsUsed ? RememberAsync(stoppingToken) : Task.CompletedTask);
    }

    // Often, because the proxy may not get to say goodbye.
    private async Task RememberAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct)) remembered.Save(_sessions.Values);
        }
        finally { remembered.Save(_sessions.Values); }
    }

    private async Task ReceiveAsync(CancellationToken ct)
    {
        var buffer = GC.AllocateUninitializedArray<byte>(MaxDatagram, pinned: true);
        var from = new SocketAddress(AddressFamily.InterNetwork); // reused, so receiving allocates nothing
        while (true)
        {
            int length;
            try { length = await _listener.ReceiveFromAsync(buffer, SocketFlags.None, from, ct); }
            catch (SocketException e) { LogReceiveFailed(e.SocketErrorCode); continue; }

            try { await HandleAsync(buffer.AsMemory(0, length), from, ct); }
            // Anyone can send anything here, and everyone depends on this going on.
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                if (Stopwatch.GetElapsedTime(_faulted) < TimeSpan.FromSeconds(1)) continue;
                _faulted = Stopwatch.GetTimestamp();
                LogHandlingFailed(e, length);
            }
        }
    }

    private async ValueTask HandleAsync(Memory<byte> packet, SocketAddress from, CancellationToken ct)
    {
        if (answers.TryAnswer(packet.Span, from, out var answer))
        {
            if (answer.Length > 0) Send(answer, from);
            return;
        }
        if (game.TryAnswer(packet.Span, out var direct))
        {
            if (!direct.IsEmpty && _ownAnswerLimit.Allows(from)) Send(direct.Span, from);
            return;
        }
        if (game.Announcement?.TryAnswer(packet.Span, config.Listen.Port, out var toOther) == true)
        {
            if (config.Announce && !toOther.IsEmpty && _othersLimit.Allows(from)) Send(toOther.Span, from);
            return;
        }
        _sessions.TryGetValue(from, out var session);
        IEnvelope? envelope = null;
        if (listed.IsUsed)
        {
            envelope = session?.Envelope ?? remembered.Find(from) ?? game.NewEnvelope()!;
            var opened = envelope.FromClient(packet.Span, listed.Sessions);
            if (opened.Kind is EnvelopeKind.Start or EnvelopeKind.Greeting or EnvelopeKind.UnknownSession && MayPass(session, from)) await GreetAsync(from, session, envelope, opened.Kind, packet, ct);
            if (opened.Kind != EnvelopeKind.Packet) return;
            packet = packet[opened.Content];
        }

        var (kind, connection, command) = game.ReadClient(packet.Span);
        // Admin tools reach the servers, or the admin view, privately.
        if (kind is ClientPacketKind.Refused or ClientPacketKind.RemoteControl) return;
        if (!MayPass(session, from)) return;
        session ??= await OpenAsync(from, isNew: kind != ClientPacketKind.Play, ct, envelope);

        if (kind == ClientPacketKind.LoginStart && (IsReturning(session) || IsStranded(session)))
        {
            await ForgetAsync(session, ct);
            session = await OpenAsync(from, isNew: true, ct, session.Envelope);
        }
        if (connection is { } other && session.ConnectionId is { } own && other != own)
        {
            // Routers hand out the ports of people who left to others, who may be mid-game.
            // As for anyone claiming an address, not believed while the first still talks.
            if (session.Paused || session.InGameIdle <= Quiet) return;
            await ForgetAsync(session, ct);
            session = await OpenAsync(from, isNew: false, ct, session.Envelope);
        }
        session.FromClient(kind, packet.Span);
        if (command is not null) LogFromClient(session.Id, session.Server, command, packet.Length);
        session.ConnectionId ??= connection;
        if (connection is { } claimed && !Identify(session, claimed)) return;
        capture.Write(session.Id, 'C', session.Server.Name, packet.Span);
        if (session.Paused) return;

        try { session.Upstream.SendTo(packet.Span, SocketFlags.None, session.Server.Address); }
        catch (SocketException e) { LogForwardFailed(session.Id, session.Server, e.SocketErrorCode); }
        catch (ObjectDisposedException) { } // closed just now for being silent; their next packet opens another
    }

    private bool MayPass(Session? session, SocketAddress from)
    {
        if (session is { IsKnown: true }) return session.IsWithinReason();
        if (_strangers.MayPass(from, session is not null)) return true;
        if (_strangers.IsCrowded && Stopwatch.GetElapsedTime(_warned) > TimeSpan.FromMinutes(1))
        {
            _warned = Stopwatch.GetTimestamp();
            LogCrowded();
        }
        return false;
    }

    /// <summary>Passes a client's greeting on to the listed server.</summary>
    private async ValueTask GreetAsync(SocketAddress from, Session? session, IEnvelope envelope, EnvelopeKind kind, ReadOnlyMemory<byte> packet, CancellationToken ct)
    {
        if (kind == EnvelopeKind.Start)
        {
            // Someone coming back, from the same port. As with logins, anyone could claim that.
            if (session is { IsPlayer: true } && !IsReturning(session)) return;
            envelope = game.NewEnvelope()!;
            if (session is { IsPlayer: true })
            {
                await ForgetAsync(session, ct);
                session = null;
            }
            session?.Envelope = envelope;
        }
        session ??= await OpenAsync(from, isNew: true, ct, envelope);
        session.FromClient(ClientPacketKind.Query, packet.Span);
        if (kind == EnvelopeKind.UnknownSession && Stopwatch.GetElapsedTime(_looked) > TimeSpan.FromSeconds(1))
        {
            _looked = Stopwatch.GetTimestamp();
            LogUnknownSession(session.Id, session.Client);
        }
        try { session.Upstream.SendTo(packet.Span, SocketFlags.None, listed.Address); }
        catch (SocketException e) { LogGreetingFailed(session.Id, e.SocketErrorCode); }
        catch (ObjectDisposedException) { } // as above
    }

    private async Task PumpAsync(Session session, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(MaxDatagram);
        try { await PumpAsync(session, buffer, ct); }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private async Task PumpAsync(Session session, byte[] buffer, CancellationToken ct)
    {
        var from = new SocketAddress(AddressFamily.InterNetwork);
        while (true)
        {
            try
            {
                var length = await session.Upstream.ReceiveFromAsync(buffer, SocketFlags.None, from, ct);
                if (listed.IsUsed && from.Equals(listed.Address))
                {
                    session.FromServer(ServerPacketKind.Other, buffer.AsSpan(0, length));
                    if (session.Envelope?.FromListedServer(buffer.AsSpan(0, length)) == true) Send(status.Rewrite(buffer.AsMemory(0, length)).Span, session.ClientAddress);
                    continue;
                }
                // Drop anything not from the current backend: strays from the previous
                // one after a switch, and packets spoofed at the upstream port.
                if (session.Paused || !from.Equals(session.Server.Address)) continue;

                ReadOnlyMemory<byte> packet = buffer.AsMemory(0, length);
                var (kind, command) = game.ReadServer(packet.Span);
                session.FromServer(kind, packet.Span);
                if (command is not null) LogFromServer(session.Id, session.Server, command, length);
                capture.Write(session.Id, 'S', session.Server.Name, packet.Span);
                SendToClient(session, status.Rewrite(packet).Span);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException
                or SocketException { SocketErrorCode: SocketError.OperationAborted })
            {
                // Expected once the session is closed, though its address may already have a new one.
                if (!ct.IsCancellationRequested && _sessions.TryGetValue(session.ClientAddress, out var current) && current == session) LogForwardFaulted(e, session.Id, session.Server);
                return;
            }
            catch (SocketException e) { LogForwardFailed(session.Id, session.Server, e.SocketErrorCode); }
            // Never let one bad packet end this: the player would hear nothing more from any server.
            catch (Exception e) { LogForwardFaulted(e, session.Id, session.Server); }
        }
    }

    /// <summary>Sends something from the public port, which is how others learn of it.</summary>
    public void Announce(ReadOnlySpan<byte> packet, IPEndPoint to) => Send(packet, to.Serialize());

    /// <summary>Sends a message of the proxy's own.</summary>
    public void Inject(Session session, ReadOnlySpan<byte> packet)
    {
        capture.Write(session.Id, 'S', "proxy", packet);
        SendToClient(session, packet);
    }

    // Synchronous on purpose. Every session sends through this one socket, and under load
    // concurrent SendToAsync calls with a SocketAddress failed inside .NET 11.0.1 with a
    // NullReferenceException. UDP sends do not wait for anything, so nothing is lost by it.
    private void SendToClient(Session session, ReadOnlySpan<byte> packet)
    {
        if (session.Envelope is not { } envelope)
        {
            Send(packet, session.ClientAddress);
            return;
        }
        var buffer = ArrayPool<byte>.Shared.Rent(packet.Length + envelope.Overhead);
        var length = envelope.Wrap(packet, buffer);
        if (length > 0) Send(buffer.AsSpan(0, length), session.ClientAddress);
        ArrayPool<byte>.Shared.Return(buffer);
    }

    private void Send(ReadOnlySpan<byte> packet, SocketAddress to)
    {
        try { _listener.SendTo(packet, SocketFlags.None, to); }
        // A forged address may be one that nothing can be sent to. That must not stop the proxy.
        catch (SocketException) { }
    }

    /// <summary>
    /// Works out who an in-game client is, and returns false while their packets must not be
    /// passed on. Servers know players only by connection id, which is easily guessed, because
    /// everyone reaches them from this proxy's address. So it is up to the proxy that nobody
    /// uses someone else's.
    /// </summary>
    private bool Identify(Session session, long connection)
    {
        if (session.Identified) return true;

        // Their router gave them a new port mid-game. Same person, same id.
        var earlier = Known.FirstOrDefault(s =>
            s != session && s.Identified && s.ConnectionId == connection && s.Client.Address.Equals(session.Client.Address));
        if (earlier is { Paused: true }) return false; // mid-switch: decide on the next packet
        // Unless that one is still talking. Then this is someone else at the same address.
        if (earlier is not null && earlier.InGameIdle < Quiet) return false;

        if (session.LoggedIn)
        {
            // They may have logged in with one id and be using another. The list of who is on
            // can be a second old, so look at who is talking as well.
            if (session.Server.Occupants?.Any(o => o.ConnectionId == connection && !o.Matches(session.Client, connection) && o.Address is not null) == true) return false;
            if (Known.Any(s => s != session && s.Identified && s.ConnectionId == connection && s.Server == session.Server && s.InGameIdle < Quiet)) return false;
        }
        else if (earlier is not null)
        {
            session.Route(earlier.Server);
            session.LastCopy = earlier.LastCopy;
            session.Restored = earlier.Restored;
            if (earlier.Player is { } player)
            {
                (earlier.Player, session.Player) = (null, player);
                player.Session = session;
            }
            LogContinues(session.Id, earlier.Id, session.Server);
        }
        else if (servers.Locate(session.Client, connection) is { } server)
        {
            var starting = Stopwatch.GetElapsedTime(_started);
            // They may be on another server too, one that has not answered yet.
            if (servers.StillAsking && starting < TimeSpan.FromSeconds(1)) return false;
            session.Route(server);
            session.Restored = starting < StartupTime;
            // The last proxy died while moving them, and may or may not have told them. Either way
            // it is safe to go on with it, and not to go back: they could be loading the next map.
            if (servers.LocateArrival(session.Client, connection, server) is { } next && session.TryPause()) FinishMove?.Invoke(session, next);
        }
        else
        {
            // What the servers say is up to a second old, and just after starting some may not
            // have answered at all. A real player will wait.
            if (session.Age < Patience || servers.StillAsking && Stopwatch.GetElapsedTime(_started) < StartupTime) return false;
            // A game that does not know its server has forgotten it. Telling it saves the player a long wait.
            if (session.TakeTurn(TimeSpan.FromSeconds(1))) Inject(session, game.Disconnect());
            return false;
        }

        session.Identified = true;
        LogPlayer(session.Id, session.Client, session.Server);
        StartedPlaying?.Invoke(session);
        if (earlier is not null) Close(earlier);
        return true;
    }

    private async ValueTask<Session> OpenAsync(SocketAddress from, bool isNew, CancellationToken ct, IEnvelope? envelope = null)
    {
        var client = new SocketAddress(from.Family, from.Size);
        from.Buffer.Span[..from.Size].CopyTo(client.Buffer.Span);
        var choice = new ChoosingServer(((IPEndPoint)new IPEndPoint(IPAddress.Any, 0).Create(client)).Address) { Server = servers.Entry };
        if (isNew) await events.PublishAsync(choice, ct);
        var server = choice.Server is GameServer { TakesPlayers: true, FreeSlots: > 0 } chosen ? chosen : servers.Entry;
        var session = new Session(++_nextId, client, CreateSocket(new IPEndPoint(IPAddress.Any, 0)), server, game.FollowProgress(), envelope, BecameKnown);
        _strangers.Admit(session);
        _sessions[client] = session;
        remembered.Forget(client);
        _ = PumpAsync(session, ct); // ends when the session is closed
        return session;
    }

    /// <summary>
    /// Someone who left and is logging in again from the same address, as the game always
    /// uses the same port. They may have a new connection id, so nothing of the old session
    /// holds. Only believed once the old one is quiet: addresses can be faked, and otherwise
    /// anyone could cut a player off this way.
    /// </summary>
    private static bool IsReturning(Session session) =>
        session.IsPlayer && !session.Paused && session.InGameIdle > Quiet;

    /// <summary>
    /// Someone logging in on a session from when they only looked at the server list, whose
    /// server has closed or filled up since.
    /// </summary>
    private bool IsStranded(Session session) =>
        !session.IsPlayer && session.Server is { TakesPlayers: false } or { FreeSlots: 0 }
        && servers.Entry is { TakesPlayers: true, FreeSlots: > 0 };

    private async ValueTask ForgetAsync(Session session, CancellationToken ct)
    {
        if (session.IsKnown) LogReplaced(session.Id);
        Close(session);
        if (session.Player is not { } player) return;
        session.Player = null;
        player.IsConnected = false;
        await events.PublishAsync(new PlayerLeft(player), ct);
    }

    private void Close(Session session)
    {
        if (!_sessions.TryRemove(new(session.ClientAddress, session))) return;
        session.Dispose();
        _known.TryRemove(session, out _);
    }

    private void BecameKnown(Session session)
    {
        if (!session.IsKnown) return;
        _known[session] = true;
        if (session.IsClosed) _known.TryRemove(session, out _); // meanwhile, by another thread
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct))
        {
            foreach (var session in _sessions.Values)
            {
                if (session.Idle < (session.IsPlayer ? PlayerTimeout : QueryTimeout)) continue;
                if (session.IsKnown) LogClosed(session);
                Close(session);
            }
            _strangers.ForgetKnown();
        }
    }

    private static Socket CreateSocket(IPEndPoint bind)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            ReceiveBufferSize = 1 << 20,
            SendBufferSize = 1 << 20,
        };
        // SIO_UDP_CONNRESET: Windows otherwise fails receives after an ICMP port-unreachable.
        if (OperatingSystem.IsWindows()) socket.IOControl(unchecked((int)0x9800000C), [0], null);
        socket.Bind(bind);
        return socket;
    }

    public override void Dispose()
    {
        _listener.Dispose();
        foreach (var session in _sessions.Values) session.Dispose();
        base.Dispose();
    }

    [LoggerMessage(LogLevel.Information, "listening on {Address}, default server {Server}")]
    private partial void LogListening(IPEndPoint address, GameServer server);
    [LoggerMessage(LogLevel.Information, "#{Session} {Client} is playing on {Server}")]
    private partial void LogPlayer(int session, IPEndPoint client, GameServer server);
    [LoggerMessage(LogLevel.Information, "#{Session} continues #{Earlier} on {Server}")]
    private partial void LogContinues(int session, int earlier, GameServer server);
    [LoggerMessage(LogLevel.Information, "#{Session} has gone, someone new is at their address")]
    private partial void LogReplaced(int session);
    [LoggerMessage(LogLevel.Warning, "far more strangers than usual, so newcomers have to ask twice. This may be an attack")]
    private partial void LogCrowded();
    [LoggerMessage(LogLevel.Information, "closed {Session}")]
    private partial void LogClosed(Session session);
    [LoggerMessage(LogLevel.Error, "a packet of {Length} bytes could not be handled")]
    private partial void LogHandlingFailed(Exception exception, int length);
    [LoggerMessage(LogLevel.Warning, "receive failed: {Error}")]
    private partial void LogReceiveFailed(SocketError error);
    [LoggerMessage(LogLevel.Warning, "#{Session} forwarding for {Server} failed: {Error}")]
    private partial void LogForwardFailed(int session, GameServer server, SocketError error);
    [LoggerMessage(LogLevel.Information, "#{Session} {Client} looked up a session that the listed server no longer has")]
    private partial void LogUnknownSession(int session, IPEndPoint client);
    [LoggerMessage(LogLevel.Warning, "#{Session} greeting the listed server failed: {Error}")]
    private partial void LogGreetingFailed(int session, SocketError error);
    [LoggerMessage(LogLevel.Error, "#{Session} forwarding from {Server} failed")]
    private partial void LogForwardFaulted(Exception exception, int session, GameServer server);
    // Name and size only: connect packets carry login material.
    [LoggerMessage(LogLevel.Debug, "#{Session} client -> {Server} {Command} ({Length} bytes)")]
    private partial void LogFromClient(int session, GameServer server, string command, int length);
    [LoggerMessage(LogLevel.Debug, "#{Session} client <- {Server} {Command} ({Length} bytes)")]
    private partial void LogFromServer(int session, GameServer server, string command, int length);
}
