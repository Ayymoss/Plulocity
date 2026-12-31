using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Plulocity.Contract;

// Thousands of players on simulated game servers, through a real proxy. tests/Scale/run starts all of it.
//   world PLAYERS LINES NETWORKS UP DOWN CHANGED   LINES of the log a second for each server, UP and DOWN packets a second for
//                                                  each player, CHANGED bytes in each copy of a player
//   tool LINE ...                                  watches networks as IW4MAdmin does, each by its line
// Both take commands on their standard input, and answer on the output. Everything is on one machine, so one clock will do.
Console.OutputEncoding = Encoding.UTF8;
if (args is ["world", ..]) World.Run([.. args[1..].Select(int.Parse)]);
else if (args is ["tool", ..]) Tool.Run(args[1..]);
else Console.WriteLine("world or tool");

internal static class Clock
{
    public static long Us => Stopwatch.GetTimestamp() * 1_000_000 / Stopwatch.Frequency;

    public static string Spread(List<double> ms)
    {
        if (ms.Count == 0) return "none";
        ms.Sort();
        return $"middle {ms[ms.Count / 2]:F2}, 99 of 100 {ms[(int)(ms.Count * .99)]:F2}, longest {ms[^1]:F1} ms of {ms.Count}";
    }

    public static List<double> Take(ConcurrentQueue<double> from)
    {
        List<double> all = [];
        while (from.TryDequeue(out var one)) all.Add(one);
        return all;
    }
}

/// <summary>One end of an encrypted connection, in the role of whoever checks the proxy's certificate.</summary>
internal sealed class Lane(SslStream stream) : IDisposable
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly byte[] _length = new byte[4];

    public static async Task<Lane> BeginAsync(TcpClient tcp, string fingerprint)
    {
        tcp.NoDelay = true;
        var ssl = new SslStream(tcp.GetStream(), false, (_, certificate, _, _) =>
            System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(certificate!.GetRawCertData())) == fingerprint);
        await ssl.AuthenticateAsClientAsync("plulocity");
        return new(ssl);
    }

    public async Task<Envelope> ReadAsync()
    {
        await stream.ReadExactlyAsync(_length);
        var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(_length)];
        await stream.ReadExactlyAsync(body);
        return Envelope.Parser.ParseFrom(body);
    }

    /// <summary>All at once, as the agents do.</summary>
    public async Task SendAsync(params IReadOnlyList<Envelope> messages)
    {
        var all = new byte[messages.Sum(m => 4 + m.CalculateSize())];
        var at = 0;
        foreach (var message in messages)
        {
            var size = message.CalculateSize();
            BinaryPrimitives.WriteInt32LittleEndian(all.AsSpan(at), size);
            message.WriteTo(all.AsSpan(at + 4, size));
            at += 4 + size;
        }
        await _turn.WaitAsync();
        try
        {
            await stream.WriteAsync(all);
            await stream.FlushAsync();
        }
        finally { _turn.Release(); }
    }

    public void Dispose() => stream.Dispose();
}

internal static class World
{
    private const int FirstPort = 20000, Threads = 6;
    private static readonly int[] Sizes = [18, 24, 32, 48, 64];

