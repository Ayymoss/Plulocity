using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Plulocity.Proxy.Servers;

internal sealed record AgentOk(string Text, byte[] Payload);
internal sealed record AgentError(AgentFailure Kind, string Reason);

internal enum AgentFailure
{
    /// <summary>The agent answered, and said no.</summary>
    Refused,
    /// <summary>No answer in time.</summary>
    Silent,
    /// <summary>Nothing is there to answer.</summary>
    Gone,
}

/// <summary>What an agent said, or why it said nothing.</summary>
internal union AgentReply(AgentOk, AgentError);

/// <summary>Talks to the native agent inside a game server. One request per connection.</summary>
internal sealed class AgentClient(IPEndPoint address, string secret)
{
    private const int MaxHeader = 64 * 1024, MaxPayload = 1024 * 1024;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

    public async Task<AgentReply> SendAsync(string command, CancellationToken ct, string arg = "-", ReadOnlyMemory<byte> payload = default, TimeSpan? timeout = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout ?? DefaultTimeout);
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            await tcp.ConnectAsync(address, limit.Token);
            await using var stream = tcp.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"{secret} {command} {arg} {payload.Length}\n"), limit.Token);
            await stream.WriteAsync(payload, limit.Token);

            // The agent closes the connection after replying.
            var reply = new ArrayBufferWriter<byte>(4096);
            while (await stream.ReadAsync(reply.GetMemory(4096), limit.Token) is > 0 and var read)
            {
                reply.Advance(read);
                if (reply.WrittenCount > MaxHeader + MaxPayload) return new AgentError(AgentFailure.Refused, "agent reply too large");
            }
            // A container whose game has died can still accept a connection, only to drop it.
            return reply.WrittenCount == 0 ? new AgentError(AgentFailure.Gone, "agent hung up") : Parse(reply.WrittenSpan);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new AgentError(AgentFailure.Silent, "agent timed out"); }
        catch (Exception e) when (e is SocketException or IOException) { return new AgentError(AgentFailure.Gone, $"agent unreachable: {e.Message}"); }
    }

    // "ok|err <payload length> <text>\n<payload>"
    private static AgentReply Parse(ReadOnlySpan<byte> reply)
    {
        var end = reply.IndexOf((byte)'\n');
        if (end >= 0 && Encoding.Latin1.GetString(reply[..end]).Split(' ', 3) is [var status, var size, var text]
            && int.TryParse(size, out var length) && length == reply.Length - end - 1)
            return status == "ok" ? new AgentOk(text, reply[(end + 1)..].ToArray()) : new AgentError(AgentFailure.Refused, text);
        return new AgentError(AgentFailure.Refused, "malformed agent reply");
    }
}
