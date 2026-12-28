using System.Globalization;

namespace Plulocity.Core.Admin;

/// <summary>What the control port can do with one network.</summary>
internal sealed class NetworkConsole(NetworkConfig config, ServerRegistry servers, Relay relay, Roster roster, Switcher switcher, ProxyKeys keys)
{
    public const string Usage = "tools | servers | sessions | status | switch <session> <server> | drain <server> | resume <server>";

    public string Summary => $"{config.Game} on {config.Listen}, {servers.All.Count(s => s is { IsOnline: true, Occupants: not null })} of {servers.All.Count} servers up, {roster.Players.Count} players";

    public async Task<string> ExecuteAsync(string[] words, CancellationToken ct) => words switch
    {
        ["tools"] => ToolServer.Lines(config, keys),
        ["servers"] => string.Join('\n', servers.All.Select(s => $"{s} {s.EndPoint}{(s.IsPlain ? " runs without its agent" : "")}")),
        ["sessions"] => string.Join('\n', relay.Sessions.Select(s => s.ToString()).DefaultIfEmpty("none")),
        ["status"] => string.Join('\n', await Task.WhenAll(servers.All.Select(s => StatusAsync(s, ct)))),
        ["switch", var id, var target] when int.TryParse(id, CultureInfo.InvariantCulture, out var number) =>
            relay.Sessions.FirstOrDefault(s => s.Id == number) is not { } session ? "no such session"
            : !servers.TryGet(target, out var server) ? "no such server"
            : await switcher.SwitchAsync(session, server, ct) switch { Switched => "ok", Refused refused => refused.Reason },
        ["drain", var name] => !servers.TryGet(name, out var server) ? "no such server"
            : await switcher.EmptyAsync(server, servers.All, ct) is > 0 and var left ? $"{left} could not be moved" : "ok",
        ["resume", var name] => !servers.TryGet(name, out var server) ? "no such server" : Resume(server),
        _ => $"commands: restart | {Usage}",
    };

    private static string Resume(GameServer server)
    {
        server.IsOpen = true;
        return "ok";
    }

    private static async Task<string> StatusAsync(GameServer server, CancellationToken ct) => await server.Link.SendAsync("status", ct) switch
    {
        AgentOk ok => $"{server}: {ok.Text}",
        AgentError error => $"{server}: {error.Reason}",
    };
}