    public static void Run(int[] a)
    {
        var (count, lines, networks, up, down) = (a[0], a[1], a[2], a[3], a[4]);
        GameServer.Changed = a[5];
        List<GameServer> servers = [];
        var people = new Person[count];
        var room = 0;
        for (var k = 0; k < count; k++)
        {
            if (room == 0)
            {
                var slots = Sizes[servers.Count % Sizes.Length];
                servers.Add(new(servers.Count, FirstPort + 4 * servers.Count, slots));
                room = slots * 85 / 100;
            }
            var on = servers[^1];
            room--;
            var person = people[k] = new(k + 1, new(new IPAddress([127, 1, (byte)(k / 200), (byte)(1 + k % 200)]), 0), 28950 + 10 * (on.Index % networks), on.Index);
            on.On[person.Id] = person;
        }
        File.WriteAllLines("/io/map.txt", servers.Select(s => $"{s.Index % networks} {s.Index} {s.Port}"));
        foreach (var server in servers) server.Start(lines, down);

        var playing = true;
        var late = 0;
        var sent = new long[Threads];
        var samples = Math.Min(200, count);
        for (var i = 0; i < samples; i++) people[i * (count / samples)].Sample();
        for (var t = 0; t < Threads; t++)
        {
            var mine = t;
            new Thread(() =>
            {
                var slices = 1000 / up;
                var slice = 0;
                var due = Stopwatch.GetTimestamp();
                while (playing)
                {
                    for (var i = mine + Threads * slice; i < count; i += Threads * slices) { people[i].Tick(); sent[mine]++; }
                    slice = (slice + 1) % slices;
                    due += Stopwatch.Frequency / (up * slices);
                    var left = (due - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency;
                    if (left > 0) Thread.Sleep((int)left);
                    else if (left < -100) { late++; due = Stopwatch.GetTimestamp(); }
                }
            }) { IsBackground = true }.Start();
        }
        Console.WriteLine($"ready {count} players {servers.Count} servers {networks} networks");

        while (Console.ReadLine()?.Split(' ') is { } words)
        {
            if (words[0] == "stats")
            {
                long ups = 0;
                for (var t = 0; t < Threads; t++) ups += Interlocked.Exchange(ref sent[t], 0);
                long downs = servers.Sum(s => Interlocked.Exchange(ref s.Sent, 0)), heard = people.Sum(p => Interlocked.Exchange(ref p.Got, 0)), got = servers.Sum(s => Interlocked.Exchange(ref s.Got, 0));
                Console.WriteLine($"up {ups} arrived {100.0 * got / Math.Max(1, ups):F1}%, down {downs} arrived {100.0 * heard / Math.Max(1, downs):F1}%, silent {people.Count(p => Environment.TickCount64 - p.Heard > 1500)}, late {late}, "
                    + $"agents: {servers.Sum(s => Interlocked.Exchange(ref s.Copies, 0))} copies, {servers.Sum(s => Interlocked.Exchange(ref s.Whole, 0))} whole, {servers.Sum(s => Interlocked.Exchange(ref s.Out, 0)) / 1048576.0:F1} MB; "
                    + $"up: {Clock.Spread([.. servers.SelectMany(s => Clock.Take(s.Delays))])}; down: {Clock.Spread(Clock.Take(Person.Delays))}");
                late = 0;
            }
            if (words[0] == "move")
            {
                List<(Person Who, GameServer From, long At)> moving = [];
                foreach (var person in people.GroupBy(p => p.Home).Select(g => g.First()).Take(int.Parse(words[1])))
                {
                    var from = servers.First(s => s.On.ContainsKey(person.Id));
                    var to = from.Index + networks < servers.Count ? from.Index + networks : from.Index % networks;
                    person.Moved = 0;
                    moving.Add((person, from, Clock.Us));
                    from.Typed.Enqueue((person.Id, $"server s{to}"));
                }
                var end = Clock.Us + 8_000_000;
                while (Clock.Us < end && moving.Any(m => m.Who.Moved == 0)) Thread.Sleep(5);
                Console.WriteLine($"{moving.Count} moves at once, {moving.Count(m => m.Who.Moved == 0)} failed: {Clock.Spread([.. moving.Where(m => m.Who.Moved != 0).Select(m => (m.Who.Moved - m.At) / 1000.0)])}");
            }
            if (words[0] == "quit") break;
        }
        playing = false;
    }
}

internal sealed class Person
{
    public static readonly ConcurrentQueue<double> Delays = new();

    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
    private readonly SocketAddress _proxy;
    private readonly byte[] _out = new byte[40], _in = new byte[2048];
    private uint _sequence = 1;
    private bool _sampled;

    public long Got, Heard = Environment.TickCount64, Moved;

