using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Plulocity.Contract;

namespace Plulocity.Core.Links;

internal sealed record AgentOk(string Text, byte[] Payload);
internal sealed record AgentError(AgentFailure Kind, string Reason, Cause Cause = Cause.Other);

internal enum AgentFailure
{
    /// <summary>The agent answered, and said no.</summary>
    Refused,
    /// <summary>No answer in time.</summary>
    Silent,
    /// <summary>Nothing is there to answer.</summary>
    Gone,
}

/// <summary>What an agent said, or why it said nothing.</summary>
internal union AgentReply(AgentOk, AgentError);

/// <summary>What a command came to. <see cref="Outcome.NotKnown"/> if the connection was lost, in which case it must not be sent again.</summary>
internal sealed record CommandResult(Outcome Outcome, string Reason, byte[] Output, bool IsUnreadable, Cause Cause = Cause.Other);

/// <summary>What a server told of itself, and the message it came in.</summary>
internal sealed record ToldState(Envelope Message, State State);

/// <summary>
/// The connections with the agent inside a game server. The proxy opens both and opens them again when they are lost:
/// one for events, state and commands, and one for handing players over, which nothing may hold up.
/// </summary>
internal sealed partial class AgentLink(string server, IPEndPoint address, ProxyKeys keys, ServerHealth health)
{
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(200), ConnectLimit = TimeSpan.FromSeconds(3), HandshakeLimit = TimeSpan.FromSeconds(5),
        DefaultLimit = TimeSpan.FromSeconds(2);

    private const int RefusalsToSay = 3;

    private static readonly HashSet<string> Handovers = ["copy", "import", "release", "arrival", "announced", "address", "login.check", "login.expect"];

    private volatile Lane? _admin, _moves;
    private string? _said, _saidOfVersion;
    private long _saidBroken = long.MinValue / 2;
    private int _refusals; // in a row, as a server that stops can hang up like that once

    public IPEndPoint Address => address;

    // More than a game has room for by far. Without a limit, what a server says could add up to anything.
    private const int MostSlots = 1000, MostPeople = 1000, LongestName = 64, LongestLevel = 256;

    // The lines of a log, and what is typed or comes from a script. Thousands of them can wait to be read.
    private const int LongestLine = 16 * 1024, LongestForProxy = 8 * 1024;

    private static string Cut(string text, int longest) => text.Length <= longest ? text : text[..longest];

    private static State Bounded(State state)
    {
        (state.Slots, state.FreeSlots) = (Math.Min(state.Slots, MostSlots), Math.Min(state.FreeSlots, MostSlots));
        (state.Map, state.Mode, state.More) = (Cut(state.Map, LongestLevel), Cut(state.Mode, LongestLevel), Cut(state.More, LongestLevel));
        while (state.Players.Count > MostPeople) state.Players.RemoveAt(state.Players.Count - 1);
        foreach (var player in state.Players) (player.Name, player.Id) = (Cut(player.Name, LongestName), Cut(player.Id, LongestName));
        return state;
    }

    /// <summary>Everything that has a number, for tools.</summary>
    public EventStore Events { get; } = new(server);

    /// <summary>The last state it told of. Null until then, and while the server is away.</summary>
    public ToldState? Now { get => _now; private set => _now = value; }
    private volatile ToldState? _now;

    /// <summary>What it said of itself when it connected.</summary>
    public Hello? Hello { get; private set; }

    /// <summary>By how many milliseconds the clock of its machine is ahead of the proxy's. Null until it has said.</summary>
    public long? ClockAhead { get; private set; }

    /// <summary>Closes both connections. They are opened again soon.</summary>
    public void HangUp()
    {
        _admin?.HangUp();
        _moves?.HangUp();
    }

    private void TakeClock(long theirs) { if (theirs != 0) ClockAhead = theirs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }

