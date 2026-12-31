using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networking;

/// <summary>
/// Answers server browsers from memory. They need no session, and however many ask, the servers
/// are only asked once a second.
/// </summary>
internal sealed class PublicAnswers(IGame game, OnlineServer online, ServerRegistry servers, NetworkStatus status, ILogger<PublicAnswers> log) : BackgroundService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);

    /// <param name="Before">The answer up to the asker's own text.</param>
    /// <param name="After">The rest of it. Null if their text is not in it.</param>
    private sealed record Answer(byte[] Before, byte[]? After, long At);

    // Short, as Call of Duty 2 servers with zk_libcod answer none longer than 10.
    private readonly string _text = Guid.NewGuid().ToString("N")[..8];
    private volatile Dictionary<string, Answer> _answers = [];

    // The answer is several times as long as the question, whose sender may be forged.
    private readonly AddressLimit _limit = new(perSecond: 30);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Steady.KeepAsync(log, RunAsync, stoppingToken);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        // An answer from before that would be a single server's, and it is kept for a while.
        while (!status.IsKnown) await Task.Delay(50, stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            // Always the same server, or the map in the list would change whenever one fills up.
            var target = online.IsUsed ? (IPEndPoint)new IPEndPoint(IPAddress.Any, 0).Create(online.Address) : (servers.Default.IsOnline ? servers.Default : servers.Entry).EndPoint;
            var news = await Task.WhenAll(game.Status.PublicQueries.Select(async q => { Answer? answer = null; await Steady.TryAsync(log, async () => answer = await AskAsync(q, target, stoppingToken), stoppingToken); return (Query: q, Answer: answer); }));
            var answers = _answers.Where(a => !IsOld(a.Value)).ToDictionary();
            foreach (var (query, answer) in news) if (answer is not null) answers[query] = answer;
            _answers = answers;
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static bool IsOld(Answer answer) => Environment.TickCount64 - answer.At > Lifetime.TotalMilliseconds;

    private async Task<Answer?> AskAsync(string query, IPEndPoint target, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(800));
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(target);
            await udp.SendAsync(game.Status.Ask(query, _text), limit.Token);
            ReadOnlyMemory<byte> reply = (await udp.ReceiveAsync(limit.Token)).Buffer;
            reply = status.Rewrite(reply);
            var at = reply.Span.IndexOf(Encoding.ASCII.GetBytes(_text));
            return at < 0 ? new(reply.ToArray(), null, Environment.TickCount64) : new(reply[..at].ToArray(), reply[(at + _text.Length)..].ToArray(), Environment.TickCount64);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (SocketException) { return null; }
    }

    /// <summary>The latest answer to one of the game's public queries, in two parts: see <see cref="Answer"/>. Null if it is too old.</summary>
    public (byte[] Before, byte[]? After)? Find(string query) => _answers.TryGetValue(query, out var known) && !IsOld(known) ? (known.Before, known.After) : null;

    /// <summary>
    /// True if the packet is a query that needs nothing more done. The answer is empty if they ask
    /// too often. False for anything else, and while there is no answer to give. For one thread.
    /// </summary>
    public bool TryAnswer(ReadOnlySpan<byte> packet, SocketAddress from, out byte[] answer)
    {
        answer = [];
        if (!game.Status.TryReadPublic(packet, out var query, out var text) || !_answers.TryGetValue(query, out var known) || IsOld(known)) return false;
        // Behind a private one there can be everybody. What they are sent is limited all the same.
        if (!from.IsPrivate && !_limit.Allows(from)) return true;
        answer = known.After is null ? known.Before : [.. known.Before, .. text, .. known.After];
        return true;
    }
}