    public Person(int id, IPEndPoint from, int port, int home)
    {
        (Id, Home) = (id, home);
        _socket.Bind(from);
        _proxy = new IPEndPoint(IPAddress.Loopback, port).Serialize();
        Address = _socket.LocalEndPoint!.ToString()!;
    }

    public int Id { get; }
    public int Home { get; }
    public string Address { get; }

    /// <summary>Reads at once from now on, to measure how long packets take.</summary>
    public void Sample()
    {
        _sampled = true;
        _ = Task.Run(async () =>
        {
            var from = new SocketAddress(AddressFamily.InterNetwork);
            while (true)
            {
                int size;
                try { size = await _socket.ReceiveFromAsync(_in, SocketFlags.None, from); }
                catch (SocketException) { continue; }
                Got++;
                Heard = Environment.TickCount64;
                if (size >= 24 && _in[4] == (byte)'e' && Delays.Count < 100000) Delays.Enqueue((Clock.Us - BinaryPrimitives.ReadInt64LittleEndian(_in.AsSpan(16))) / 1000.0);
            }
        });
    }

    public void Tick()
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_out, _sequence++);
        BinaryPrimitives.WriteInt16LittleEndian(_out.AsSpan(4), (short)Id);
        _out[6] = 7;
        BinaryPrimitives.WriteInt64LittleEndian(_out.AsSpan(16), Clock.Us);
        try { _socket.SendTo(_out, SocketFlags.None, _proxy); }
        catch (SocketException) { }
        if (_sampled) return;
        try
        {
            while (_socket.Available > 0) { _socket.Receive(_in); Got++; Heard = Environment.TickCount64; }
        }
        catch (SocketException) { }
    }
}

/// <summary>A game server with its agent, which speaks the link as the real ones do.</summary>
internal sealed class GameServer(int index, int port, int slots)
{
    private const int CopySize = 134 * 1024;
    private static readonly ByteString Player = ByteString.CopyFrom(new byte[CopySize]);
    private static readonly string[] Line = (Environment.GetEnvironmentVariable("PLULOCITY_PROXY") ?? ".").Split('.');

    private static readonly ByteString Piece = ByteString.CopyFrom(new byte[64]);

    public static int Changed;

    private readonly ConcurrentDictionary<int, SocketAddress> _where = new();
    private readonly ConcurrentDictionary<int, ulong> _copies = new();
    private readonly Lock _lock = new();
    private readonly List<Envelope> _events = [];
    private readonly uint _start = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private ulong _count;

    public readonly ConcurrentDictionary<int, Person> On = new();
    public readonly ConcurrentQueue<(int Id, string Text)> Typed = new();
    public readonly ConcurrentQueue<double> Delays = new();
    public long Sent, Got, Out, Copies, Whole;

