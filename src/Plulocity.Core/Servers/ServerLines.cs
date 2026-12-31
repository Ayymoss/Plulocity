using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Servers;

internal static partial class ServerLines
{
    /// <summary>Whether to log another line that a server is the reason for, see <see cref="GameServer.MayLog"/>.</summary>
    public static bool MayLog(this GameServer server, ILogger log)
    {
        if (!server.MayLog(out var leftOut)) return false;
        if (leftOut > 0) LogLeftOut(log, leftOut, server);
        return true;
    }

    [LoggerMessage(LogLevel.Warning, "{Count} more lines about {Server} were left out, as there were too many")]
    private static partial void LogLeftOut(ILogger log, int count, GameServer server);
}
