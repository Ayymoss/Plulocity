using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Plugins;

/// <summary>Whose code runs, for what the log is to say under a plugin's name. Goes along with whatever the plugin starts from there.</summary>
internal static class RunningPlugin
{
    private static readonly AsyncLocal<ILogger?> Current = new();

    /// <summary>The plugin's log. Null if this is not the doing of one, or it hides that.</summary>
    public static ILogger? Log => Current.Value;

    public static T Run<T>(ILogger log, Func<T> what)
    {
        var before = Current.Value;
        Current.Value = log;
        try { return what(); }
        finally { Current.Value = before; }
    }
}