    /// <summary>Every state, as soon as it comes. Only the last matters.</summary>
    public Channel<(uint Start, State State)> States { get; } = Channel.CreateBounded<(uint, State)>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });

    /// <summary>What is for the proxy: what players typed, and what scripts sent. Nothing from before it was there.</summary>
    public Channel<Envelope> ForProxy { get; } = Channel.CreateBounded<Envelope>(new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest });

    /// <summary>The game's log, while <see cref="WantsLog"/> says that somebody reads it. The oldest go if nobody keeps up.</summary>
    public Channel<Envelope> Log { get; } = Channel.CreateBounded<Envelope>(new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest });
    public Func<bool> WantsLog { get; set; } = () => false;

    private readonly Queue<(ulong Visit, Reason Why)> _left = new(); // its own lock

    /// <summary>Why somebody left that server, if it has said so lately.</summary>
    public Reason? WhyLeft(ulong visit)
    {
        lock (_left) return _left.Where(l => l.Visit == visit).Select(l => (Reason?)l.Why).FirstOrDefault();
    }

    private void TakeLeave(PlayerLeft left)
    {
        const int most = 256;
        lock (_left)
        {
            _left.Enqueue((left.Connection, left.Why));
            if (_left.Count > most) _left.Dequeue();
        }
    }

    /// <summary>Which agent this proxy has for it, or empty. Another proxy then leaves a server alone that has it.</summary>
    public string HandsOut { get; set; } = "";

    /// <summary>Called when something is there that has no agent and waits to be given one. Returns when it is done.</summary>
    public Func<Hello, AgentFiles, CancellationToken, Task>? GiveAgent { get; set; }

    /// <summary>How long a message takes there and back.</summary>
    public TimeSpan Delay => _moves?.Delay is { } delay && delay > TimeSpan.Zero ? delay : _admin?.Delay ?? TimeSpan.Zero;

    /// <summary>A limit for something that takes this long nearby.</summary>
    public TimeSpan Within(TimeSpan nearby) => nearby + Delay * 4;

    // ---- asking ----

    /// <summary>Has the agent do something that only this proxy knows of. See the agents' "requests".</summary>
    /// <param name="command">What.</param>
    /// <param name="ct">Stops waiting.</param>
    /// <param name="arg">Depends on the command.</param>
    /// <param name="payload">As well.</param>
    /// <param name="timeout">How long to wait. After that, the agent does not do it any more.</param>
    /// <param name="from">The server a player comes from.</param>
    /// <param name="since">The last copy of a player that arrived.</param>
    /// <param name="who">Who a player is, by what the proxy knows.</param>
    /// <param name="client">The number of their connection, for an import.</param>
    public async Task<AgentReply> SendAsync(string command, CancellationToken ct, string arg = "-", ReadOnlyMemory<byte> payload = default, TimeSpan? timeout = null, string from = "", ulong since = 0, KnownAs? who = null, long? client = null)
    {
        if ((Handovers.Contains(command) ? _moves : _admin) is not { } lane) return new AgentError(AgentFailure.Gone, "agent unreachable");
        var limit = Within(timeout ?? DefaultLimit);
        var ask = new Ask { Argument = arg, Payload = UnsafeByteOperations.UnsafeWrap(payload), Patience = (uint)limit.TotalMilliseconds, From = from, Base = since, Who = who?.Id ?? "", Confirmed = who?.IsCertain == true };
        if (client is { } number) ask.Client = number;
        return await AskAsync(lane, "agent." + command, ask.ToByteString(), limit, ct) is not { } result ? new AgentError(AgentFailure.Silent, "agent timed out")
            : result.Outcome switch
            {
                Outcome.Done => new AgentOk(result.Reason, result.Output),
                Outcome.NotKnown => new AgentError(AgentFailure.Gone, "agent hung up"),
                _ => new AgentError(AgentFailure.Refused, result.Reason, result.Cause),
            };
    }

    /// <summary>Has the agent run a command as tools send them. Null if there was no answer in time.</summary>
    public async Task<CommandResult?> RunAsync(string type, ByteString body, TimeSpan limit, CancellationToken ct) =>
        _admin is not { } lane ? new(Outcome.Failed, "the server is down", [], false)
        : Hello?.Can.Contains(type) != true ? new(Outcome.Failed, "this server cannot do that", [], false)
        : await AskAsync(lane, type, body, limit, ct);

    private static int MostFor(string type) => type switch { "agent.copy" => Lane.LongAnswer, "exec" or "dvar.get" => Lane.PrintedAnswer, _ => Lane.ShortAnswer };

    /// <summary>Null if there was no answer in time.</summary>
    internal static async Task<CommandResult?> AskAsync(Lane lane, string type, ByteString body, TimeSpan limit, CancellationToken ct)
    {
        var done = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<ByteString> pieces = [];
        var started = Stopwatch.GetTimestamp();
        ulong request;
        Task<ulong>? asking = null;
        try
        {
            asking = lane.AskAsync(type, body, piece =>
            {
                if (piece is null) { done.TrySetResult(new(Outcome.NotKnown, "the connection was lost before the answer", [], false)); return; }
                pieces.Add(piece.Output);
                if (!piece.More) done.TrySetResult(new(piece.Outcome, piece.Reason, pieces.Count == 1 ? piece.Output.ToByteArray() : [.. pieces.SelectMany(p => p)], piece.Unreadable, piece.Cause));
            }, ct, MostFor(type));
            request = await asking.WaitAsync(limit, ct);
        }
        // It may still go out, as it cannot be stopped in the middle. By then the agent finds that it is too late.
        catch (Exception e) when (e is TimeoutException or OperationCanceledException && asking is not null)
        {
            _ = asking.ContinueWith(sent => { if (sent.IsCompletedSuccessfully) lane.Forget(sent.Result); else _ = sent.Exception; }, TaskScheduler.Default);
            if (e is TimeoutException) return null;
            throw;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { return new(Outcome.NotKnown, "the connection was lost", [], false); }
        var left = limit - Stopwatch.GetElapsedTime(started);
        try { return await done.Task.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, ct); }
        catch (TimeoutException) { return null; }
        finally { lane.Forget(request); }
    }

    /// <summary>Passes a tool's command on as it is. The answer is called for each piece of the result, and with null if the connection was lost.</summary>
    /// <returns>False if there is no connection, so that nothing was done.</returns>
    public async Task<bool> PassOnAsync(string type, ByteString body, Action<Result?> answer, CancellationToken ct)
    {
        if (_admin is not { } lane) return false;
        try { await lane.AskAsync(type, body, answer, ct, MostFor(type)); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { answer(null); }
        return true;
    }

    // ---- being connected ----

    /// <summary>Goes on until cancelled.</summary>
    public Task RunAsync(ILogger log, CancellationToken ct) => Together.RunAsync(StayAsync(Contract.Lane.Admin, log, ct), StayAsync(Contract.Lane.Moves, log, ct));

    private async Task StayAsync(Contract.Lane which, ILogger log, CancellationToken ct)
    {
        while (true)
        {
            string? problem = null;
            try { await ConnectAsync(which, log, ct); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } // only silence, which may be the network
            catch (SocketException e) when (e.SocketErrorCode is SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown) { }
            catch (EndlessAnswerException e)
            {
                if (which == Contract.Lane.Admin) health.MarkGone();
                if (Environment.TickCount64 - _saidBroken > 10_000) LogEndless(log, server, e.Message);
                _saidBroken = Environment.TickCount64;
            }
            catch (KeyRefusedException) when (which == Contract.Lane.Admin)
            {
                health.MarkGone();
                if (++_refusals >= RefusalsToSay) problem = "it hangs up on it";
            }
            catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException) { if (which == Contract.Lane.Admin) health.MarkGone(); }
            catch (UnauthorizedAccessException e) { problem = e.Message; if (which == Contract.Lane.Admin) health.MarkGone(); }
            catch (Exception e) when (!ct.IsCancellationRequested) // whatever it sent
            {
                if (which == Contract.Lane.Admin) health.MarkGone();
                if (Environment.TickCount64 - _saidBroken > 10_000) LogBroken(log, e, server);
                _saidBroken = Environment.TickCount64;
                await Task.Delay(1000, ct);
            }
            if (problem is not null && problem != _said) LogNotLetIn(log, server, _said = problem);
            await Task.Delay(Retry, ct);
        }
    }

    private async Task ConnectAsync(Contract.Lane which, ILogger log, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(ConnectLimit);
            await tcp.ConnectAsync(address, limit.Token);
        }
        var key = keys.Current;
        Lane lane;
        Hello hello;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(HandshakeLimit);
            try { (lane, hello) = await Lane.BeginAsync(tcp, key, limit.Token); }
            catch (IOException) when (!ct.IsCancellationRequested && tcp.Client is { } socket && !health.IsDown && which == Contract.Lane.Moves) { throw new IOException("it hung up"); }
        }
        await using var _ = lane;
        if (which == Contract.Lane.Admin) _refusals = 0;
        if (!Lane.IsSame(hello.Secret, key.AgentSecret)) throw new UnauthorizedAccessException("what it says is not the secret in this proxy's line for servers");
        if (which == Contract.Lane.Admin) _said = null;
        if (hello.WantsAgent)
        {
            if (which == Contract.Lane.Admin) health.MarkGone(); // whatever takes its agent is not a game yet
            if (which == Contract.Lane.Admin && GiveAgent is { } give) await GiveAsync(lane, hello, give, ct);
            else await Task.Delay(1000, ct);
            throw new IOException("it has no agent yet");
        }
        if (which == Contract.Lane.Admin && Lane.OtherVersion(hello) is var other && other != _saidOfVersion && (_saidOfVersion = other) is not null) LogOtherVersion(log, server, other!);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var last = Events.Last;
        await lane.SendAsync(new Envelope
        {
            Kind = Kind.Hello,
            Body = new Hello { Version = Lane.ContractVersion, Lane = which, Build = HandsOut, From = { new Position { Start = last.Start, Sequence = last.Number } } }.ToByteString(),
        }, stop.Token);
        var signs = lane.SaySignsOfLifeAsync(stop.Token);
        try
        {
            if (which == Contract.Lane.Moves) _moves = lane;
            else
            {
                TakeClock(hello.Clock);
                (_admin, Hello) = (lane, hello);
            }
            // Whatever happened before this proxy knew the server is for tools alone.
            var old = last.Start == 0 ? hello.Now.FirstOrDefault() : null;
            var told = false; // its state, on this connection
            while (true)
            {
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
                quiet.CancelAfter(Lane.Silence);
                if (await lane.ReadAsync(quiet.Token) is not { } message) throw new IOException("it hung up");
                if (which == Contract.Lane.Moves) { lane.TakeAnswer(message); continue; }
                switch (message.Kind)
                {
                    case Kind.Hello:
                        Hello = Contract.Hello.Parser.ParseFrom(message.Body);
                        break;
                    case Kind.State:
                        var state = Bounded(State.Parser.ParseFrom(message.Body));
                        Now = new(message, state);
                        await States.Writer.WriteAsync((message.Start, state), ct);
                        if (!told) health.Hear(TimeSpan.Zero, loading: false, busy: false);
                        told = true;
                        StateChanged?.Invoke();
                        break;
                    case Kind.Event when message.Sequence == 0:
                        if (message.Body.Length <= LongestForProxy) ForProxy.Writer.TryWrite(message);
                        break;
                    case Kind.Event:
                        var isOld = old is not null && message.Start == old.Start && message.Sequence <= old.Sequence;
                        if (!Events.Add(message) || isOld) break;
                        if (message.Type == "script" && message.Body.Length <= LongestForProxy) ForProxy.Writer.TryWrite(message);
                        else if (message.Type == "log" && message.Body.Length <= LongestLine && WantsLog()) Log.Writer.TryWrite(message);
                        else if (message.Type == "player.left") TakeLeave(PlayerLeft.Parser.ParseFrom(message.Body));
                        break;
                    case Kind.Alive when message.Request == 0:
                        var alive = Alive.Parser.ParseFrom(message.Body);
                        TakeClock(alive.Clock);
                        if (told) health.Hear(TimeSpan.FromMilliseconds(alive.FrameAge), alive.Loading, alive.Busy);
                        break;
                    default:
                        lane.TakeAnswer(message);
                        break;
                }
            }
        }
        catch (InvalidProtocolBufferException e) { throw new IOException(e.Message, e); }
        finally
        {
            if (which == Contract.Lane.Moves) _moves = null; else _admin = null;
            await stop.CancelAsync();
            await signs.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Called when <see cref="Now"/> has changed.</summary>
    public event Action? StateChanged;

    // ---- servers without an agent ----

    private static async Task GiveAsync(Lane lane, Hello hello, Func<Hello, AgentFiles, CancellationToken, Task> give, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await lane.SendAsync(new Envelope { Kind = Kind.Hello, Body = new Hello { Version = Lane.ContractVersion }.ToByteString() }, stop.Token);
        var reading = Task.Run(async () => { while (await lane.ReadAsync(stop.Token) is { } message) lane.TakeAnswer(message); }, CancellationToken.None);
        try { await give(hello, new(lane), stop.Token); }
        finally
        {
            await stop.CancelAsync();
            await reading.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [LoggerMessage(LogLevel.Error, "{Server} sent something that the proxy cannot deal with. It is disconnected, and may try again")]
    private static partial void LogBroken(ILogger logger, Exception exception, string server);
    [LoggerMessage(LogLevel.Error, "{Server} was disconnected: {Problem}")]
    private static partial void LogEndless(ILogger logger, string server, string problem);
    [LoggerMessage(LogLevel.Warning, "the agent of {Server} may not fit this proxy: {Problem}")]
    private static partial void LogOtherVersion(ILogger logger, string server, string problem);
    [LoggerMessage(LogLevel.Error, "{Server} is there but does not know this proxy: {Problem}. Put the line that the command \"agents\" shows into its PLULOCITY_PROXY and start it again")]
    private static partial void LogNotLetIn(ILogger logger, string server, string problem);
}

/// <summary>Sends an agent's files to a server that waits for them.</summary>
internal sealed class AgentFiles(Lane lane)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>Returns what went wrong, or null.</summary>
    public async Task<string?> SendAsync(string command, string argument, byte[] payload, CancellationToken ct) =>
        await AgentLink.AskAsync(lane, "agent." + command, new Ask { Argument = argument, Payload = UnsafeByteOperations.UnsafeWrap(payload) }.ToByteString(), Limit, ct) is not { } result ? "it did not answer"
            : result.Outcome == Outcome.Done ? null : result.Reason;
}
