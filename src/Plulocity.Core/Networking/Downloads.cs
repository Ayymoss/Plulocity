using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networking;

/// <summary>
/// Passes on the files that players' games get from the server they join: a custom map, or a mod. They ask by HTTP at the
/// port they play on. Only listens while a server has something to download.
/// </summary>
/// <remarks>
/// Nothing that anyone sends here reaches a server, except for the path of a file, in a request of the proxy's own. Each
/// connection is for one. What is read from the server waits for the player, so a slow one takes up little here.
/// </remarks>
internal sealed partial class Downloads(IGame game, NetworkConfig config, ServerRegistry servers, TurnedBack turnedBack, ILogger<Downloads> log) : BackgroundService
{
    // A game gets one file after another. The server holds each in memory until it is sent, so there cannot be many.
    // Players whom the proxy has moved have places of their own, as anyone can take up the others.
    private const int MostMoved = 16, MostStrangers = 16, MostPerAddress = 4, MostWaiting = 64;

    private const int LongestRequest = 2048, Piece = 64 * 1024;
    private static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(5), Silence = TimeSpan.FromSeconds(30);

    // Someone slower than this, in bytes for each second, is only there to take up a place. There is no other limit to how
    // long it takes.
    private const int Slowest = 32 * 1024;
    private static readonly TimeSpan MayBeSlow = TimeSpan.FromSeconds(30);

    // A game gives up on the first refusal, so whoever finds no place waits a little for one.
    private static readonly TimeSpan PlaceWait = TimeSpan.FromSeconds(3), LookInterval = TimeSpan.FromSeconds(1);

    // The only server with files may just be restarting.
    private static readonly TimeSpan StillNeeded = TimeSpan.FromSeconds(30);

    /// <summary>One download.</summary>
    private sealed class Place(IPAddress from, bool isMoved, CancellationTokenSource ending)
    {
        public IPAddress From => from;
        public bool IsMoved => isMoved;
        public long Since { get; } = Environment.TickCount64;
        public long Passed { get; set; }
        public double Rate => Passed / Math.Max(1.0, (Environment.TickCount64 - Since) / 1000.0);
        public TimeSpan Age => TimeSpan.FromMilliseconds(Environment.TickCount64 - Since);
        public void End() => _ = ending.CancelAsync(); // elsewhere, as this is called with a lock held
    }

    private readonly Lock _lock = new();
    private readonly List<Place> _places = [];
    private readonly AddressLimit _requests = new(perSecond: 5);
    private long _needed = long.MinValue / 2, _refused = long.MinValue / 2;
    private int _waiting;
    private bool _failed;

