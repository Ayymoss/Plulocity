using System.Net.Sockets;
using Microsoft.Extensions.Hosting;

namespace Plulocity.Core.Admin;

/// <summary>Line-based control port. Unauthenticated; the config only allows loopback.</summary>
internal sealed class AdminListener(ProxyConfig config, NetworkSupervisor networks, ProxyKeys keys) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var listener = new TcpListener(config.Admin);
        listener.Start();
        while (true) _ = ServeAsync(await listener.AcceptTcpClientAsync(stoppingToken), stoppingToken);
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                using var reader = new StreamReader(client.GetStream());
                await using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true };
                while (await reader.ReadLineAsync(ct) is { } line) await writer.WriteLineAsync((await ExecuteLineAsync(line, ct)).AsMemory(), ct);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { }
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
}
