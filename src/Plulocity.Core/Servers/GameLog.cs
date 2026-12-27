using System.Globalization;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace Plulocity.Core.Servers;

/// <summary>Whole lines of a server's game log.</summary>
/// <param name="Next">Where to go on after them.</param>
/// <param name="Missed">How many lines before these are gone for good. The agent only keeps them for a minute.</param>
/// <param name="Text">As the game wrote it. Empty if this only says where the log is now.</param>
internal sealed record LogPart(string Next, long Missed, byte[] Text);

/// <summary>A server's game log as it is written. Its agent sends every line by itself, over a connection that stays open.</summary>
internal static class GameLog
{
    /// <summary>To begin with the next line.</summary>
    public const string FromNow = "-";

    // The agent says something at least every 5 seconds.
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(12), Retry = TimeSpan.FromMilliseconds(500), ConnectTimeout = TimeSpan.FromSeconds(1);
    private const int LongestHead = 256, LongestPart = 1024 * 1024;

    /// <summary>Goes on until cancelled, through restarts of the server and lost connections.</summary>
    /// <param name="from"><see cref="FromNow"/>, or the last <see cref="LogPart.Next"/>.</param>
    public static async IAsyncEnumerable<LogPart> FollowAsync(GameServer server, string from, [EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            using (var agent = await OpenAsync(server.Agent, from, ct))
            {
                if (agent is { IsUnable: true })
                {
                    if (await ReadFileAsync(server, from, ct) is { } read) yield return read with { Next = from = read.Next };
                    await Task.Delay(FilePollInterval, ct);
                    continue;
                }
                while (agent is not null && await agent.ReadAsync(ct) is { } part)
                {
                    from = part.Next;
                    yield return part;
                }
            }
            await Task.Delay(Retry, ct);
        }
    }

    // ---- agents that cannot do so yet ----

    private const string InFile = "file-";
    private static readonly TimeSpan FilePollInterval = TimeSpan.FromMilliseconds(250);

    private static async Task<LogPart?> ReadFileAsync(GameServer server, string from, CancellationToken ct)
    {
        var position = from.StartsWith(InFile, StringComparison.Ordinal) ? from[InFile.Length..] : "-1";
        if (server.Health.IsDown || await server.Agent.SendAsync("log", ct, position) is not AgentOk read) return null;
        var whole = read.Payload.AsSpan().LastIndexOf((byte)'\n') + 1;
        var next = InFile + (long.Parse(read.Text, CultureInfo.InvariantCulture) - (read.Payload.Length - whole)).ToString(CultureInfo.InvariantCulture);
        return next == from ? null : new(next, 0, read.Payload[..whole]);
    }

    // ---- the connection ----

    private static async Task<Connection?> OpenAsync(AgentClient agent, string from, CancellationToken ct)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(ConnectTimeout);
            await tcp.ConnectAsync(agent.Address, limit.Token);
            var connection = new Connection(tcp);
            await tcp.GetStream().WriteAsync(agent.Request("follow", from), limit.Token);
            limit.CancelAfter(Silence);
            var head = await connection.ReadLineAsync(limit.Token);
            // One that is loading a map or cannot do it says so in the same way as to any other request.
            if (head.StartsWith("ok ", StringComparison.Ordinal)) return connection;
            connection.IsUnable = head.EndsWith("unknown command", StringComparison.Ordinal);
            if (connection.IsUnable) return connection;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception e) when (e is SocketException or IOException) { }
        tcp.Dispose();
        return null;
    }

    private sealed class Connection(TcpClient tcp) : IDisposable
    {
        private readonly BufferedStream _stream = new(tcp.GetStream(), 16 * 1024);

        /// <summary>The agent of this game only reads the file.</summary>
        public bool IsUnable { get; set; }

        /// <summary>Null once the connection is of no more use.</summary>
        public async Task<LogPart?> ReadAsync(CancellationToken ct)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Silence);
            try
            {
                if ((await ReadLineAsync(limit.Token)).Split(' ') is not [var next, var missed, var size]
                    || !long.TryParse(missed, NumberStyles.None, CultureInfo.InvariantCulture, out var gone)
                    || !int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length > LongestPart) return null;
                var text = new byte[length];
                await _stream.ReadExactlyAsync(text, limit.Token);
                return new(next, gone, text);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            catch (Exception e) when (e is SocketException or IOException) { return null; }
        }

        public async Task<string> ReadLineAsync(CancellationToken ct)
        {
            var line = new StringBuilder();
            var one = new byte[1];
            while (line.Length < LongestHead)
            {
                await _stream.ReadExactlyAsync(one, ct);
                if (one[0] == '\n') return line.ToString();
                line.Append((char)one[0]);
            }
            throw new IOException("the agent's answer is too long");
        }

        public void Dispose() => tcp.Dispose();
    }
}
