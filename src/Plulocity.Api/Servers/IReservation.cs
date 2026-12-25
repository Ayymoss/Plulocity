namespace Plulocity.Api.Servers;

/// <summary>Slots kept on a server for a while.</summary>
public interface IReservation : IDisposable
{
    /// <summary>The server.</summary>
    IGameServer Server { get; }

    /// <summary>How many are left. 0 once the time is up.</summary>
    int Left { get; }
}
