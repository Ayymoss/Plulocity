using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Admin;

/// <summary>Line-based control port. The config only allows loopback, and the first line has to be the token, see <see cref="ControlToken"/>.</summary>
internal sealed partial class AdminListener(ProxyConfig config, NetworkSupervisor networks, ProxyKeys keys, ILogger<AdminListener> logger) : BackgroundService
{
    private const int MostStrangers = 16, LongestToken = 128;
    private static readonly TimeSpan TokenLimit = TimeSpan.FromSeconds(5), WriteAgain = TimeSpan.FromSeconds(5);
    // Scripts look for its first words.
    private static readonly byte[] Refusal = "not let in: the first line has to be the token, from state/control-token beside proxy.json. The proxy makes a new one at each start\n"u8.ToArray();

    private readonly LinkedList<CancellationTokenSource> _strangers = new();
    private string _token = "";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var listener = new TcpListener(config.Admin);
        listener.Start();
        // Not before, as another proxy with the same files may have the port, and its token has to stay.
        _token = await CreateTokenAsync(stoppingToken);
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stoppingToken); }
            catch (SocketException) { await Task.Delay(100, stoppingToken); continue; } // gone before it was let in, or there are no more to be had
            _ = ServeAsync(client, stoppingToken);
        }
    }

    /// <summary>Tries until it can. Networks do without the control port.</summary>
    private async Task<string> CreateTokenAsync(CancellationToken ct)
    {
        for (var isFirst = true; ; isFirst = false)
        {
            try { return ControlToken.Create(config.ControlTokenPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (isFirst) LogNoToken(config.ControlTokenPath, e.Message);
            }
            await Task.Delay(WriteAgain, ct);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                if (!await LetInAsync(client, ct)) return;
                using var reader = new StreamReader(client.GetStream());
                await using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true };
                while (await reader.ReadLineAsync(ct) is { } line) await writer.WriteLineAsync((await ExecuteLineAsync(line, ct)).AsMemory(), ct);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException) { }
    }

    private async Task<bool> LetInAsync(TcpClient client, CancellationToken stopping)
    {
        // Only so many who have not shown it yet. The oldest makes room, so that they keep nobody out.
        var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(TokenLimit);
        LinkedListNode<CancellationTokenSource> place;
        lock (_strangers)
        {
            if (_strangers.Count >= MostStrangers)
            {
                _strangers.First!.Value.CancelAfter(0);
                _strangers.RemoveFirst();
            }
            place = _strangers.AddLast(limit);
        }
        try
        {
            var stream = client.GetStream();
            var isOwner = false;
            try { isOwner = await SaysTokenAsync(stream, limit.Token); }
            catch (OperationCanceledException) { }
            if (isOwner) return true;
            await stream.WriteAsync(Refusal, stopping);
            client.Client.Shutdown(SocketShutdown.Send);
            // The answer can get lost if something they sent is still unread.
            var rest = new byte[1024];
            for (var i = 0; i < 64 && await stream.ReadAsync(rest, limit.Token) > 0; i++) { }
            return false;
        }
        finally { lock (_strangers) { if (place.List is not null) _strangers.Remove(place); limit.Dispose(); } }
    }

    /// <summary>Reads no further than the first line, as commands follow.</summary>
    private async Task<bool> SaysTokenAsync(NetworkStream stream, CancellationToken ct)
    {
        var line = new byte[LongestToken];
        for (var length = 0; length < line.Length && await stream.ReadAsync(line.AsMemory(length, 1), ct) > 0; length++)
            if (line[length] == '\n') return Lane.IsSame(Encoding.UTF8.GetString(line, 0, length).TrimEnd('\r'), _token);
        return false;
    }

    private async Task<string> ExecuteLineAsync(string line, CancellationToken ct)
    {
        if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not [var first, .. var words]) return "";
        if (words.Length == 0 && first == "networks")
            return string.Join('\n', networks.Networks.Select(n => $"{n.Id} {n.Console?.Summary ?? "is not running"}").DefaultIfEmpty("none"));
        if (first == "agents") return ChangeKey(words);
        if (networks.Networks.FirstOrDefault(n => n.Id == first) is not { } network)
            return $"commands: networks | agents [new | change] | <network> restart | <network> {NetworkConsole.Usage}";
        if (words is ["restart"]) return await networks.RestartAsync(network, ct) ?? "ok";
        return network.Console is { } console ? await console.ExecuteAsync(words, ct) : $"{network.Id} is not running";
    }

    /// <summary>The line for the game servers' settings, and how to get another without an outage.</summary>
    private string ChangeKey(string[] words)
    {
        switch (words)
        {
            case []: return $"PLULOCITY_PROXY={keys.AgentLine}";
            case ["new"]:
                keys.Prepare();
                return $"PLULOCITY_PROXY={keys.AgentLine}\nThis has the old key and the new one. Put it into every server and start them again, and paste the lines of \"<network> tools\" into your admin tools. Then use \"agents change\"";
            case ["change"]:
                try { keys.Change(); }
                catch (InvalidOperationException e) { return $"{e.Message}: use \"agents new\" first"; }
                return $"PLULOCITY_PROXY={keys.AgentLine}\nThe proxy uses the new key now. The old one can be taken out of the servers' settings whenever you like";
            default: return "commands: agents | agents new | agents change";
        }
    }

    [LoggerMessage(LogLevel.Error, "the control port takes no commands yet, as {Path} cannot be written: {Problem}. Trying again")]
    private partial void LogNoToken(string path, string problem);
}