    public int Index => index;
    public int Port => port;

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void Start(int lines, int down)
    {
        foreach (var person in On.Values) Joined(person, "");
        var game = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 };
        game.Bind(new IPEndPoint(IPAddress.Loopback, port));
        new Thread(() => Listen(game)) { IsBackground = true }.Start();
        new Thread(() => Talk(game, down)) { IsBackground = true }.Start();
        var door = new TcpListener(IPAddress.Loopback, port + 1);
        door.Start(128);
        _ = Task.Run(async () => { while (true) _ = ServeAsync(await door.AcceptTcpClientAsync()); });
        _ = Task.Run(async () =>
        {
            var due = 0.0;
            long number = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            while (await timer.WaitForNextTickAsync())
                for (due += lines / 20.0; due >= 1; due--)
                    Tell("log", new LogLine { Line = ByteString.CopyFromUtf8($"  5:01 D;735575;3;axis;Somebody;735576;4;allies;Somebody else;mp40_mp;40;MOD_RIFLE_BULLET;torso_upper~{Clock.Us}~{++number}") });
        });
    }

    private void Tell(string type, IMessage body)
    {
        lock (_lock)
        {
            _events.Add(new() { Kind = Kind.Event, Start = _start, Sequence = ++_count, Type = type, Body = body.ToByteString(), At = Now });
            if (_events.Count > 10000) _events.RemoveRange(0, 5000);
        }
    }

    private ulong Visit(Person person) => (ulong)_start << 20 | (uint)person.Id;
    private void Joined(Person person, string from) => Tell("player.joined", new PlayerJoined { Connection = Visit(person), Id = $"{1000 + person.Id}", Name = $"P{person.Id}", Address = person.Address, From = from, How = from == "" ? Arrival.Ordinary : Arrival.Moved });

    private void Listen(Socket game)
    {
        var from = new SocketAddress(AddressFamily.InterNetwork);
        var packet = new byte[65536];
        while (true)
        {
            int size;
            try { size = game.ReceiveFrom(packet, SocketFlags.None, from); }
            catch (SocketException) { continue; }
            if (size > 8 && BinaryPrimitives.ReadUInt32LittleEndian(packet) == uint.MaxValue)
            {
                var info = $@"\build\1154\sv_hostname\S{index}\hostname\S{index}\mapname\mp_castle\sv_maxclients\{slots}\g_gametype\dm\gametype\dm\protocol\101";
                var text = Encoding.ASCII.GetString(packet, 4, size - 4).StartsWith("getinfo") ? $"infoResponse\n{info}\\clients\\{On.Count}" : $"statusResponse\n{info}\n";
                game.SendTo((byte[])[255, 255, 255, 255, .. Encoding.ASCII.GetBytes(text)], SocketFlags.None, from);
                continue;
            }
            Got++;
            int id = BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(4));
            if (Got % 64 == 0) Delays.Enqueue((Clock.Us - BinaryPrimitives.ReadInt64LittleEndian(packet.AsSpan(16))) / 1000.0);
            if (!On.ContainsKey(id) || _where.TryGetValue(id, out var old) && old.Equals(from)) continue;
            var copy = new SocketAddress(AddressFamily.InterNetwork);
            from.Buffer.CopyTo(copy.Buffer);
            _where[id] = copy;
        }
    }

    private void Talk(Socket game, int down)
    {
        var answer = new byte[300];
        answer[4] = (byte)'e';
        BinaryPrimitives.WriteUInt32LittleEndian(answer, 5);
        Thread.Sleep(index * 7 % (1000 / down));
        var due = Stopwatch.GetTimestamp();
        while (true)
        {
            foreach (var (id, to) in _where)
            {
                if (!On.ContainsKey(id)) { _where.TryRemove(id, out _); continue; }
                BinaryPrimitives.WriteInt64LittleEndian(answer.AsSpan(16), Clock.Us);
                try { game.SendTo(answer, SocketFlags.None, to); Sent++; }
                catch (SocketException) { }
            }
            due += Stopwatch.Frequency / down;
            var left = (due - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency;
            if (left > 0) Thread.Sleep((int)left);
        }
    }

    private async Task ServeAsync(TcpClient tcp)
    {
        using var stop = new CancellationTokenSource();
        try
        {
            using var owned = tcp;
            using var lane = await Lane.BeginAsync(tcp, Line[0]);
            ulong at;
            lock (_lock) at = _count;
            await lane.SendAsync(new Envelope { Kind = Kind.Hello, Start = _start, Body = new Hello { Version = 1, Secret = Line[1], Software = "dev", Game = "t4mp", Platform = "5417", Clock = Now, Now = { new Position { Start = _start, Sequence = at } } }.ToByteString() });
            var hello = Hello.Parser.ParseFrom((await lane.ReadAsync()).Body);
            if (hello.Lane == Plulocity.Contract.Lane.Admin) _ = WriteAsync(lane, hello.From is [var place, ..] && place.Start == _start ? place.Sequence : 0, stop.Token);
            while (true)
            {
                var message = await lane.ReadAsync();
                if (message.Kind == Kind.Alive && message.Request != 0) await lane.SendAsync(new Envelope { Kind = Kind.Alive, Request = message.Request, Body = new Alive { FrameAge = 5, Clock = Now }.ToByteString() });
                if (message.Kind == Kind.Command) await AnswerAsync(lane, message);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or System.Security.Authentication.AuthenticationException) { }
        finally { await stop.CancelAsync(); }
    }

    private async Task AnswerAsync(Lane lane, Envelope message)
    {
        var ask = Ask.Parser.ParseFrom(message.Body);
        var result = new Result();
        void Refuse(string why, Cause cause) => (result.Outcome, result.Reason, result.Cause) = (Outcome.Failed, why, cause);
        switch (message.Type)
        {
            case "agent.copy":
                var id = int.Parse(ask.Argument);
                if (!On.TryGetValue(id, out _)) { Refuse("no such client", Cause.NotHere); break; }
                var number = _copies.AddOrUpdate(id, 1UL, (_, last) => last + 1);
                var copy = new Copy { Number = number };
                if (ask.Base == number - 1 && ask.Base != 0)
                    // Scattered, as what changes about a player is.
                    for (var i = 0; i < Math.Max(1, Changed / 64); i++) copy.Changes.Add(new Change { At = (uint)(8 + i * 97 * 13 % (CopySize - 80)), Bytes = Piece });
                else
                {
                    var whole = Player.ToByteArray();
                    BinaryPrimitives.WriteInt32LittleEndian(whole, id);
                    copy.Whole = UnsafeByteOperations.UnsafeWrap(whole);
                    Interlocked.Increment(ref Whole);
                }
                Interlocked.Increment(ref Copies);
                result.Output = copy.ToByteString();
                break;
            case "agent.import":
                var who = People[BinaryPrimitives.ReadInt32LittleEndian(ask.Payload.Span)];
                if (On.Count >= slots) { Refuse("server is full", Cause.ServerFull); break; }
                On[who.Id] = who;
                _copies.TryRemove(who.Id, out _);
                Joined(who, ask.From);
                who.Moved = Clock.Us;
                result.Reason = "mp_castle dm";
                break;
            case "agent.release":
                if (On.TryRemove(int.Parse(ask.Argument), out var gone)) Tell("player.left", new PlayerLeft { Connection = Visit(gone), Id = $"{1000 + gone.Id}", Why = Reason.LeftForAnother });
                else Refuse("no such client", Cause.NotHere);
                break;
        }
        Interlocked.Add(ref Out, result.Output.Length);
        await lane.SendAsync(new Envelope { Kind = Kind.Result, Request = message.Request, Body = result.ToByteString() });
    }

    private static readonly ConcurrentDictionary<int, Person> People = new();

    private async Task WriteAsync(Lane lane, ulong sent, CancellationToken ct)
    {
        long stated = 0, alive = 0;
        var on = -1;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                List<Envelope> news;
                ulong count;
                lock (_lock) { news = _events.Count == 0 ? [] : _events[(int)Math.Clamp((long)sent - (long)_events[0].Sequence + 1, 0, _events.Count)..]; count = _count; }
                if (news.Count > 0) sent = news[^1].Sequence;
                while (Typed.TryDequeue(out var typed)) news.Add(new() { Kind = Kind.Event, Type = "proxy.typed", Start = _start, Body = new Typed { Client = typed.Id, Text = ByteString.CopyFromUtf8(typed.Text) }.ToByteString() });
                if (On.Count != on || Environment.TickCount64 - stated > 2000)
                {
                    (on, stated) = (On.Count, Environment.TickCount64);
                    var state = new State { Map = "mp_castle", Mode = "dm", Slots = (uint)slots, Hostname = $"S{index}", Match = 1, FreeSlots = (uint)(slots - On.Count) };
                    foreach (var p in On.Values) { People[p.Id] = p; state.Players.Add(new Plulocity.Contract.Person { Connection = Visit(p), Id = $"{1000 + p.Id}", Name = $"P{p.Id}", Ping = 50, Address = p.Address, Client = p.Id }); }
                    news.Add(new() { Kind = Kind.State, Start = _start, Sequence = count, Body = state.ToByteString() });
                }
                if (Environment.TickCount64 - alive > 250)
                {
                    alive = Environment.TickCount64;
                    news.Add(new() { Kind = Kind.Alive, Body = new Alive { FrameAge = 5, Clock = Now }.ToByteString() });
                }
                if (news.Count == 0) continue;
                Interlocked.Add(ref Out, news.Sum(m => m.CalculateSize()));
                await lane.SendAsync(news);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
    }
}

/// <summary>Counts what arrives, and how late.</summary>
internal static class Tool
{
    private static long _lines, _bytes, _gaps, _states, _refused;
    private static readonly ConcurrentQueue<double> Delays = new();

    public static void Run(string[] links)
    {
        var last = new ConcurrentDictionary<(int, string), (uint Start, ulong Number)>();
        var here = new CancellationTokenSource();
        for (var i = 0; i < links.Length; i++) { var n = i; _ = Task.Run(() => WatchAsync(n, links[n], last, () => here.Token)); }
        Console.WriteLine("ready");
        while (Console.ReadLine() is { } line)
        {
            if (line == "stats") Console.WriteLine($"lines {Interlocked.Exchange(ref _lines, 0)}, missing {Interlocked.Exchange(ref _gaps, 0)}, states {Interlocked.Exchange(ref _states, 0)}, {Interlocked.Exchange(ref _bytes, 0) / 1048576.0:F1} MB, refused {_refused}, delay: {Clock.Spread(Clock.Take(Delays))}");
            if (line == "away") here.Cancel();
            if (line == "back") here = new();
            if (line == "quit") return;
        }
    }

    private static async Task WatchAsync(int n, string link, ConcurrentDictionary<(int, string), (uint Start, ulong Number)> last, Func<CancellationToken> here)
    {
        var address = new Uri(link);
        var parts = address.AbsolutePath.Trim('/').Split('.');
        while (true)
        {
            var away = here();
            if (away.IsCancellationRequested) { await Task.Delay(20, CancellationToken.None); continue; }
            try
            {
                using var tcp = new TcpClient { ReceiveBufferSize = 1 << 20 };
                await tcp.ConnectAsync(address.Host, address.Port, away);
                using var lane = await Lane.BeginAsync(tcp, parts[0]);
                using var _ = away.Register(tcp.Dispose);
                var hello = new Hello { Version = 1, Secret = parts[1], Software = "scale" };
                foreach (var ((network, server), (start, number)) in last) if (network == n) hello.From.Add(new Position { Server = server, Start = start, Sequence = number });
                await lane.SendAsync(new Envelope { Kind = Kind.Hello, Body = hello.ToByteString() });
                while (true)
                {
                    var m = await lane.ReadAsync();
                    Interlocked.Add(ref _bytes, m.CalculateSize());
                    if (m.Kind == Kind.Alive && m.Request != 0) await lane.SendAsync(new Envelope { Kind = Kind.Alive, Request = m.Request });
                    if (m.Kind == Kind.State) Interlocked.Increment(ref _states);
                    if (m.Kind != Kind.Event || m.Server == "") continue;
                    if (last.TryGetValue((n, m.Server), out var before) && before.Start == m.Start && m.Sequence != before.Number + 1) Interlocked.Add(ref _gaps, (long)(m.Sequence - before.Number) - 1);
                    last[(n, m.Server)] = (m.Start, m.Sequence);
                    if (m.Type != "log") continue;
                    var words = LogLine.Parser.ParseFrom(m.Body).Line.ToStringUtf8().Split('~');
                    Interlocked.Increment(ref _lines);
                    Delays.Enqueue((Clock.Us - long.Parse(words[1])) / 1000.0);
                }
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { if (!away.IsCancellationRequested) Interlocked.Increment(ref _refused); await Task.Delay(300, CancellationToken.None); }
        }
    }
}
