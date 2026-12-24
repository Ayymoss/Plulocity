using System.Globalization;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;

namespace Plulocity.Proxy.Admin;

/// <summary>Line-based control port. Unauthenticated; the config only allows loopback.</summary>
internal sealed class AdminListener(ProxyConfig config, ServerRegistry servers, Relay relay, Switcher switcher) : BackgroundService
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

    private async Task<string> ExecuteLineAsync(string line, CancellationToken ct) => line.Split(' ', StringSplitOptions.RemoveEmptyEntries) switch
    {
        ["servers"] => string.Join('\n', servers.All.Select(s => $"{s} {s.EndPoint}")),
        ["sessions"] => string.Join('\n', relay.Sessions.Select(s => s.ToString()).DefaultIfEmpty("none")),
        ["status"] => string.Join('\n', await Task.WhenAll(servers.All.Select(s => StatusAsync(s, ct)))),
        ["switch", var id, var target] when int.TryParse(id, CultureInfo.InvariantCulture, out var number) =>
            relay.Sessions.FirstOrDefault(s => s.Id == number) is not { } session ? "no such session"
            : !servers.TryGet(target, out var server) ? "no such server"
            : await switcher.SwitchAsync(session, server, ct) switch { Switched => "ok", Refused refused => refused.Reason },
        ["drain", var name] => !servers.TryGet(name, out var server) ? "no such server"
            : await switcher.EmptyAsync(server, servers.All, ct) is > 0 and var left ? $"{left} could not be moved" : "ok",
        ["resume", var name] => !servers.TryGet(name, out var server) ? "no such server" : Resume(server),
        _ => "commands: servers | sessions | status | switch <session> <server> | drain <server> | resume <server>",
    };

    private static string Resume(GameServer server)
    {
        server.IsOpen = true;
        return "ok";
    }

    private static async Task<string> StatusAsync(GameServer server, CancellationToken ct) => await server.Agent.SendAsync("status", ct) switch
    {
        AgentOk ok => $"{server}: {ok.Text}",
        AgentError error => $"{server}: {error.Reason}",
    };
}
