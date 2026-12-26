using System.Net;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networking;

/// <summary>
/// The listed server, for games whose clients greet it before playing. It never has players
/// of its own. Without one, or with a game that needs none, this does nothing.
/// </summary>
internal sealed partial class ListedServer(IGame game, NetworkConfig config, string secret, ILogger<ListedServer> log) : BackgroundService
{
    // It starts a new session now and then, and clients may be halfway through greeting the last one.
    private const int Remembered = 4;
    private volatile IReadOnlyList<byte[]> _sessions = [];

    private ServerConfig? Greeted => game.ListedServer == ListedServerUse.Greets ? config.ListedServer : null;
    public bool IsUsed => Greeted is not null;

    public SocketAddress Address { get; } = ((game.ListedServer == ListedServerUse.Greets ? config.ListedServer : null)?.Game ?? new IPEndPoint(IPAddress.None, 0)).Serialize();

    /// <summary>The latest last.</summary>
    public IReadOnlyList<byte[]> Sessions => _sessions;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Greeted is not { } server) return;
        var agent = new AgentClient(server.Agent, secret);
        string? problem = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            var reply = await agent.SendAsync("session", stoppingToken);
            if (reply is AgentOk { Payload: { Length: > 0 } current } && (_sessions is not [.., var last] || !last.AsSpan().SequenceEqual(current)))
                _sessions = [.. _sessions.Where(s => !s.AsSpan().SequenceEqual(current)).TakeLast(Remembered - 1), current];
            var failure = reply is AgentError error ? error.Reason : null;
            if (failure is not null && failure != problem) LogFailed(failure);
            problem = failure;
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(LogLevel.Warning, "nobody new can join, because the listed server does not answer: {Reason}")]
    private partial void LogFailed(string reason);
}
