using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Google.Protobuf;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Contract;

namespace Plulocity.Core.Links;

/// <summary>
/// Where admin tools such as IW4MAdmin connect: one connection for the whole network. They get what the servers' agents
/// tell, unchanged and in order, and what only the proxy knows. Their commands go to the agents, but for moves.
/// </summary>
internal sealed partial class ToolServer(NetworkConfig config, ServerRegistry servers, Roster roster, Relay relay, Functions plugins, GivenScripts scripts, ProxyKeys keys, EventBus events, ILogger<ToolServer> log) : BackgroundService
{
    // For the tools' own class.
    private NetworkConfig Config => config;
    private ServerRegistry Servers => servers;
    private Roster Roster => roster;
    private Functions Plugins => plugins;
    private GivenScripts Scripts => scripts;

    private const int MostStrangers = 64, MostTools = 16, MostAtOnce = 256 * 1024;
    private const string Read = "read", Run = "run", OfTheProxy = "";
    private static readonly TimeSpan HandshakeLimit = TimeSpan.FromSeconds(5), Regularly = TimeSpan.FromMilliseconds(500), ClockInterval = TimeSpan.FromSeconds(3), RefusalInterval = TimeSpan.FromSeconds(10);
    private static readonly string[] Commands = ["move", "say", "tell", "kick", "exec", "dvar.get", "dvar.set", "script.send", "player.settings", GivenScripts.Command];
    /// <summary>What this is, and which version.</summary>
    public static readonly string Software = $"Plulocity {Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]}";

    private readonly uint _start = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private readonly EventStore _own = new(OfTheProxy);
    private readonly Lock _ownLock = new();
    private ulong _ownCount;
    private readonly ConcurrentDictionary<Tool, bool> _tools = new();
    private readonly LinkedList<(CancellationTokenSource Limit, IPAddress? From)> _strangers = new();
    private long _refusedAt;

