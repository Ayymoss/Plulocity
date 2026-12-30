using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;

namespace Plulocity.Core.Plugins;

/// <summary>Asks plugins what players may do. The proxy has no opinion of its own.</summary>
internal sealed partial class Permissions(ILogger<Permissions> log)
{
    private sealed record Source(string Plugin, Func<IPlayer, string, bool?> Ask);
    private readonly Ordered<Source> _sources = new();

    public IDisposable Add(string plugin, Func<IPlayer, string, bool?> ask, HandlerOrder order) => _sources.Add(plugin, order, new Source(plugin, ask));

    public bool? Check(IPlayer player, string permission)
    {
        foreach (var source in _sources)
        {
            try { if (source.Ask(player, permission) is { } answer) return answer; }
            // Whatever it was meant to say, it must not end up as a yes.
            catch (Exception e) { LogFailed(e, source.Plugin, permission); return false; }
        }
        return null;
    }

    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to decide on {Permission}, so the answer is no")]
    private partial void LogFailed(Exception exception, string plugin, string permission);
}
