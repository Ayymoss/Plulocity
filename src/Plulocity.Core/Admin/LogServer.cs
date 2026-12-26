using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Admin;

/// <summary>
/// Hands tools that watch the servers themselves each server's own game log, so that they need no access to its files:
/// <c>GET /log/{base64 of the server's name}/{key}</c>, as IW4MAdmin's log servers do. The same address and password as the admin view.
/// </summary>
internal sealed partial class LogServer(NetworkConfig config, ServerRegistry servers, ViewDetails details, ILogger<LogServer> log) : BackgroundService
{
    private const int LongestRequest = 8 * 1024, MostAtOnce = 32;
    private const string FromTheEnd = "next";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10), Penalty = TimeSpan.FromSeconds(1);

    // What the games write.
    private static readonly Encoding GameText = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    private readonly SemaphoreSlim _places = new(MostAtOnce);

    internal sealed record Part(bool Success, int Length, string Data, string NextKey);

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
        try
        {
            using var _ = client;
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            patience.CancelAfter(Patience);
            var stream = client.GetStream();
            var (status, body) = await AnswerAsync(await ReadAsync(stream, patience.Token), expected, ((IPEndPoint)client.Client.RemoteEndPoint!).Address, patience.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nWWW-Authenticate: Basic realm=\"Plulocity\"\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), patience.Token);
            await stream.WriteAsync(body, patience.Token);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException) { }
        finally { _places.Release(); }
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

    private async Task<(string Status, byte[] Body)> AnswerAsync(string[] request, byte[] expected, IPAddress from, CancellationToken ct)
    {
        if (request is not [var first, .. var headers] || first.Split(' ') is not ["GET", var path, _]) return ("400 Bad Request", []);
        if (!CryptographicOperations.FixedTimeEquals(ReadPassword(headers), expected))
        {
            LogRefused(from);
            await Task.Delay(Penalty, ct);
            return ("401 Unauthorized", []);
        }
        if (path.Split('/') is not ["", "log", var name, var key] || ReadBase64(name) is not { } bytes) return ("404 Not Found", []);
        // One that is not in the network may join it later, so asking goes on.
        var part = servers.TryGet(Encoding.UTF8.GetString(bytes).TrimStart('/'), out var server) ? await ReadLogAsync(server, key, ct) : new(false, 0, "", FromTheEnd);
        return ("200 OK", JsonSerializer.SerializeToUtf8Bytes(part, Json.Default.Part));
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

    /// <summary>As in <c>Authorization: Basic</c>, whatever the user is called.</summary>
    private static byte[] ReadPassword(string[] headers)
    {
        const string Name = "Authorization:", Basic = "Basic ";
        var given = headers.FirstOrDefault(h => h.StartsWith(Name, StringComparison.OrdinalIgnoreCase))?[Name.Length..].Trim() ?? "";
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
    [JsonSerializable(typeof(Part))]
    private sealed partial class Json : JsonSerializerContext;

    [LoggerMessage(LogLevel.Error, "tools cannot get the servers' logs, because {Address} cannot be used for TCP: {Error}")]
    private partial void LogCannotListen(IPEndPoint address, SocketError error);
    [LoggerMessage(LogLevel.Warning, "a request for a server's log with a wrong password from {Address}")]
    private partial void LogRefused(IPAddress address);
}
