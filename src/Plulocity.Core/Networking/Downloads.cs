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
    private const int Most = 32, MostPerAddress = 4;

    // Half of them are for players whom the proxy has moved, as anyone could take up the others.
    private const int MostForStrangers = Most / 2;

    private const int LongestRequest = 2048, Piece = 64 * 1024;
    private static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(5), Silence = TimeSpan.FromSeconds(30), Longest = TimeSpan.FromHours(1);
    private static readonly TimeSpan LookInterval = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<IPAddress, int> _open = [];
    private bool _failed;

    private bool AreNeeded => servers.All.Any(s => s.HasFiles);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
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
                catch (SocketException) { } // gone before it was let in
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
        IPAddress? counted = null;
        try
        {
            var from = ((IPEndPoint)player.RemoteEndPoint!).Address;
            var theirs = turnedBack.ForDownload(from);
            if (!TryCount(from, theirs is null ? MostForStrangers : Most)) return;
            counted = from;
            var server = theirs ?? (servers.Default.IsOnline ? servers.Default : servers.Entry);
            if (!server.HasFiles) return;

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(RequestLimit);
            if (await ReadPathAsync(player, limit.Token) is not { } path) return;
            using var upstream = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            limit.CancelAfter(RequestLimit);
            await upstream.ConnectAsync(server.EndPoint, limit.Token);
            await SendAsync(upstream, Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {server.EndPoint}\r\nConnection: close\r\n\r\n"), limit.Token);
            var started = Environment.TickCount64;
            var (passed, isWhole) = await PassOnAsync(upstream, player, limit);
            // Without what may follow, a hash of the server's password.
            if (theirs is not null) LogPassedOn(from, path.Split('?')[0], server, passed, (Environment.TickCount64 - started) / 1000.0, isWhole ? "" : ", and broke off");
        }
        // Whichever side has gone, there is nothing left to do.
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { LogFaulted(e); }
        finally { if (counted is not null) Uncount(counted); }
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

    private static async Task<(long Passed, bool IsWhole)> PassOnAsync(Socket upstream, Socket player, CancellationTokenSource limit)
    {
        var (started, passed) = (Environment.TickCount64, 0L);
        var buffer = new byte[Piece];
        try
        {
            while (Environment.TickCount64 - started < Longest.TotalMilliseconds)
            {
                limit.CancelAfter(Silence);
                var read = await upstream.ReceiveAsync(buffer.AsMemory(), limit.Token);
                if (read == 0) return (passed, true);
                limit.CancelAfter(Silence);
                await SendAsync(player, buffer.AsMemory(0, read), limit.Token);
                passed += read;
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { }
        return (passed, false);
    }

    private static async Task SendAsync(Socket to, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        while (data.Length > 0) data = data[await to.SendAsync(data, ct)..];
    }

    private bool TryCount(IPAddress from, int most)
    {
        lock (_lock)
        {
            var own = _open.GetValueOrDefault(from);
            if (own >= MostPerAddress || _open.Values.Sum() >= most) return false;
            _open[from] = own + 1;
            return true;
        }
    }

    private void Uncount(IPAddress from)
    {
        lock (_lock) if (--_open[from] == 0) _open.Remove(from);
    }

    [LoggerMessage(LogLevel.Information, "players can download custom maps and mods at {Address}, TCP")]
    private partial void LogListening(IPEndPoint address);
    [LoggerMessage(LogLevel.Warning, "players cannot download custom maps and mods, as {Address} TCP cannot be listened at: {Error}")]
    private partial void LogCannotListen(IPEndPoint address, SocketError error);
    [LoggerMessage(LogLevel.Information, "{Address} was sent {Path} of {Server}, {Bytes} bytes in {Seconds:0.0} s{End}")]
    private partial void LogPassedOn(IPAddress address, string path, GameServer server, long bytes, double seconds, string end);
    [LoggerMessage(LogLevel.Error, "a download failed")]
    private partial void LogFaulted(Exception exception);
}
