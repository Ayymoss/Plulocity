using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;

namespace Plulocity.Core.Plugins;

/// <summary>Asks plugins what players may do. The proxy has no opinion of its own.</summary>
internal sealed partial class Permissions(ILogger<Permissions> log)
{
    private sealed record Source(string Plugin, Func<IPlayer, string, bool?> Ask);
    private ImmutableList<Source> _sources = [];

    public IDisposable Add(string plugin, Func<IPlayer, string, bool?> ask)
    {
        var source = new Source(plugin, ask);
        ImmutableInterlocked.Update(ref _sources, s => s.Insert(s.FindLastIndex(o => string.Compare(o.Plugin, plugin, StringComparison.OrdinalIgnoreCase) <= 0) + 1, source));
        return new Subscription(() => ImmutableInterlocked.Update(ref _sources, s => s.Remove(source)));
    }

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