    /// <summary>What to paste into a tool's settings.</summary>
    /// <param name="config">The network.</param>
    /// <param name="keys">The proxy's.</param>
    public static string Lines(NetworkConfig config, ProxyKeys keys)
    {
        if (config.Tools is not { } at) return $"{config.Id} takes no tools. Give \"tools\" an address and port in its network.json, and restart it";
        var address = config.ToolsAddress ?? (at.Address.Equals(IPAddress.Any) ? $"ADDRESS-OF-THIS-PROXY:{at.Port}" : at.ToString());
        var text = new StringBuilder();
        foreach (var (role, what) in new[] { (Run, "to run commands and move players too"), (Read, "only to watch, which includes the addresses of players") })
            text.Append(CultureInfo.InvariantCulture, $"{what}:\n{string.Join(',', new[] { keys.Current, keys.Next }.OfType<ProxyKey>().Select(k => $"plulocity://{address}/{k.Fingerprint}.{k.ToolSecret(config.Id, role)}"))}\n");
        return text.ToString().TrimEnd('\n');
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Steady.KeepAsync(log, RunAsync, stoppingToken);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        if (config.Tools is not { } address) return;
        using var up = events.Subscribe<ServerUp>("", (e, _) => Tell("server.up", e.Server.Name), HandlerOrder.First);
        using var down = events.Subscribe<ServerDown>("", (e, _) => Tell("server.down", e.Server.Name), HandlerOrder.First);
        using var added = events.Subscribe<ServerAdded>("", (e, _) => Tell("server.added", e.Server.Name), HandlerOrder.First);
        using var removed = events.Subscribe<ServerRemoved>("", (e, _) => Tell("server.removed", e.Server.Name), HandlerOrder.First);

        // Whoever has a line that others have seen as well could stay for as long as they like otherwise.
        void DropAll() { foreach (var tool in _tools.Keys) if (tool.Key != keys.Current) tool.Drop(); }
        keys.Changed += DropAll;
        using var forget = stoppingToken.UnsafeRegister(_ => keys.Changed -= DropAll, null);

        using var listener = await ListenAsync(address, stoppingToken);
        LogListening(address, config.Id);
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stoppingToken); }
            catch (SocketException) { await Task.Delay(100, stoppingToken); continue; } // gone before it was let in, or there are no more to be had
            _ = ServeAsync(client, stoppingToken);
        }
    }

    /// <summary>Tries until it can. A network that containers share, and its address, may be there a moment later than the proxy.</summary>
    private async Task<TcpListener> ListenAsync(IPEndPoint address, CancellationToken ct)
    {
        SocketError? said = null;
        while (true)
        {
            var listener = new TcpListener(address);
            try { listener.Start(); return listener; }
            catch (SocketException e)
            {
                listener.Dispose();
                if (e.SocketErrorCode != said) LogCannotListen(address, e.SocketErrorCode, ListenAgain.TotalSeconds); // players can do without it
                said = e.SocketErrorCode;
            }
            await Task.Delay(ListenAgain, ct);
        }
    }

    private static readonly TimeSpan ListenAgain = TimeSpan.FromSeconds(5);

    private ValueTask Tell(string type, string server)
    {
        lock (_ownLock)
            _own.Add(new Envelope { Kind = Kind.Event, Start = _start, Sequence = ++_ownCount, Type = type, Body = new ServerChanged { Server = server }.ToByteString(), At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
        return ValueTask.CompletedTask;
    }

    private async Task ServeAsync(TcpClient client, CancellationToken stopping)
    {
        using var _ = client;
        var from = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
        Lane lane;
        Hello hello;
        var key = keys.Current;
        // Only so many who have said nothing yet. Whoever has the most of them makes room, so that they keep nobody out.
        var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(HandshakeLimit);
        LinkedListNode<(CancellationTokenSource, IPAddress?)> place;
        lock (_strangers)
        {
            if (_strangers.Count >= MostStrangers)
            {
                var most = _strangers.GroupBy(s => s.From).MaxBy(g => g.Count())!.First();
                _strangers.Remove(most);
                most.Limit.CancelAfter(0);
            }
            place = _strangers.AddLast((limit, from));
        }
        try { (lane, hello) = await Lane.BeginAsync(client, key, limit.Token); }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { return; }
        finally { lock (_strangers) { if (place.List is not null) _strangers.Remove(place); limit.Dispose(); } }

        await using var __ = lane;
        var role = Lane.IsSame(hello.Secret, key.ToolSecret(config.Id, Run)) ? Run : Lane.IsSame(hello.Secret, key.ToolSecret(config.Id, Read)) ? Read : null;
        if (role is null)
        {
            var before = Interlocked.Read(ref _refusedAt);
            if ((before == 0 || Stopwatch.GetElapsedTime(before) > RefusalInterval) && Interlocked.CompareExchange(ref _refusedAt, Stopwatch.GetTimestamp(), before) == before) LogRefused(from);
            return;
        }
        if (_tools.Keys.Count(t => t.Role == role) >= MostTools) { LogTooMany(from); return; }
        using var tool = new Tool(this, lane, role, key);
        _tools[tool] = true;
        if (key != keys.Current) { _tools.TryRemove(tool, out bool _); return; }
        LogCame(hello.Software, from, role);
        if (Lane.OtherVersion(hello) is { } other) LogOtherVersion(hello.Software, from, other);
        try { await tool.RunAsync(hello, stopping); }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidProtocolBufferException) { }
        finally
        {
            _tools.TryRemove(tool, out bool _);
            if (!stopping.IsCancellationRequested) LogLeft(hello.Software, from);
        }
    }

    /// <summary>A server's state as tools get it: what its agent says, and what the proxy knows about it.</summary>
    private Envelope Describe(GameServer server, ToldState? now)
    {
        var state = now?.State.Clone() ?? new State();
        state.Online = server.IsOnline && now is not null;
        state.Open = server.IsOpen;
        state.First = server == servers.Default;
        state.Address = server.EndPoint.ToString();
        state.Unmanaged = server.IsPlain;
        state.Game = config.Adapter.Id;
        // Who was on it is on their way to another, or gone.
        if (!state.Online) state.Players.Clear();
        foreach (var player in state.Players) player.Confirmed = config.Adapter.Logins is null ? Occupant.IsCertain(config.Adapter, player.Id, player.Confirmed) : relay.Find(server, player.Client)?.Player is { IsConfirmed: true } known && known.Id == player.Id;
        return new Envelope { Kind = Kind.State, Server = server.Name, Start = now?.Message.Start ?? 0, Sequence = now?.Message.Sequence ?? 0, Body = state.ToByteString() };
    }

    // ---- one tool ----

    private sealed class Tool(ToolServer host, Lane lane, string role, ProxyKey key) : IDisposable
    {
        private readonly CancellationTokenSource _dropped = new();

        public string Role => role;
        public ProxyKey Key => key;

        /// <summary>Hangs up. It can come back with a line that still counts.</summary>
        public void Drop() { try { _dropped.Cancel(); } catch (ObjectDisposedException) { } }

        private sealed class Followed(EventStore store, GameServer? server, Action changed) : IDisposable
        {
            public EventStore Store => store;
            public GameServer? Server => server;
            public ulong Place;
            public (uint Start, ulong Number) Last; // sent, or before that the last that need not be
            public (uint Start, ulong Number) Seen; // before it connected
            public byte[]? Told;
            public bool IsDue = true;
            public long Clocked;

            public Followed Begin()
            {
                store.Changed += changed;
                if (server is not null) server.Link.StateChanged += changed;
                return this;
            }
            public void Dispose()
            {
                store.Changed -= changed;
                if (server is not null) server.Link.StateChanged -= changed;
            }
        }

        private readonly ConcurrentQueue<byte[]> _answers = new();
        private readonly ConcurrentDictionary<string, bool> _changed = new();
        private readonly SemaphoreSlim _news = new(0, 1);

        private void Wake(string? server)
        {
            if (server is not null) _changed[server] = true;
            try { _news.Release(); }
            catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException) { } // awake already, or gone
        }

        public async Task RunAsync(Hello hello, CancellationToken stopping)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopping, _dropped.Token);
            var positions = hello.From.GroupBy(p => p.Server).ToDictionary(g => g.Key, g => g.First());
            var answer = new Hello { Version = Lane.ContractVersion, Software = Software, Game = host.Config.Adapter.Id, Network = host.Config.PublicName, Role = role, Address = host.Config.Listen.ToString() };
            answer.Can.AddRange(Commands);
            await lane.SendAsync(new Envelope { Kind = Kind.Hello, Start = host._start, Body = answer.ToByteString() }, stop.Token);
            Task[] all = [SendAsync(positions, stop.Token), lane.SaySignsOfLifeAsync(stop.Token), ReceiveAsync(stop.Token)];
            try { await await Task.WhenAny(all); }
            finally
            {
                await stop.CancelAsync();
                foreach (var task in all) await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        public void Dispose() { _news.Dispose(); _dropped.Dispose(); }

        private async Task SendAsync(Dictionary<string, Position> positions, CancellationToken ct)
        {
            var followed = new Dictionary<string, Followed>();
            Follow(OfTheProxy, host._own, null);
            var swept = 0L;
            try
            {
                while (true)
                {
                    var sweep = Stopwatch.GetElapsedTime(swept) > Regularly;
                    if (sweep)
                    {
                        swept = Stopwatch.GetTimestamp();
                        var all = host.Servers.All;
                        foreach (var server in all) if (!followed.TryGetValue(server.Name, out var known) || known.Server != server) Follow(server.Name, server.Link.Events, server);
                        foreach (var (name, gone) in followed.Where(f => f.Value.Server is { } s && !all.Contains(s)).ToArray()) { Leave(name, gone); followed.Remove(name); }
                    }
                    var batch = new List<byte[]>();
                    while (_answers.TryDequeue(out var answer)) batch.Add(answer);
                    var more = false;
                    foreach (var (name, one) in followed)
                    {
                        if (!_changed.TryRemove(name, out _) && !sweep && !one.IsDue) continue;
                        one.IsDue = false;
                        // Before the events, as their age is only known by it.
                        if (one.Server?.Link.ClockAhead is { } ahead && Stopwatch.GetElapsedTime(one.Clocked) > ClockInterval)
                        {
                            one.Clocked = Stopwatch.GetTimestamp();
                            batch.Add(Lane.Pack(new Envelope { Kind = Kind.Alive, Server = name, Body = new Alive { Clock = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ahead }.ToByteString() }));
                        }
                        var now = one.Server?.Link.Now; // first, so that the events it includes are among those below
                        var before = batch.Count;
                        var (next, last) = one.Store.Take(one.Place, one.Seen, batch, MostAtOnce);
                        if (next != one.Place)
                        {
                            // Without a gap, a state would come by itself soon enough. With one, it has to be made up for at once.
                            if (next - one.Place != (ulong)(batch.Count - before)) one.Told = null;
                            one.Place = next;
                            if (batch.Count > before) one.Last = last;
                        }
                        // In order, so not before all that it includes.
                        if (one.Place != one.Store.End) { one.IsDue = more = true; continue; }
                        if (one.Server is null) continue;
                        var packed = Lane.Pack(host.Describe(one.Server, now));
                        if (one.Told is { } told && told.AsSpan().SequenceEqual(packed)) continue;
                        one.Told = packed;
                        batch.Add(packed);
                    }
                    if (batch.Count > 0) await lane.SendAsync(batch, ct);
                    if (!more) await _news.WaitAsync(Regularly, ct);
                }
            }
            finally { foreach (var one in followed.Values) one.Dispose(); }

            void Follow(string name, EventStore store, GameServer? server)
            {
                if (followed.Remove(name, out var before)) Leave(name, before);
                followed[name] = new Followed(store, server, () => Wake(name))
                {
                    Place = positions.TryGetValue(name, out var at) ? store.After(at.Start, at.Sequence) : store.End,
                    Seen = at is null ? default : (at.Start, at.Sequence),
                    Last = at is null ? store.Last : (at.Start, at.Sequence),
                }.Begin();
            }

            // A server can be taken out and put back while its game goes on, and then its agent tells the last minute again.
            void Leave(string name, Followed one)
            {
                one.Dispose();
                if (one.Last.Start != 0) positions[name] = new Position { Server = name, Start = one.Last.Start, Sequence = one.Last.Number };
            }
        }

        private async Task ReceiveAsync(CancellationToken ct)
        {
            while (true)
            {
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
                quiet.CancelAfter(Lane.Silence);
                if (await lane.ReadAsync(quiet.Token) is not { } message) return;
                if (message is { Kind: Kind.Command, Request: not 0 }) await TakeAsync(message, ct);
                else lane.TakeAnswer(message); // tools send signs of life, and answer those of the proxy
            }
        }

        private void Answer(Envelope message)
        {
            _answers.Enqueue(Lane.Pack(message));
            Wake(null);
        }

        private void Answer(Envelope command, Outcome outcome, string reason = "") => Answer(command, new Result { Outcome = outcome, Reason = reason });
        private void Answer(Envelope command, Result result) => Answer(new Envelope { Kind = Kind.Result, Server = command.Server, Request = command.Request, Body = result.ToByteString() });

        private async Task TakeAsync(Envelope command, CancellationToken ct)
        {
            if (role != Run) { Answer(command, Outcome.Failed, "the line this tool was given is only for watching"); return; }
            if (command.Type == "move") { _ = MoveAsync(command, ct); return; }
            if (command.Type.StartsWith(Functions.ToolPrefix, StringComparison.Ordinal)) { _ = AskPluginAsync(command, ct); return; }
            if (command is { Type: "say", Server: OfTheProxy })
            {
                foreach (var each in host.Servers.All) await each.Link.PassOnAsync("say", command.Body, _ => { }, ct);
                Answer(command, Outcome.Done);
                return;
            }
            if (command is { Type: GivenScripts.Command, Server: OfTheProxy })
            {
                var problem = host.Scripts.TakeFromTool(command.Body);
                Answer(command, problem is null ? Outcome.Done : Outcome.Failed, problem ?? "");
                return;
            }
            // What the proxy and its agents say among themselves is nobody else's.
            if (!Commands.Contains(command.Type)) { Answer(command, Outcome.Failed, "this version does not know that command"); return; }
            if (!host.Servers.TryGet(command.Server, out var server)) { Answer(command, Outcome.Failed, $"there is no server called {command.Server}"); return; }
            if (!await server.Link.PassOnAsync(command.Type, command.Body, piece => Answer(command, piece ?? new Result { Outcome = Outcome.NotKnown, Reason = "the connection with the server was lost before it answered" }), ct))
                Answer(command, Outcome.Failed, server.IsPlain ? "the server runs without its agent" : "the server is down");
        }

        private async Task AskPluginAsync(Envelope command, CancellationToken ct)
        {
            try { Answer(command, await host.Plugins.RunForToolAsync(command.Type, command.Body.Memory, ct)); }
            catch (OperationCanceledException) { }
        }

        private async Task MoveAsync(Envelope command, CancellationToken ct)
        {
            try
            {
                var move = Move.Parser.ParseFrom(command.Body);
                var player = move.Connection != 0 ? host.Find(move.Connection, command.Server) : host.Roster.Players.FirstOrDefault(p => p.Id.Equals(move.Id, StringComparison.OrdinalIgnoreCase));
                var problem = player is null ? "they are not on the network"
                    : !host.Servers.TryGet(move.To, out var target) ? $"there is no server called {move.To}"
                    : await player.MoveToAsync(target, cancellationToken: ct) is Api.Players.NotMoved no ? no.Reason : null;
                Answer(command, problem is null ? Outcome.Done : Outcome.Failed, problem ?? "");
            }
            catch (InvalidProtocolBufferException) { Answer(command, Outcome.Failed, "it cannot be read"); }
            catch (OperationCanceledException) { }
        }
    }

    /// <summary>By the number of their visit. The server's name is there in case two have the same, and can be left out.</summary>
    private Player? Find(ulong visit, string on)
    {
        Player[] found = [.. servers.All.Where(s => on == OfTheProxy || s.Name == on)
            .Select(s => s.Link.Now?.State.Players.FirstOrDefault(p => p.Connection == visit) is { } person ? relay.Find(s, person.Client)?.Player : null).OfType<Player>().Distinct()];
        return found.Length == 1 ? found[0] : null;
    }

    [LoggerMessage(LogLevel.Information, "admin tools can connect to {Address}. The command \"{Network} tools\" shows what to paste into theirs")]
    private partial void LogListening(IPEndPoint address, string network);
    [LoggerMessage(LogLevel.Error, "no admin tool can connect, because {Address} cannot be used: {Error}. It is tried again every {Seconds} seconds")]
    private partial void LogCannotListen(IPEndPoint address, SocketError error, double seconds);
    [LoggerMessage(LogLevel.Information, "{Software} connected from {Address}, to {Role}")]
    private partial void LogCame(string software, IPAddress? address, string role);
    [LoggerMessage(LogLevel.Warning, "{Software} at {Address} may not fit this proxy: {Problem}")]
    private partial void LogOtherVersion(string software, IPAddress? address, string problem);
    [LoggerMessage(LogLevel.Information, "{Software} at {Address} is gone")]
    private partial void LogLeft(string software, IPAddress? address);
    [LoggerMessage(LogLevel.Warning, "refused an admin tool from {Address}, whose line is not one of this network")]
    private partial void LogRefused(IPAddress? address);
    [LoggerMessage(LogLevel.Warning, "refused an admin tool from {Address}, as there are too many")]
    private partial void LogTooMany(IPAddress? address);
}
