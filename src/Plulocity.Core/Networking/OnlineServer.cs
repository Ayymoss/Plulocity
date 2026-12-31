using System.Net;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networking;

/// <summary>
/// The online server, for games whose clients greet it before playing. It is also one of those they play on, but for that it
/// has another way in: see <see cref="GameServer.Address"/>. With other games, this does nothing.
/// </summary>
internal sealed partial class OnlineServer(NetworkConfig config, ServerRegistry servers, ILogger<OnlineServer> log) : BackgroundService
{
    // It starts a new session now and then, and clients may be halfway through greeting the last one.
    private const int Remembered = 4;
    private volatile IReadOnlyList<byte[]> _sessions = [];

    public bool IsUsed => config.OnlineServer is not null;

    public SocketAddress Address { get; } = (config.OnlineServer?.Game ?? new IPEndPoint(IPAddress.None, 0)).Serialize();

    /// <summary>The latest last.</summary>
    public IReadOnlyList<byte[]> Sessions => _sessions;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Steady.KeepAsync(log, RunAsync, stoppingToken);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        if (config.OnlineServer is not { Game: var game }) return;
        if (game.Port != config.Listen.Port) LogOtherPort(config.Listen.Port, servers.Default, game.Port);
        var agent = servers.Default.Link;
        string? problem = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            var reply = await agent.SendAsync("session", stoppingToken);
            // All zeros are none at all, and would be found in any greeting.
            if (reply is AgentOk { Payload: { Length: > 0 } current } && current.AsSpan().ContainsAnyExcept((byte)0) && (_sessions is not [.., var last] || !last.AsSpan().SequenceEqual(current)))
                _sessions = [.. _sessions.Where(s => !s.AsSpan().SequenceEqual(current)).TakeLast(Remembered - 1), current];
            var failure = reply is AgentError error ? error.Reason : null;
            if (failure is not null && failure != problem) LogFailed(failure);
            problem = failure;
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    // The online service tells players' games the server's port number, and they come to the proxy with that.
    [LoggerMessage(LogLevel.Warning, "nobody can join, because \"listen\" has port {Port} and the default server {Server} has {Other}. Both need the same number, unless a port mapping sees to that. Players are not told why")]
    private partial void LogOtherPort(int port, GameServer server, int other);
    [LoggerMessage(LogLevel.Warning, "nobody new can join, because the default server, which their games greet first, does not answer: {Reason}")]
    private partial void LogFailed(string reason);
}
