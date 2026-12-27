using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Admin;

/// <summary>
/// Sends the game logs to tools as they are written, so that they need no access to files: <c>GET /log/{base64 of the
/// server's name}/{key}</c> gets an answer that does not end. Without a name, it is the log of the network as one server.
/// The same address and password as the admin view.
/// </summary>
internal sealed partial class LogServer(NetworkConfig config, ServerRegistry servers, NetworkLog network, ViewDetails details, ILogger<LogServer> log) : BackgroundService
{
    private const int LongestRequest = 8 * 1024, MostAtOnce = 32, MostFollowing = 2048;
    private const string Lines = "application/x-ndjson";
    private const string FromTheEnd = "next";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10), Penalty = TimeSpan.FromSeconds(1),
        SignOfLife = TimeSpan.FromSeconds(5), NotThere = TimeSpan.FromMilliseconds(500);

    // What the games write.
    private static readonly Encoding GameText = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    private readonly SemaphoreSlim _places = new(MostAtOnce);
    private int _following;

    /// <summary>One line of an answer that does not end. There may be other types than "log" one day.</summary>
    internal sealed record Message(string Type, string NextKey, long Missed, string Data);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The view says so if the password is missing.
        if (config.AdminView is not { } address || Environment.GetEnvironmentVariable(config.PasswordVariable) is not { Length: > 0 } password) return;
        using var listener = new TcpListener(address);
        try { listener.Start(); }
        catch (SocketException e)
        {
            LogCannotListen(address, e.SocketErrorCode); // everything else works without it
            return;
        }
        details.OffersLogs = true;
        var expected = Encoding.UTF8.GetBytes(password);
        while (true)
        {
            await _places.WaitAsync(stoppingToken);
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stoppingToken); }
            catch (SocketException) { _places.Release(); continue; }
            _ = ServeAsync(client, expected, stoppingToken);
        }
    }

    /// <summary>One request for each connection, which is all this needs.</summary>
    private async Task ServeAsync(TcpClient client, byte[] expected, CancellationToken stopping)
    {
        var hasPlace = true;
        try
        {
            using var _ = client;
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            patience.CancelAfter(Patience);
            var stream = client.GetStream();
            var request = await ReadAsync(stream, patience.Token);
            var (status, follow) = await AnswerAsync(request, expected, ((IPEndPoint)client.Client.RemoteEndPoint!).Address, patience.Token);
            if (follow is { } log)
            {
                _places.Release();
                hasPlace = false;
                client.NoDelay = true;
                await SendAllAsync(stream, log.Server, log.Key, stopping);
                return;
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nWWW-Authenticate: Basic realm=\"Plulocity\"\r\nContent-Length: 0\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), patience.Token);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException) { }
        finally { if (hasPlace) _places.Release(); }
    }

    /// <summary>Goes on until they leave, also while the server is down or not in the network yet.</summary>
    private async Task SendAllAsync(NetworkStream stream, string name, string key, CancellationToken stopping)
    {
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var parts = Channel.CreateBounded<LogPart>(16);
        var following = FollowAsync(name, key, parts.Writer, gone.Token);
        try
        {
            await WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {Lines}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"));
            while (true)
            {
                LogPart part;
                using (var quiet = CancellationTokenSource.CreateLinkedTokenSource(stopping))
                {
                    quiet.CancelAfter(SignOfLife);
                    try { part = await parts.Reader.ReadAsync(quiet.Token); }
                    catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
                    {
                        await WriteAsync("\n"u8.ToArray());
                        continue;
                    }
                }
                await WriteAsync([.. JsonSerializer.SerializeToUtf8Bytes(new("log", part.Next, part.Missed, GameText.GetString(part.Text)), Json.Default.Message), (byte)'\n']);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _following);
            await gone.CancelAsync();
            await following.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task WriteAsync(byte[] bytes)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            patience.CancelAfter(Patience);
            await stream.WriteAsync(bytes, patience.Token);
        }
    }

    private async Task FollowAsync(string name, string key, ChannelWriter<LogPart> to, CancellationToken ct)
    {
        if (name.Length == 0)
        {
            await foreach (var part in network.FollowAsync(key, ct)) await to.WriteAsync(part, ct);
            return;
        }
        var told = false;
        while (true)
        {
            if (servers.TryGet(name, out var server))
            {
                using var here = CancellationTokenSource.CreateLinkedTokenSource(ct, server.Removed);
                try
                {
                    await foreach (var part in GameLog.FollowAsync(server, key, log, here.Token))
                    {
                        key = part.Next;
                        if (told && part.Text.Length == 0 && part.Missed == 0) continue;
                        await to.WriteAsync(part, here.Token);
                        told = true;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
            await Task.Delay(NotThere, ct);
        }
    }

    /// <summary>The request's lines up to the empty one, or none if it is too long or cut short.</summary>
    private static async Task<string[]> ReadAsync(NetworkStream stream, CancellationToken ct)
    {
        var (buffer, length) = (new byte[LongestRequest], 0);
        while (length < buffer.Length && await stream.ReadAsync(buffer.AsMemory(length), ct) is > 0 and var read)
        {
            length += read;
            if (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) is >= 0 and var end) return Encoding.UTF8.GetString(buffer, 0, end).Split("\r\n");
        }
        return [];
    }

    private async Task<(string Status, (string Server, string Key)? Follow)> AnswerAsync(string[] request, byte[] expected, IPAddress from, CancellationToken ct)
    {
        if (request is not [var first, .. var headers] || first.Split(' ') is not ["GET", var path, _]) return ("400 Bad Request", null);
        if (!CryptographicOperations.FixedTimeEquals(ReadPassword(headers), expected))
        {
            LogRefused(from);
            await Task.Delay(Penalty, ct);
            return ("401 Unauthorized", null);
        }
        if (path.Split('/') is not ["", "log", var name, var key] || ReadBase64(name) is not { } bytes) return ("404 Not Found", null);
        if (Interlocked.Increment(ref _following) <= MostFollowing)
            return ("", (Encoding.UTF8.GetString(bytes).TrimStart('/'), key == FromTheEnd ? GameLog.FromNow : Uri.UnescapeDataString(key)));
        Interlocked.Decrement(ref _following);
        return ("503 Service Unavailable", null);
    }

    private static string Header(string[] headers, string name) =>
        headers.FirstOrDefault(h => h.StartsWith(name + ':', StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..].Trim() ?? "";

    /// <summary>As in <c>Authorization: Basic</c>, whatever the user is called.</summary>
    private static byte[] ReadPassword(string[] headers)
    {
        const string Basic = "Basic ";
        var given = Header(headers, "Authorization");
        if (!given.StartsWith(Basic, StringComparison.OrdinalIgnoreCase) || ReadBase64(given[Basic.Length..].Trim()) is not { } login) return [];
        return login.AsSpan().IndexOf((byte)':') is >= 0 and var colon ? login[(colon + 1)..] : [];
    }

    /// <summary>Either the usual or the one for addresses, with or without padding.</summary>
    private static byte[]? ReadBase64(string text)
    {
        text = Uri.UnescapeDataString(text).Replace('-', '+').Replace('_', '/').TrimEnd('=');
        var bytes = new byte[text.Length];
        return Convert.TryFromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '='), bytes, out var length) ? bytes[..length] : null;
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
    [JsonSerializable(typeof(Message))]
    private sealed partial class Json : JsonSerializerContext;

    [LoggerMessage(LogLevel.Error, "tools cannot get the servers' logs, because {Address} cannot be used for TCP: {Error}")]
    private partial void LogCannotListen(IPEndPoint address, SocketError error);
    [LoggerMessage(LogLevel.Warning, "a request for a server's log with a wrong password from {Address}")]
    private partial void LogRefused(IPAddress address);
}
