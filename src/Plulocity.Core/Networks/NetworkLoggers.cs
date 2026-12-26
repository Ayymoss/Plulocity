using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networks;

/// <summary>Has everything a network logs start with its name. The loggers themselves are the proxy's.</summary>
internal sealed class NetworkLoggers(string network, ILoggerFactory loggers) : ILoggerFactory
{
    public ILogger CreateLogger(string categoryName) => loggers.CreateLogger($"{network} {categoryName}");
    public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();
    public void Dispose() { }
}
