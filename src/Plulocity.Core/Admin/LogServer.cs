using System.Globalization;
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
/// Hands tools that watch the servers themselves each server's own game log, so that they need no access to its files:
/// <c>GET /log/{base64 of the server's name}/{key}</c>, as IW4MAdmin's log servers do. Whoever accepts <see cref="Lines"/> gets an
/// answer that does not end, with every line as the game writes it. The same address and password as the admin view.
/// </summary>
internal sealed partial class LogServer(NetworkConfig config, ServerRegistry servers, ViewDetails details, ILogger<LogServer> log) : BackgroundService
{
    private const int LongestRequest = 8 * 1024, MostAtOnce = 32, MostFollowing = 256;
    private const string Lines = "application/x-ndjson";
    private const string FromTheEnd = "next";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10), Penalty = TimeSpan.FromSeconds(1),
        SignOfLife = TimeSpan.FromSeconds(5), NotThere = TimeSpan.FromMilliseconds(500);

    // What the games write.
    private static readonly Encoding GameText = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    private readonly SemaphoreSlim _places = new(MostAtOnce);
    private int _following;

    internal sealed record Part(bool Success, int Length, string Data, string NextKey);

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
            var (status, body, follow) = await AnswerAsync(request, expected, ((IPEndPoint)client.Client.RemoteEndPoint!).Address, patience.Token);
            if (follow is { } log)
            {
                _places.Release();
                hasPlace = false;
                client.NoDelay = true;
                await SendAllAsync(stream, log.Server, log.Key, stopping);
                return;
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nWWW-Authenticate: Basic realm=\"Plulocity\"\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), patience.Token);
            await stream.WriteAsync(body, patience.Token);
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
        var told = false;
        while (true)
        {
            if (servers.TryGet(name, out var server))
            {
                using var here = CancellationTokenSource.CreateLinkedTokenSource(ct, server.Removed);
                try
                {
                    await foreach (var part in GameLog.FollowAsync(server, key, here.Token))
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

    private async Task<(string Status, byte[] Body, (string Server, string Key)? Follow)> AnswerAsync(string[] request, byte[] expected, IPAddress from, CancellationToken ct)
    {
        if (request is not [var first, .. var headers] || first.Split(' ') is not ["GET", var path, _]) return ("400 Bad Request", [], null);
        if (!CryptographicOperations.FixedTimeEquals(ReadPassword(headers), expected))
        {
            LogRefused(from);
            await Task.Delay(Penalty, ct);
            return ("401 Unauthorized", [], null);
        }
        if (path.Split('/') is not ["", "log", var name, var key] || ReadBase64(name) is not { } bytes) return ("404 Not Found", [], null);
        var wanted = Encoding.UTF8.GetString(bytes).TrimStart('/');
        if (Header(headers, "Accept").Contains(Lines, StringComparison.OrdinalIgnoreCase))
        {
            if (Interlocked.Increment(ref _following) <= MostFollowing) return ("", [], (wanted, key == FromTheEnd ? GameLog.FromNow : Uri.UnescapeDataString(key)));
            Interlocked.Decrement(ref _following);
            return ("503 Service Unavailable", [], null);
        }
        // One that is not in the network may join it later, so asking goes on.
        var part = servers.TryGet(wanted, out var server) ? await ReadLogAsync(server, key, ct) : new(false, 0, "", FromTheEnd);
        return ("200 OK", JsonSerializer.SerializeToUtf8Bytes(part, Json.Default.Part), null);
    }

    /// <summary>Whole lines only. If there is nothing to be had, the same key is good for the next try.</summary>
    private static async Task<Part> ReadLogAsync(GameServer server, string key, CancellationToken ct)
    {
        var position = long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : -1;
        if (server.Health.IsDown || await server.Agent.SendAsync("log", ct, position.ToString(CultureInfo.InvariantCulture)) is not AgentOk read)
            return new(false, 0, "", position < 0 ? FromTheEnd : key);
        var whole = read.Payload.AsSpan().LastIndexOf((byte)'\n') + 1;
        var next = long.Parse(read.Text, CultureInfo.InvariantCulture) - (read.Payload.Length - whole);
        return new(true, whole, GameText.GetString(read.Payload, 0, whole), next.ToString(CultureInfo.InvariantCulture));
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
    [JsonSerializable(typeof(Part)), JsonSerializable(typeof(Message))]
    private sealed partial class Json : JsonSerializerContext;

    [LoggerMessage(LogLevel.Error, "tools cannot get the servers' logs, because {Address} cannot be used for TCP: {Error}")]
    private partial void LogCannotListen(IPEndPoint address, SocketError error);
    [LoggerMessage(LogLevel.Warning, "a request for a server's log with a wrong password from {Address}")]
    private partial void LogRefused(IPAddress address);
}
