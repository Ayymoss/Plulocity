using System.Globalization;
using Google.Protobuf;
using Plulocity.Contract;

namespace Plulocity.Core.Players;

/// <summary>Fetches copies of players' connections: a whole one first, and then only what has changed.</summary>
internal static class Copies
{
    /// <summary>A new copy of someone, from the server they are on. The player's last one is replaced by it.</summary>
    public static async Task<AgentReply> FetchAsync(Session session, GameServer server, CancellationToken ct, TimeSpan? timeout = null)
    {
        var start = server.CurrentStart;
        var last = session.LastCopy is { Number: not 0 } copy && copy.From == server && copy.Server == start ? copy : null;
        var reply = await server.Link.SendAsync("copy", ct, session.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture), timeout: timeout, since: last?.Number ?? 0);
        if (reply is not AgentOk { Payload: var payload }) return reply;
        Copy news;
        try { news = Copy.Parser.ParseFrom(payload); }
        catch (InvalidProtocolBufferException) { return new AgentError(AgentFailure.Refused, "malformed copy"); }
        byte[] player;
        if (news.Whole.Length > 0) player = news.Whole.ToByteArray();
        else if (last is null) return new AgentError(AgentFailure.Refused, "malformed copy");
        else
        {
            player = [.. last.Player]; // a rescue may be using the old one
            foreach (var change in news.Changes)
            {
                if (change.At + (long)change.Bytes.Length > player.Length) return new AgentError(AgentFailure.Refused, "malformed copy");
                change.Bytes.Span.CopyTo(player.AsSpan((int)change.At));
            }
        }
        if (session.Server == server) session.LastCopy = new(player, start, news.Number, server);
        return new AgentOk("", player);
    }
}
