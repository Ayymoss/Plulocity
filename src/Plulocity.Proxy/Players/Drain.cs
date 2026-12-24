using Microsoft.Extensions.Hosting;

namespace Plulocity.Proxy.Players;

/// <summary>
/// Lets switches in progress finish before anything else shuts down, so nobody is caught
/// between servers. Registered last, because services stop in reverse order.
/// </summary>
internal sealed class Drain(Switcher switcher) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => switcher.FinishAsync(cancellationToken);
}
