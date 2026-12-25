namespace Plulocity.Core;

internal static class Together
{
    /// <summary>
    /// Waits for all of them, but fails as soon as one does. Those that run as long as the proxy
    /// would otherwise hide that another has stopped.
    /// </summary>
    public static async Task RunAsync(params Task[] tasks)
    {
        await foreach (var done in Task.WhenEach(tasks)) if (done.IsFaulted) await done;
        await Task.WhenAll(tasks);
    }
}
