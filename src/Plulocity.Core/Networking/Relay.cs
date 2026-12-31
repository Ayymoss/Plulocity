using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Cause = Plulocity.Contract.Cause;

namespace Plulocity.Core.Networking;

/// <summary>
/// Forwards datagrams between clients and backends. Each client gets its own
/// upstream socket, so a backend tells clients apart by source port.
/// </summary>
internal sealed partial class Relay(
    IGame game, OnlineServer online, PublicAnswers answers, RememberedEnvelopes remembered, TurnedBack turnedBack, Logins logins, NetworkConfig config, ServerRegistry servers, NetworkStatus status, PacketCapture capture, ServerChoosers choosers, EventBus events, ILogger<Relay> log) : BackgroundService
{
    private const int MaxDatagram = 65535, MostDoors = 4;
    // Whoever plays is heard from within a second. It is kept short, as the game of somebody whose router has given them another port
    // since stands still for as long.
    private static readonly TimeSpan ExactlyFor = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(15), PlayerTimeout = TimeSpan.FromSeconds(90);

    // With thousands of players, one thread cannot pass on what they all send. So several sockets share the port, each
    // with a thread. The system chooses by the sender's address: each client always has the same one, which keeps their
    // packets in order.
    private readonly Socket[] _doors = OpenDoors(config.Listen);
    private readonly Lock _newcomers = new();
    private long _taken = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 60;
    private long _unread = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 60;
    private readonly ConcurrentDictionary<SocketAddress, Session> _sessions = new();
    /// <summary>How long a connection must be silent before a claim to replace it is believed.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AsksAgain = TimeSpan.FromSeconds(1.5), StillAsks = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GreetingInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StartupTime = TimeSpan.FromSeconds(10);
    private readonly long _started = Stopwatch.GetTimestamp();
    private long _warned = long.MinValue / 2, _faulted = long.MinValue / 2, _looked = long.MinValue / 2;
    private readonly AddressLimit _othersLimit = new(perSecond: 5), _ownAnswerLimit = new(perSecond: 5), _costlyLimit = new(perSecond: 5), _browserLimit = new(perSecond: 30);
    private readonly AnswerBudget _budget = new();
    private readonly Guesses _guesses = new();
    private int _nextId;
    private Strangers _strangers = null!; // set at the start, as it needs this

    /// <summary>Finishes a move that the last proxy began, and then resumes the session.</summary>
    public Action<Session, GameServer>? FinishMove { get; set; }

    /// <summary>Told of everyone who starts playing, before their server can have announced them.</summary>
    public Action<Session>? StartedPlaying { get; set; }

    /// <summary>Those a server knows. Apart, as anyone can add to the others.</summary>
    public KnownSessions Known { get; } = new();

    /// <summary>Everyone, also those who only look at the server list.</summary>
    public IEnumerable<Session> Sessions => _sessions.Values.OrderBy(s => s.Id);

    /// <summary>The player a server knows by this id. Not someone who only claims to be.</summary>
    public Session? Find(GameServer server, long connection) => Known.With(connection).Where(s => s.Server == server).MaxBy(s => s.Id);

    /// <summary>
    /// How many slots people take up on a server: those known to be on it, and those on their
    /// way in. Only logins the server accepted count, or strangers could make it look full.
    /// </summary>
    public int Taken(GameServer server) => Known.On(server).Count(s =>
        !s.IsLoggingInAgain && (s.Player is not null || (s.Identified || s.LoggedIn) && s.Idle < TimeSpan.FromSeconds(5)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _strangers = new(Close);
        LogListening(config.Listen, servers.Default);
        if (!config.OnlineMode) LogOffline();
        if (online.IsUsed) remembered.Load();
        var receiving = Task.WhenAll(_doors.Select(door => Task.Factory.StartNew(() => Receive(door, stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
        await Together.RunAsync(receiving, Steady.KeepAsync(log, SweepAsync, stoppingToken), online.IsUsed ? Steady.KeepAsync(log, RememberAsync, stoppingToken) : Task.CompletedTask);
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

    private void Receive(Socket door, CancellationToken ct)
    {
        door.ReceiveTimeout = 1000; // to notice for certain when it is time to stop
        using var stop = ct.Register(() => Wake(door));
        var buffer = GC.AllocateUninitializedArray<byte>(MaxDatagram, pinned: true);
        var from = new SocketAddress(AddressFamily.InterNetwork); // reused, so receiving allocates nothing
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int length;
            try { length = door.ReceiveFrom(buffer, SocketFlags.None, from); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut) { continue; }
            catch (SocketException e) { LogReceiveFailed(e.SocketErrorCode); continue; }

            try
            {
                var packet = buffer.AsMemory(0, length);
                if (TryPassOn(packet, from, out var opened)) continue;
                // Everything else is rare, and what is known about strangers is for one at a time.
                lock (_newcomers) HandleAsync(packet, from, door, opened, ct).AsTask().GetAwaiter().GetResult();
            }
            // Anyone can send anything here, and everyone depends on this going on.
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                if (Stopwatch.GetElapsedTime(_faulted) < TimeSpan.FromSeconds(1)) continue;
                _faulted = Stopwatch.GetTimestamp();
                LogHandlingFailed(e, length);
            }
        }
    }

    /// <summary>Has a thread that waits for a packet look up.</summary>
    private void Wake(Socket door)
    {
        // Linux says that there is no connection to shut down, and wakes it all the same.
        try { door.Shutdown(SocketShutdown.Receive); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        if (!OperatingSystem.IsLinux()) Send(door, [], new IPEndPoint(config.Listen.Address.Equals(IPAddress.Any) ? IPAddress.Loopback : config.Listen.Address, config.Listen.Port).Serialize());
    }

    /// <summary>
    /// What players in the game send, which is nearly everything. By several threads at once, but always the same for
    /// each client. False if this is something else.
    /// </summary>
    private bool TryPassOn(Memory<byte> packet, SocketAddress from, out Opened? opened)
    {
        opened = null;
        if (!_sessions.TryGetValue(from, out var session) || !session.Identified || session.Next is not null) return false;
        if (online.IsUsed)
        {
            if (session.Envelope is not { } envelope) return false;
            var content = envelope.FromClient(packet.Span, online.Sessions);
            opened = content; // it counts what it has seen, so not twice
            if (content.Kind != EnvelopeKind.Packet) return false;
            packet = packet[content.Content];
        }
        if (game.ReadClient(packet.Span) is not { Kind: ClientPacketKind.Play, ConnectionId: { } connection } || connection != session.ConnectionId) return false;
        if (!session.IsWithinReason()) return true;
        if (session.Rejoin is { } rejoin)
        {
            // If it has not left, it may not have got that. It cannot go on where it is.
            session.FromClient(session.PlaysOn(out var tellAgain) ? ClientPacketKind.Play : ClientPacketKind.Query, packet.Span);
            if (tellAgain) Inject(session, rejoin);
            return true;
        }
        session.FromClient(ClientPacketKind.Play, packet.Span);
        SendToServer(session, packet);
        return true;
    }

    private async ValueTask HandleAsync(Memory<byte> packet, SocketAddress from, Socket door, Opened? known, CancellationToken ct, IEnvelope? knownEnvelope = null, bool isOfNext = false)
    {
        _sessions.TryGetValue(from, out var session);
        // Browsers may ask more, but what a game asks to join is this.
        var asksToJoin = (game.ClientsFetchMaps || game.ClientsFetchMods) && game.Status.TryReadPublic(packet.Span, out var question, out _) && game.Status.IsToJoin(question);
        if (asksToJoin && session is { IsRejoining: true }) session.HasBegunToJoin = true;
        if (asksToJoin && turnedBack.ForQuestion(from, session, game.ClientsFetchMods) is { } theirs)
        {
            if (!_ownAnswerLimit.Allows(from) || !MayPass(session, from)) return;
            session ??= await OpenAsync(from, door, isNew: true, ct, at: theirs);
            if (!session.IsPlayer && session.Server != theirs) session.Route(theirs);
            session.FromClient(ClientPacketKind.Query, packet.Span);
            SendToServer(session, packet);
            return;
        }
        if (answers.TryAnswer(packet.Span, from, out var answer))
        {
            if (answer.Length > 0 && _budget.Allows(from, answer.Length)) Send(door, answer, from);
            return;
        }
        if (game.TryAnswer(packet.Span, out var direct))
        {
            if (!direct.IsEmpty && _ownAnswerLimit.Allows(from)) Send(door, direct.Span, from);
            return;
        }
        if (game.Announcement?.TryAnswer(packet.Span, config.Listen.Port, out var toOther) == true)
        {
            if (config.Announce && !toOther.IsEmpty && _othersLimit.Allows(from)) Send(door, toOther.Span, from);
            return;
        }
        if (config.Announce && game.Announcement?.TryProve(packet.Span, from.ToEndPoint(), out var proof, out var whom) == true)
        {
            if (whom is not null && _othersLimit.Allows(from)) Announce(proof.Span, whom);
            return;
        }
        IEnvelope? envelope = null;
        var whole = packet;
        if (online.IsUsed)
        {
            envelope = knownEnvelope ?? session?.Envelope ?? remembered.Find(from) ?? game.NewEnvelope()!;
            var opened = known ?? envelope.FromClient(packet.Span, online.Sessions);
            if (opened.Kind == EnvelopeKind.Refused && session?.Next?.Envelope is { } ofNext)
            {
                opened = ofNext.FromClient(packet.Span, online.Sessions);
                isOfNext = true;
            }
            known = opened;
            // What browsers ask that server, each time anew.
            if (opened.Kind == EnvelopeKind.Greeting && packet.Span.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFF, 0xFF, 0xFF]) && !_browserLimit.Allows(from)) return;
            if (opened.Kind is EnvelopeKind.Start or EnvelopeKind.Greeting or EnvelopeKind.UnknownSession && (_choice.IsMade || MayPass(session, from)))
            {
                if (!await IsHeldAsync(session, opened.Kind == EnvelopeKind.Start ? ClientPacketKind.LoginStart : ClientPacketKind.Query, whole, from, door, known, envelope, isOfNext, ct))
                    await GreetAsync(from, door, session, envelope, opened.Kind, packet, ct);
            }
            if (opened.Kind != EnvelopeKind.Packet) return;
            packet = packet[opened.Content];
        }

        var (kind, connection, command) = game.ReadClient(packet.Span);
        // Admin tools reach the servers, or the admin view, privately.
        if (kind is ClientPacketKind.Refused or ClientPacketKind.RemoteControl) return;
        if (session is { IsRejoining: true } && kind is ClientPacketKind.BeforeLogin or ClientPacketKind.LoginStart) session.HasBegunToJoin = true;
        if (!_choice.IsMade && !MayPass(session, from)) return;
        if (await IsHeldAsync(session, kind, whole, from, door, known, envelope, isOfNext, ct)) return;
        if (session is { IsRejoining: true } && kind is ClientPacketKind.Play or ClientPacketKind.PlayerData) return;
        var isInGame = kind is ClientPacketKind.Play or ClientPacketKind.PlayerData;
        if (isInGame && session?.Next is { } next)
        {
            // Only someone who heard what the server answered can have logged in there.
            if (next.LoggedIn && (isOfNext || next.Envelope == session.Envelope))
            {
                if (session.Paused) return; // for a moment, as a move of who they were ends
                session = await TakeOverAsync(session, next, ct);
            }
            else if (isOfNext) return;
            else if (kind == ClientPacketKind.Play && connection == session.ConnectionId) DropNext(session);
        }
        else if (!isInGame && session is not null && await FindNextAsync(session, kind, isOfNext, door, ct) is { } login)
        {
            login.FromClient(kind, packet.Span);
            if (command is not null) LogFromClient(login.Id, login.Server, command, packet.Length);
            PassOn(login, kind, packet, command, ct);
            return;
        }
        if (game.ClientsFetchMods && kind is ClientPacketKind.Query or ClientPacketKind.BeforeLogin or ClientPacketKind.LoginStart && turnedBack.Note(from, session, kind == ClientPacketKind.LoginStart)
            && session is not null && session.Server != servers.Entry && IsReturning(session))
        {
            await ForgetAsync(session, ct);
            session = null;
        }
        // Someone who left and joins again starts where everyone does, so that server has to say which mod it has. The one
        // they left would have their game keep its own.
        if (kind == ClientPacketKind.BeforeLogin && session is not null && IsReturning(session) && turnedBack.ForLogin(from) is null)
        {
            await ForgetAsync(session, ct);
            session = null;
        }
        // They have only just left, which is not believed yet. They ask again in 2 seconds.
        if (kind == ClientPacketKind.LoginStart && session is { IsPlayer: true } && session.InGameIdle <= Quiet) return;
        session ??= await OpenAsync(from, door, isNew: kind != ClientPacketKind.Play, ct, envelope);

        if (kind is ClientPacketKind.LoginStart or ClientPacketKind.BeforeLogin && IsMisplaced(session)
            || kind == ClientPacketKind.LoginStart && (IsReturning(session) || IsStranded(session) || IsStartedAnew(session) || session is { HasClaimed: true, Identified: false, LoggedIn: false }))
        {
            await ForgetAsync(session, ct);
            session = await OpenAsync(from, door, isNew: true, ct, session.Envelope);
        }
        if (connection is { } other && session.ConnectionId is { } own && other != own)
        {
            // Routers hand out the ports of people who left to others, who may be mid-game.
            // As for anyone claiming an address, not believed while the first still talks, or is only silent as they load a map.
            if (session.Paused || !MayReplace(session, own, other)) return;
            await ForgetAsync(session, ct);
            session = await OpenAsync(from, door, isNew: false, ct, session.Envelope);
        }
        session.FromClient(kind, packet.Span);
        if (command is not null) LogFromClient(session.Id, session.Server, command, packet.Length);
        if (connection is { } claimed && !await IdentifyAsync(session, claimed, packet, kind == ClientPacketKind.Play, ct)) return;
        PassOn(session, kind, packet, command, ct);
    }

    // ---- those that plugins choose a server for ----

    /// <summary>What someone has sent while plugins choose, with what has been found out about it, as an envelope counts what it has seen.</summary>
    private sealed record Held(byte[] Packet, Opened? Known, IEnvelope? Envelope, bool IsOfNext);
    private const int MostChoosing = 256, MostHeld = 8, LongestHeld = 8192;
    private readonly Dictionary<ulong, Queue<Held>> _choosing = []; // by address and port, so there is one at a time for each
    private (bool IsMade, GameServer? Server) _choice; // for the packet that is being handled

    /// <summary>
    /// True for a packet that may begin a session, if plugins have a say in where. It is handled once they have chosen. Meanwhile
    /// everybody else goes on, as anyone can bring this about.
    /// </summary>
    private async ValueTask<bool> IsHeldAsync(Session? session, ClientPacketKind kind, ReadOnlyMemory<byte> packet, SocketAddress from, Socket door, Opened? known, IEnvelope? envelope, bool isOfNext, CancellationToken ct)
    {
        if (_choice.IsMade) return false;
        if (_choosing.TryGetValue(from.HostAndPort, out var others))
        {
            // Anyone can send a login in the name of somebody who plays, which must not hold up their game.
            if (kind is ClientPacketKind.Play or ClientPacketKind.PlayerData && session is { Identified: true }) return false;
            if (others.Count < MostHeld && packet.Length <= LongestHeld) others.Enqueue(new(packet.ToArray(), known, envelope, isOfNext));
            return true;
        }
        if (!choosers.IsUsed || !MayOpen(session, kind) || turnedBack.ForLogin(from) is not null) return false;
        var held = new Held(packet.ToArray(), known, envelope, isOfNext);
        var client = new SocketAddress(from.Family, from.Size);
        from.Buffer.Span[..from.Size].CopyTo(client.Buffer.Span);
        if (_choosing.Count >= MostChoosing) await GoOnAsync(held, client, door, (true, null), ct);
        else _ = ChooseAsync(_choosing[client.HostAndPort] = new([held]), client, door, ct);
        return true;
    }

    /// <summary>Whether handling this may open a session for someone new. Rather once too often than not.</summary>
    private bool MayOpen(Session? session, ClientPacketKind kind) => session is null ? kind != ClientPacketKind.Play
        : kind is ClientPacketKind.LoginStart or ClientPacketKind.BeforeLogin
            && (session.IsPlayer || session.HasClaimed || session.Next is not null || IsMisplaced(session) || IsStranded(session) || IsStartedAnew(session));

    private async Task ChooseAsync(Queue<Held> held, SocketAddress client, Socket door, CancellationToken ct)
    {
        GameServer? server;
        try { server = await choosers.ChooseAsync(client.ToEndPoint().Address, ct).ConfigureAwait(ConfigureAwaitOptions.ForceYielding); }
        catch (OperationCanceledException) { return; }
        lock (_newcomers)
        {
            _choosing.Remove(client.HostAndPort);
            var choice = (true, server is { TakesPlayers: true, FreeSlots: > 0 } ? server : null);
            while (held.TryDequeue(out var next))
            {
                // Only for the first. If another needs a choice too, the rest wait for that.
                try { GoOnAsync(next, client, door, choice, ct).AsTask().GetAwaiter().GetResult(); }
                catch (Exception e) when (!ct.IsCancellationRequested) { LogHandlingFailed(e, next.Packet.Length); }
                choice = default;
            }
        }
    }

    private async ValueTask GoOnAsync(Held held, SocketAddress client, Socket door, (bool, GameServer?) choice, CancellationToken ct)
    {
        _choice = choice;
        try { await HandleAsync(held.Packet, client, door, held.Known, ct, held.Envelope, held.IsOfNext); }
        finally { _choice = default; }
    }

    private void PassOn(Session session, ClientPacketKind kind, ReadOnlyMemory<byte> packet, string? command, CancellationToken ct)
    {
        // Games repeat a login that has no answer yet. One is on its way, and another could be for a different account.
        if (session.Waiting is not null && game.Logins?.IsLogin(command) == true) return;
        if (logins.IsUsed && !IsLetIn(session, kind, packet, command, ct)) return;
        var number = session.LoginNumber;
        if (string.Equals(command, "connect", StringComparison.OrdinalIgnoreCase) && !KeepsNumber(session, packet.Span)) return;
        ReadOnlyMemory<byte> toServer = kind == ClientPacketKind.LoginStart ? game.Introduce(packet, session.Client) : packet;
        // Only for who has heard from that server, as otherwise the address may be forged, and it could be someone who is loading.
        if (string.Equals(command, "connect", StringComparison.OrdinalIgnoreCase) && session.IsProof(toServer.Span)) session.HasProof = true;
        var isToAnnounce = game.Logins?.IsLogin(command) == true && session.Server is { ExpectsLogins: true } or { IsPlain: true };
        byte[]? marked = null;
        if (isToAnnounce && (marked = game.Logins!.Mark(toServer.Span, session.LoginKey)) is not null) toServer = marked;
        if (session.Waiting is null && (isToAnnounce || session is { HasProof: true, Before: not null }))
        {
            var before = session.HasProof ? session.Before : null;
            if (session.HasProof) session.Before = null;
            session.Waiting = new([toServer.ToArray()]);
            _ = PassOnPreparedAsync(session, session.Confirmed, before, isToAnnounce ? marked is not null : null, number, ct);
        }
        else if (session.Waiting is { } waiting)
        {
            if (waiting.Count < MostWaiting) waiting.Enqueue(toServer.ToArray());
        }
        else SendToServer(session, toServer);
    }

    /// <summary>
    /// False for a login that asks to be known by another number than one before it in the same session. The server's answer does
    /// not say to which of them it belongs, and whoever plays may only use the one that it has let in.
    /// </summary>
    private bool KeepsNumber(Session session, ReadOnlySpan<byte> login)
    {
        if (session.Login.IsCostly)
        {
            // Before the server has given them a challenge, it does not let them in, and their address may be forged.
            if (session.Challenge is null) return true;
            if (!_costlyLimit.Allows(session.ClientAddress)) return false;
        }
        var (kind, number) = session.Login.Read(login);
        if (kind != LoginNumberKind.Whole) return kind == LoginNumberKind.Piece;
        // To a server everyone comes from the proxy, so it takes a second one with a number for the first, who is back, and drops the first.
        // Not at the same address and port: that is their own game, and somebody else may be sending in the name of who they were.
        // The same for one who has been let in, and has not played yet.
        if (number is { } wanted && Known.On(session.Server).Any(s => (s.Identified ? s.ConnectionId : s.LoggedIn ? s.LoginNumber?.Value : null) == wanted && !s.ClientAddress.Equals(session.ClientAddress)
            && (s.InGameIdle < Quiet || !s.Client.Address.Equals(session.Client.Address) && s.IsThere(TimeSpan.FromSeconds(5)))))
        {
            if (Stopwatch.GetElapsedTime(_taken) > TimeSpan.FromMinutes(1))
            {
                _taken = Stopwatch.GetTimestamp();
                LogTaken(session.Id, session.Client, session.Server);
            }
            return false;
        }
        if (session.LoginNumber is not { } before)
        {
            session.LoginNumber = (number, Environment.TickCount64);
            if (number is null && Stopwatch.GetElapsedTime(_unread) > TimeSpan.FromMinutes(1))
            {
                _unread = Stopwatch.GetTimestamp();
                LogUnread(session.Id, session.Client);
            }
            return true;
        }
        return before.Value == number;
    }

    /// <summary>
    /// True for a login that begins where another did a while ago, without anyone having played since: that game has most likely
    /// started anew, and has another number now. It needs a session of its own, where no answer to the first can arrive.
    /// </summary>
    private static bool IsStartedAnew(Session session) =>
        session is { Identified: false, LoginNumber: { } login } && Environment.TickCount64 - login.Since > 2000 && session.InGameIdle > TimeSpan.FromSeconds(2);

    /// <summary>Whether someone who has just logged in may use that number.</summary>
    private bool IsOwnNumber(Session session, long connection)
    {
        var own = session.LoginNumber?.Value;
        // The server has to have let that number in, from this address if it has heard that yet. Without its agent it says nothing of who is on.
        var isPlain = session.Server.IsPlain;
        if (!isPlain && session.Server.Occupants?.Any(o => o.ConnectionId == connection && (o.Address is not { } at || at.Address.Equals(session.Client.Address))) != true) return false;
        if (own == connection) return true;
        // Theirs was not read, or read wrongly. Then the server does not have the one that was read, and nobody else has asked for this one,
        // whether or not they have been let in: the answer can get lost.
        return (own is null || !isPlain && !session.Server.Has(own)) && !_sessions.Values.Any(s => HasAskedFor(s) || s.Next is { } next && HasAskedFor(next));

        bool HasAskedFor(Session other) => other != session && other.Server == session.Server && (other.LoginNumber?.Value == connection || other.ConnectionId == connection);
    }

    /// <summary>False for a login that has to wait until it is known who it is, or that is refused.</summary>
    private bool IsLetIn(Session session, ClientPacketKind kind, ReadOnlyMemory<byte> packet, string? command, CancellationToken ct)
    {
        if (kind == ClientPacketKind.LoginStart)
        {
            if (logins.Begin(session, packet.Span, out var claim) is { } known)
            {
                session.Confirmed = known.Who;
                Refuse(session, known);
                return known.Who is not null;
            }
            session.IsBeingChecked = true;
            _ = CheckAsync(session, packet.ToArray(), claim, ct);
            return false;
        }
        if (!game.Logins!.IsLogin(command)) return true;
        if (logins.FindProblem(session, packet.Span, Known.All) is not { } problem) return true;
        Refuse(session, problem);
        return false;
    }

    private void Refuse(Session session, Verdict verdict)
    {
        if (session.IsClosed) return;
        if (verdict.Refusal is { } text) SendToClient(session, game.Logins!.Refuse(text)); // it has nothing for a capture
        else if (verdict.Challenge is { } number) SendToClient(session, game.Logins!.Challenge(number));
    }

    /// <summary>Asks who it is that logs in, and then passes on what they sent.</summary>
    private async Task CheckAsync(Session session, byte[] packet, TicketClaim claim, CancellationToken ct)
    {
        Func<Verdict>? learn = null;
        try { learn = await logins.CheckAsync(session, claim, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { LogCheckFailed(session.Id, e.GetType().Name); }
        lock (_newcomers)
        {
            session.IsBeingChecked = false;
            if (learn is null) return;
            var verdict = learn();
            if (session.IsClosed) return; // their next packet finds the answer
            session.Confirmed = verdict.Who;
            if (verdict.Who is null) Refuse(session, verdict);
            else SendToServer(session, game.Introduce(packet, session.Client));
        }
    }

    // A login can be in several packets.
    private const int MostWaiting = 32;

    // Games repeat a login, and plugins need not be asked each time. But someone can be banned between two.
    private static readonly TimeSpan AnswerCounts = TimeSpan.FromSeconds(5);

    private async Task PassOnPreparedAsync(Session session, Confirmed? who, long? before, bool? isMarked, (long? Value, long Since)? number, CancellationToken ct)
    {
        try { await PrepareLoginAsync(session, who, before, isMarked, number, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogPrepareFailed(e, session.Id, session.Server);
            // Their game asks again by itself. Otherwise all that it sends from now on would wait for this.
            lock (_newcomers) session.Waiting = null;
        }
    }

    /// <summary>Readies the server for a login, and then passes on what they have sent since.</summary>
    /// <param name="session">Where someone logs in.</param>
    /// <param name="who">Who, if that has been checked.</param>
    /// <param name="before">What the server knew them by before they left, and is to let go of.</param>
    /// <param name="isMarked">Whether their login has their key in it. Null if the server need not be told of them.</param>
    /// <param name="number">By what number they had asked to be known before this login.</param>
    /// <param name="ct">Stops waiting.</param>
    private async Task PrepareLoginAsync(Session session, Confirmed? who, long? before, bool? isMarked, (long? Value, long Since)? number, CancellationToken ct)
    {
        // It says no while it loads a map.
        for (var i = 0; before is { } connection && i < 20 && !session.IsClosed; i++)
        {
            if (await session.Server.Link.SendAsync("release", ct, connection.ToString(CultureInfo.InvariantCulture)) is AgentOk or AgentError { Cause: Cause.NotHere }) break;
            await Task.Delay(200, ct);
        }
        var (refusal, isReady) = ((Verdict?)null, true);
        if (isMarked is { } marked)
        {
            var claim = game.Logins!.ReadLogin(session.Waiting!.First());
            var asked = new LoggingIn(session.Client.Address, (who?.Account ?? claim.Account) is { } account ? game.Logins.IdOf(account) : "0", Encoding.Latin1.GetString(who?.Name ?? claim.Name ?? []), who is not null, session.Server);
            if (session.Asked is not { } known || known.Id != asked.Id || known.Name != asked.Name || Environment.TickCount64 - known.Since > AnswerCounts.TotalMilliseconds)
            {
                // It may be the one that knows who is banned.
                var failed = await events.PublishAsync(asked, ct);
                var why = asked.RefusedBecause is null && failed is not null ? $"the plugin {failed} failed, or took too long, to say whether {asked.Id} may" : $"a plugin turned {asked.Id} away";
                session.Asked = known = (asked.Id, asked.Name, asked.RefusedBecause ?? (failed is null ? null : "Your login could not be checked. Try again in a minute."), why, Environment.TickCount64);
            }
            if (known.Refusal is { } text) lock (_newcomers) refusal = logins.TurnAway(session, text, known.Why);
            else if (!marked && !session.Server.IsPlain) lock (_newcomers) refusal = logins.TurnAwayUnmarked(session);
            // If it cannot be told, their game asks again by itself.
            isReady = refusal is null && await Logins.AnnounceAsync(session, who, ct);
        }
        lock (_newcomers)
        {
            if (refusal is { } no)
            {
                session.LoginNumber = number; // the server never hears of this one
                Refuse(session, no);
            }
            if (isReady && isMarked is not null) session.CameAs = who;
            if (isReady) foreach (var packet in session.Waiting!) SendToServer(session, packet);
            session.Waiting = null;
        }
    }

    /// <summary>
    /// True for someone in the game who is silent because they load a map. Anyone could send a login from their address, so theirs
    /// goes on beside that.
    /// </summary>
    private bool IsLoading(Session session) => session is { Identified: true, IsRejoining: false } && (session.MayBeLoading || session.Age < Session.LoadingTime) && IsReturning(session)
        && !turnedBack.IsSent(session.ClientAddress) && session.Server.Has(session.ConnectionId);

    /// <summary>The login that this packet belongs to, beside the session of someone who may still be loading a map. Null if there is none.</summary>
    private async ValueTask<Session?> FindNextAsync(Session session, ClientPacketKind kind, bool isOfNext, Socket door, CancellationToken ct)
    {
        if (session.Next is { } next)
        {
            // One in another envelope than what came now is not theirs.
            var isOther = !isOfNext && next.Envelope != session.Envelope && !next.LoggedIn;
            if (kind is not (ClientPacketKind.LoginStart or ClientPacketKind.BeforeLogin)) return isOther ? null : next;
            if (!isOther && !IsMisplaced(next) && (next.LoggedIn || !IsStranded(next)) && !(kind == ClientPacketKind.LoginStart && IsStartedAnew(next))) return next;
            var envelope = isOther ? session.Envelope : next.Envelope;
            DropNext(session);
            return session.Next = await OpenAsync(session.ClientAddress, door, isNew: true, ct, envelope, isBeside: true);
        }
        // The first time it may be that they have only just left. If it is still so when they ask again, somebody else may be
        // sending those packets in their name.
        if (kind == ClientPacketKind.LoginStart && session is { Identified: true, Paused: false, IsRejoining: false } && session.InGameIdle <= Quiet && !turnedBack.IsSent(session.ClientAddress))
        {
            var since = Environment.TickCount64 - session.PutOff;
            if (since > AsksAgain.TotalMilliseconds) session.PutOff = Environment.TickCount64;
            if (since <= AsksAgain.TotalMilliseconds || since > StillAsks.TotalMilliseconds) return null;
        }
        else if (!IsLoading(session) || kind != ClientPacketKind.LoginStart && (kind != ClientPacketKind.BeforeLogin || turnedBack.ForLogin(session.ClientAddress) is not null)) return null;
        return session.Next = await OpenAsync(session.ClientAddress, door, isNew: true, ct, session.Envelope, isBeside: true);
    }

    /// <summary>True for someone who is not in the game yet, and was told of another server's map or mod than of the one they would log in to.</summary>
    private bool IsMisplaced(Session session) => session is { IsPlayer: false, LoggedIn: false }
        && (turnedBack.ForLogin(session.ClientAddress) is { } back ? back.Server != session.Server : session.Server != servers.Entry && turnedBack.IsToldOther(session.ClientAddress, session.Server));

    private async ValueTask<Session> TakeOverAsync(Session session, Session next, CancellationToken ct)
    {
        session.Next = null;
        next.Replaces = (session.Server, session.ConnectionId);
        next.MayBeOn = session.MayBeOn;
        await ForgetAsync(session, ct);
        return _sessions[next.ClientAddress] = next;
    }

    private void DropNext(Session session)
    {
        if (session.Next is not { } next) return;
        session.Next = null;
        next.Dispose();
        Known.Update(next);
    }

    private void SendToServer(Session session, ReadOnlyMemory<byte> packet)
    {
        capture.Write(session.Id, 'C', session.Server.Name, packet.Span);
        if (session.Paused) return;
        // Someone new, and nothing has been heard of an agent there.
        if (!config.WithoutAgent && session is { Identified: false, Server: var server } && (server.Health.IsDown || server.Occupants is null)) return;

        try { session.Upstream.SendTo(packet.Span, SocketFlags.None, session.Server.Address); }
        catch (SocketException e) { LogForwardFailed(session.Id, session.Server, e.SocketErrorCode); }
        catch (ObjectDisposedException) { } // closed just now for being silent; their next packet opens another
    }

    private bool MayPass(Session? session, SocketAddress from)
    {
        if (session is { IsKnown: true }) return session.IsWithinReason();
        if (_strangers.MayPass(from, session is not null, session is { Challenge: not null } || session?.Next is { Challenge: not null })) return true;
        if (_strangers.IsCrowded && Stopwatch.GetElapsedTime(_warned) > TimeSpan.FromMinutes(1))
        {
            _warned = Stopwatch.GetTimestamp();
            LogCrowded();
        }
        return false;
    }

    /// <summary>Passes a client's greeting on to the online server.</summary>
    private async ValueTask GreetAsync(SocketAddress from, Socket door, Session? session, IEnvelope envelope, EnvelopeKind kind, ReadOnlyMemory<byte> packet, CancellationToken ct)
    {
        if (kind == EnvelopeKind.Start)
        {
            // Someone coming back, from the same port. As with logins, anyone could claim that.
            if (session is { IsPlayer: true } && !IsReturning(session) || session?.Next is { LoggedIn: true } entered && entered.Idle <= Quiet) return;
            // Anyone can send many of these, and each begins a login.
            if (session?.Next is { } begun && begun.Age < GreetingInterval) return;
            envelope = game.NewEnvelope()!;
            if (session is not null && IsLoading(session))
            {
                DropNext(session);
                session.Next = await OpenAsync(from, door, isNew: true, ct, envelope, isBeside: true);
            }
            else if (session is { IsPlayer: true })
            {
                await ForgetAsync(session, ct);
                session = null;
            }
            if (session is { Next: null }) session.Envelope = envelope;
        }
        if (session?.Next is { Envelope: not null } login && login.Envelope != session.Envelope) session = login;
        session ??= await OpenAsync(from, door, isNew: true, ct, envelope);
        session.FromClient(ClientPacketKind.Query, packet.Span);
        if (kind == EnvelopeKind.UnknownSession && Stopwatch.GetElapsedTime(_looked) > TimeSpan.FromSeconds(1))
        {
            _looked = Stopwatch.GetTimestamp();
            LogUnknownSession(session.Id, session.Client);
        }
        try { session.Upstream.SendTo(packet.Span, SocketFlags.None, online.Address); }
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
                if (online.IsUsed && from.Equals(online.Address))
                {
                    session.FromServer(ServerPacketKind.Other, buffer.AsSpan(0, length));
                    if (session.Envelope?.FromOnlineServer(buffer.AsSpan(0, length)) == true)
                    {
                        var told = status.Rewrite(buffer.AsMemory(0, length));
                        if (session.IsKnown || _budget.Allows(session.ClientAddress, told.Length)) Send(session.Door, told.Span, session.ClientAddress);
                    }
                    continue;
                }
                // Drop anything not from the current backend: strays from the previous
                // one after a switch, and packets spoofed at the upstream port.
                if (session.Paused || !from.Equals(session.Server.Address)) continue;

                session.Server.Health.HearGame();
                ReadOnlyMemory<byte> packet = buffer.AsMemory(0, length);
                var (kind, command) = game.ReadServer(packet.Span);
                session.FromServer(kind, packet.Span);
                if (string.Equals(command, "challengeResponse", StringComparison.OrdinalIgnoreCase)) session.Challenge = ReadChallenge(packet.Span);
                if (command is not null) LogFromServer(session.Id, session.Server, command, length);
                capture.Write(session.Id, 'S', session.Server.Name, packet.Span);
                if (session.Next is { LoggedIn: true } && kind != ServerPacketKind.Other) continue; // they are in the game elsewhere, or anew
                // A server that has started again tells players it does not know to leave. They are about to be taken back in.
                // Or the client logs in again, and that is about who they were.
                if (command == "disconnect" && (session.Next is not null || session.IsLost || session is { LastCopy: not null, Server.CurrentStart: null })) continue;
                var answer = status.Rewrite(packet);
                if (session.IsKnown || _budget.Allows(session.ClientAddress, answer.Length)) SendToClient(session, answer.Span);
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

    // What comes after the command: a number, and in some games more.
    private static byte[] ReadChallenge(ReadOnlySpan<byte> packet)
    {
        var rest = packet[(packet.IndexOf(" "u8) + 1)..];
        var length = 0;
        while (length < rest.Length && (rest[length] == '-' || char.IsAsciiDigit((char)rest[length]))) length++;
        return rest[..length].ToArray();
    }

    /// <summary>Sends something from the public port, which is how others learn of it.</summary>
    public void Announce(ReadOnlySpan<byte> packet, IPEndPoint to) => Send(_doors[0], packet, to.Serialize());

    /// <summary>Sends a message of the proxy's own.</summary>
    public void Inject(Session session, ReadOnlySpan<byte> packet)
    {
        capture.Write(session.Id, 'S', "proxy", packet);
        SendToClient(session, packet);
    }

    // Synchronous on purpose. Many sessions send through one socket, and under load
    // concurrent SendToAsync calls with a SocketAddress failed inside .NET 11.0.1 with a
    // NullReferenceException. UDP sends do not wait for anything, so nothing is lost by it.
    private static void SendToClient(Session session, ReadOnlySpan<byte> packet)
    {
        if (session.Envelope is not { } envelope)
        {
            Send(session.Door, packet, session.ClientAddress);
            return;
        }
        var buffer = ArrayPool<byte>.Shared.Rent(packet.Length + envelope.Overhead);
        var length = envelope.Wrap(packet, buffer);
        if (length > 0) Send(session.Door, buffer.AsSpan(0, length), session.ClientAddress);
        ArrayPool<byte>.Shared.Return(buffer);
    }

    private static void Send(Socket door, ReadOnlySpan<byte> packet, SocketAddress to)
    {
        try { door.SendTo(packet, SocketFlags.None, to); }
        // A forged address may be one that nothing can be sent to. That must not stop the proxy.
        catch (SocketException) { }
    }

    /// <summary>
    /// Works out who an in-game client is, and returns false while their packets must not be
    /// passed on. Servers know players only by connection id, which is easily guessed, because
    /// everyone reaches them from this proxy's address. So it is up to the proxy that nobody
    /// uses someone else's.
    /// </summary>
    private async ValueTask<bool> IdentifyAsync(Session session, long connection, ReadOnlyMemory<byte> packet, bool isPlay, CancellationToken ct)
    {
        if (session.Identified) return true;
        session.HasClaimed = true;

        // Anyone who can log in could otherwise send as somebody who is on another server, and be taken for them once they come here.
        if (session.LoggedIn && !IsOwnNumber(session, connection)) return false;
        if (!session.LoggedIn && _guesses.HasToWait(session.ClientAddress, connection)) return false;

        // Their router gave them a new port mid-game. Same person, same id.
        var earlier = Known.With(connection).FirstOrDefault(s =>
            s != session && s.Client.Address.Equals(session.Client.Address));
        if (earlier is { Paused: true }) return false; // mid-switch: decide on the next packet
        // Unless that one is still talking. Then this is someone else at the same address.
        if (earlier is not null && earlier.InGameIdle < Quiet) return false;
        // The number is easily guessed, and somebody who loads a map is as silent as one who has another port now.
        // So it takes what only that client can know.
        if (!session.LoggedIn && earlier is { Progress.IsSteady: false })
        {
            if (earlier.MayBeLoading) return false;
            LogUnsteady(earlier.Id);
        }
        else if (!session.LoggedIn && earlier is not null)
        {
            var goesOn = isPlay ? earlier.Progress.GoesOn(packet.Span, earlier.InGameIdle) : null;
            if (goesOn == false) _guesses.Note(session.ClientAddress, connection, HashOf(packet.Span));
            if (goesOn != true) return false;
        }

        if (session.LoggedIn)
        {
            // They may have logged in with one id and be using another. The list of who is on
            // can be a second old, so look at who is talking as well.
            if (session.Server.Occupants?.Any(o => o.ConnectionId == connection && !o.Matches(session.Client, connection) && o.Address is not null) == true) return false;
            if (Known.With(connection).Any(s => s != session && s.Server == session.Server && s.InGameIdle < Quiet)) return false;
        }
        else if (earlier is not null)
        {
            session.Route(earlier.Server);
            session.LastCopy = earlier.LastCopy;
            session.Restored = earlier.Restored;
            session.CameAs = earlier.CameAs;
            if (earlier.Player is { } player)
            {
                (earlier.Player, session.Player) = (null, player);
                player.Session = session;
            }
            LogContinues(session.Id, earlier.Id, session.Server);
        }
        else if (servers.Locate(session.Client, connection) is { } server)
        {
            // Right after a login, a server does not know the address yet, so it cannot tell a stranger from them.
            if (Known.With(connection).Any(s => s != session && s.Server == server && s.InGameIdle < Quiet)) return false;
            var starting = Stopwatch.GetElapsedTime(_started);
            // There is only the number to go by, and it is easily guessed. So first whoever is where the server knows them to be.
            if (!session.LoggedIn && !servers.HasExactly(session.Client, connection) && (starting < ExactlyFor || _guesses.HasTriedTooMany(session.ClientAddress))) return false;
            // They may be on another server too, one that has not answered yet.
            if (servers.StillAsking && starting < TimeSpan.FromSeconds(1)) return false;
            session.Route(server);
            session.Restored = starting < StartupTime;
            // The last proxy died while moving them, and may or may not have told them. Either way
            // it is safe to go on with it, and not to go back: they could be loading the next map.
            if (servers.LocateArrival(session.Client, connection, server) is { } next && session.TryPause())
            {
                session.ConnectionId = connection;
                FinishMove?.Invoke(session, next);
            }
        }
        else
        {
            // Not while a server may have yet to say who is on, as after a restart: several who play behind one address would seem to guess.
            if (Stopwatch.GetElapsedTime(_started) > TimeSpan.FromMinutes(1) && !servers.All.Any(s => s.Health.IsDown || s.Occupants is null)) _guesses.NoteUnknown(session.ClientAddress, connection);
            // What the servers say is up to a second old, and just after starting some may not
            // have answered at all. A real player will wait.
            if (session.Age < Patience || servers.StillAsking && Stopwatch.GetElapsedTime(_started) < StartupTime) return false;
            // A game that does not know its server has forgotten it. Telling it saves the player a long wait.
            // Not if it could be a claim about someone who is in the game.
            if (!servers.HasSomeoneAt(session.Client) && session.TakeTurn(TimeSpan.FromSeconds(1))) Inject(session, game.Disconnect());
            return false;
        }

        session.ConnectionId = connection;
        session.Identified = true;
        session.Before = null; // that is who they are
        turnedBack.Forget(session.ClientAddress);
        LogPlayer(session.Id, session.Client, session.Server);
        StartedPlaying?.Invoke(session);
        if (earlier is { Player: not null }) session.Replaces ??= (earlier.Server, connection);
        if (earlier is not null) await ForgetAsync(earlier, ct);
        // Or they would count twice until it notices by itself.
        if (session.Replaces is { Connection: { } old } replaced)
            foreach (var server in new[] { replaced.Server, session.MayBeOn })
                if (server is not null && (server != session.Server || old != connection)) server.LeftBehind.Add(old.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    private static int HashOf(ReadOnlySpan<byte> packet)
    {
        var hash = new HashCode();
        hash.AddBytes(packet);
        return hash.ToHashCode();
    }

    /// <summary>
    /// Whether someone in the game may be another than their address was last known for. A server or this proxy has to know them,
    /// unless the first has left.
    /// </summary>
    private bool MayReplace(Session session, long own, long other)
    {
        var isKnown = servers.Locate(session.Client, other) is not null || Known.With(other).Any(s => s != session && s.Client.Address.Equals(session.Client.Address));
        return session.InGameIdle > Quiet && (isKnown || !session.Server.Has(own));
    }

    private async ValueTask<Session> OpenAsync(SocketAddress from, Socket door, bool isNew, CancellationToken ct, IEnvelope? envelope = null, bool isBeside = false, GameServer? at = null)
    {
        var client = new SocketAddress(from.Family, from.Size);
        from.Buffer.Span[..from.Size].CopyTo(client.Buffer.Span);
        var back = isNew ? turnedBack.ForLogin(client) : null;
        // Someone on their way back has been told which map to load, so there is nothing to choose. Nor if that server has filled
        // up since: it says so itself, while their game would fail on another.
        var server = back?.Server ?? at ?? (isNew ? _choice.Server : null) ?? servers.Entry;
        var session = new Session(++_nextId, client, door, CreateSocket(new IPEndPoint(IPAddress.Any, 0)), server, game.FollowProgress(), game.NewLoginReader(), envelope, Known.Update);
        if (server == back?.Server) session.Before = back?.Connection;
        if (!isBeside)
        {
            _strangers.Admit(session);
            _sessions[client] = session;
            remembered.Forget(client);
        }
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
        turnedBack.Remember(session);
        var isExpected = turnedBack.IsExpectedBack(session);
        Close(session);
        if (session.Player is not { } player) return;
        session.Player = null;
        if (!player.Leave()) return;
        events.Post(player.Id, new PlayerLeft(player, player.WhyLeft(isExpected)), ct);
    }

    /// <summary>For someone who is back in another session, which this one says nothing about any more.</summary>
    public void Drop(Session session)
    {
        lock (_newcomers) Close(session);
    }

    private void Close(Session session)
    {
        if (!_sessions.TryRemove(new(session.ClientAddress, session))) return;
        DropNext(session);
        session.Dispose();
        Known.Update(session);
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct))
        {
            foreach (var session in _sessions.Values)
            {
                // Not while something of theirs is being handled, which may begin a login or have one take over.
                lock (_newcomers)
                {
                    if (session.Next is { } next && next.Idle > QueryTimeout) DropNext(session);
                    if (session.Idle < (session.IsPlayer ? PlayerTimeout : QueryTimeout)) continue;
                    if (session.IsKnown) LogClosed(session);
                    Close(session);
                }
            }
            _strangers.ForgetKnown();
            turnedBack.ForgetOld();
        }
    }

    private static Socket[] OpenDoors(IPEndPoint at)
    {
        // Elsewhere, sockets that share a port do not share what arrives there.
        if (!OperatingSystem.IsLinux()) return [CreateSocket(at)];
        CreateSocket(at).Dispose(); // fails if another program has the port, as those that share it would not
        return [.. Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount, 1, MostDoors)).Select(_ => CreateSocket(at, isShared: true))];
    }

    private static Socket CreateSocket(IPEndPoint bind, bool isShared = false)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            ReceiveBufferSize = 1 << 20,
            SendBufferSize = 1 << 20,
        };
        // SIO_UDP_CONNRESET: Windows otherwise fails receives after an ICMP port-unreachable.
        if (OperatingSystem.IsWindows()) socket.IOControl(unchecked((int)0x9800000C), [0], null);
        if (isShared) socket.SetRawSocketOption(1, 15, [1, 0, 0, 0]); // SOL_SOCKET, SO_REUSEPORT
        socket.Bind(bind);
        return socket;
    }

    public override void Dispose()
    {
        foreach (var door in _doors) door.Dispose();
        foreach (var session in _sessions.Values) session.Dispose();
        base.Dispose();
    }

    [LoggerMessage(LogLevel.Information, "listening on {Address}, default server {Server}")]
    private partial void LogListening(IPEndPoint address, GameServer server);
    [LoggerMessage(LogLevel.Warning, "offline mode: anyone can join under any name and id, so bans and rights by id mean nothing here")]
    private partial void LogOffline();
    [LoggerMessage(LogLevel.Error, "the login of #{Session} could not be prepared on {Server}")]
    private partial void LogPrepareFailed(Exception exception, int session, GameServer server);
    // Not what it says, which could have the ticket in it.
    [LoggerMessage(LogLevel.Error, "#{Session} could not be checked: {Error}")]
    private partial void LogCheckFailed(int session, string error);
    [LoggerMessage(LogLevel.Information, "#{Session} {Client} logs in with a text that cannot be read here. They get in once their server lists them")]
    private partial void LogUnread(int session, IPEndPoint client);
    [LoggerMessage(LogLevel.Information, "#{Session} {Client} waits to get in: their game has the same number for its connection as someone who plays on {Server}. It has another once it has been restarted")]
    private partial void LogTaken(int session, IPEndPoint client, GameServer server);
    [LoggerMessage(LogLevel.Information, "#{Session} {Client} is playing on {Server}")]
    private partial void LogPlayer(int session, IPEndPoint client, GameServer server);
    [LoggerMessage(LogLevel.Information, "the packets of #{Session} are not numbered as expected, so somebody else at the same address could be taken for them. Please report this, with the game")]
    private partial void LogUnsteady(int session);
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
    [LoggerMessage(LogLevel.Information, "#{Session} {Client} looked up a session that the online server no longer has")]
    private partial void LogUnknownSession(int session, IPEndPoint client);
    [LoggerMessage(LogLevel.Warning, "#{Session} greeting the online server failed: {Error}")]
    private partial void LogGreetingFailed(int session, SocketError error);
    [LoggerMessage(LogLevel.Error, "#{Session} forwarding from {Server} failed")]
    private partial void LogForwardFaulted(Exception exception, int session, GameServer server);
    // Name and size only: connect packets carry login material.
    [LoggerMessage(LogLevel.Debug, "#{Session} client -> {Server} {Command} ({Length} bytes)")]
    private partial void LogFromClient(int session, GameServer server, string command, int length);
    [LoggerMessage(LogLevel.Debug, "#{Session} client <- {Server} {Command} ({Length} bytes)")]
    private partial void LogFromServer(int session, GameServer server, string command, int length);
}