    private bool AreNeeded
    {
        get
        {
            if (servers.All.Any(s => s.HasFiles)) _needed = Environment.TickCount64;
            return Environment.TickCount64 - _needed < StillNeeded.TotalMilliseconds;
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Steady.KeepAsync(log, RunAsync, stoppingToken);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        if (game.Downloads is null) return;
        using var timer = new PeriodicTimer(LookInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            if (AreNeeded) await ListenAsync(stoppingToken);
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        using var listener = new TcpListener(config.Listen);
        try { listener.Start(); }
        catch (SocketException e)
        {
            // Players who have the files can do without it.
            if (!_failed) LogCannotListen(config.Listen, e.SocketErrorCode);
            _failed = true;
            return;
        }
        _failed = false;
        LogListening(config.Listen);
        var next = listener.AcceptSocketAsync(ct).AsTask();
        while (AreNeeded)
        {
            if (await Task.WhenAny(next, Task.Delay(LookInterval, ct)) == next)
            {
                try { _ = ServeAsync(await next, ct); }
                catch (SocketException) { await Task.Delay(100, ct); } // gone before it was let in, or there are no more to be had
                next = listener.AcceptSocketAsync(ct).AsTask();
            }
            ct.ThrowIfCancellationRequested();
        }
        listener.Stop();
        try { (await next).Dispose(); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException) { }
    }

    private async Task ServeAsync(Socket player, CancellationToken ct)
    {
        using var _ = player;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Place? place = null;
        try
        {
            var from = ((IPEndPoint)player.RemoteEndPoint!).Address;
            // Their tries may be over, or others have used them up. The server where everyone starts has nothing for them then.
            var usual = servers.Default.IsOnline ? servers.Default : servers.Entry;
            var theirs = turnedBack.ForDownload(from, alsoAfterTries: !usual.HasFiles);
            place = await TakeAsync(from, theirs is not null, limit, ct);
            if (place is null) return;
            var server = theirs ?? usual;
            if (!server.HasFiles) return;

            limit.CancelAfter(RequestLimit);
            if (await ReadPathAsync(player, limit.Token) is not { } path) return;
            using var upstream = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            limit.CancelAfter(RequestLimit);
            await upstream.ConnectAsync(server.EndPoint, limit.Token);
            await SendAsync(upstream, Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {server.EndPoint}\r\nConnection: close\r\n\r\n"), limit.Token);
            var started = Environment.TickCount64;
            var (passed, isWhole) = await PassOnAsync(upstream, player, place, theirs is null ? null : from, limit);
            // Without what may follow, a hash of the server's password.
            if (theirs is not null) LogPassedOn(from, path.Split('?')[0], server, passed, (Environment.TickCount64 - started) / 1000.0, isWhole ? "" : ", and broke off");
        }
        // Whichever side has gone, there is nothing left to do.
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { LogFaulted(e); }
        finally { if (place is not null) lock (_lock) _places.Remove(place); }
    }

    /// <summary>The path of the file they ask for. Null if it is anything else.</summary>
    private async Task<string?> ReadPathAsync(Socket player, CancellationToken ct)
    {
        var request = new byte[LongestRequest];
        for (var length = 0; length < request.Length;)
        {
            var read = await player.ReceiveAsync(request.AsMemory(length), ct);
            if (read == 0) return null;
            length += read;
            if (request.AsSpan(0, length).IndexOf("\r\n\r\n"u8) < 0) continue;
            var line = Encoding.Latin1.GetString(request.AsSpan(0, request.AsSpan().IndexOf("\r\n"u8)));
            return line.Split(' ') is ["GET", var path, "HTTP/1.1" or "HTTP/1.0"] && game.Downloads!.IsMatch(path) ? path : null;
        }
        return null;
    }

    private async Task<(long Passed, bool IsWhole)> PassOnAsync(Socket upstream, Socket player, Place place, IPAddress? moved, CancellationTokenSource limit)
    {
        var (buffer, told) = (new byte[Piece], 0L);
        try
        {
            while (place.Age < MayBeSlow || place.Rate > Slowest)
            {
                limit.CancelAfter(Silence);
                var read = await upstream.ReceiveAsync(buffer.AsMemory(), limit.Token);
                if (read == 0) return (place.Passed, true);
                limit.CancelAfter(Silence);
                await SendAsync(player, buffer.AsMemory(0, read), limit.Token);
                place.Passed += read;
                if (moved is null || Environment.TickCount64 - told < 1000) continue;
                told = Environment.TickCount64;
                turnedBack.StillDownloads(moved);
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { }
        return (place.Passed, false);
    }

    private static async Task SendAsync(Socket to, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        while (data.Length > 0) data = data[await to.SendAsync(data, ct)..];
    }

    /// <summary>A place, after waiting for one if need be. Null if there is none.</summary>
    private async Task<Place?> TakeAsync(IPAddress from, bool isMoved, CancellationTokenSource ending, CancellationToken ct)
    {
        var (began, allowed) = (Environment.TickCount64, false);
        var waiting = Interlocked.Increment(ref _waiting);
        try
        {
            while (true)
            {
                var place = new Place(from, isMoved, ending);
                // Those who were moved are few, and a mod can have many small files.
                if (!allowed) allowed = isMoved || MayAsk(from);
                if (allowed && TryTake(place)) return place;
                if (!isMoved && waiting > MostWaiting || Environment.TickCount64 - began > PlaceWait.TotalMilliseconds) break;
                await Task.Delay(100, ct);
            }
        }
        finally { Interlocked.Decrement(ref _waiting); }
        LogRefusedOnce(from);
        return null;
    }

    private bool MayAsk(IPAddress from) { lock (_lock) return _requests.Allows(new IPEndPoint(from, 0).Serialize()); }

    private bool TryTake(Place place)
    {
        lock (_lock)
        {
            if (_places.Count(p => p.From.Equals(place.From)) >= MostPerAddress) return false;
            if (_places.Count(p => p.IsMoved == place.IsMoved) >= (place.IsMoved ? MostMoved : MostStrangers))
            {
                // The slowest makes room, once it has had time to show how fast it is.
                if (_places.Where(p => p.IsMoved == place.IsMoved && p.Age > RequestLimit).MinBy(p => p.Rate) is not { } slowest) return false;
                _places.Remove(slowest);
                slowest.End();
            }
            _places.Add(place);
            return true;
        }
    }

    private void LogRefusedOnce(IPAddress from)
    {
        if (Environment.TickCount64 - Interlocked.Read(ref _refused) < 60_000) return;
        Interlocked.Exchange(ref _refused, Environment.TickCount64);
        LogRefused(from);
    }

    [LoggerMessage(LogLevel.Warning, "{Address} could not download, as too many do. A web server for the files takes the load off: see sv_wwwBaseUrl")]
    private partial void LogRefused(IPAddress address);
    [LoggerMessage(LogLevel.Information, "players can download custom maps and mods at {Address}, TCP")]
    private partial void LogListening(IPEndPoint address);
    [LoggerMessage(LogLevel.Warning, "players cannot download custom maps and mods, as {Address} TCP cannot be listened at: {Error}")]
    private partial void LogCannotListen(IPEndPoint address, SocketError error);
    [LoggerMessage(LogLevel.Information, "{Address} was sent {Path} of {Server}, {Bytes} bytes in {Seconds:0.0} s{End}")]
    private partial void LogPassedOn(IPAddress address, string path, GameServer server, long bytes, double seconds, string end);
    [LoggerMessage(LogLevel.Error, "a download failed")]
    private partial void LogFaulted(Exception exception);
}
