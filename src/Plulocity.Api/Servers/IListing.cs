namespace Plulocity.Api.Servers;

/// <summary>
/// The text of the network's server list entry. Player and slot counts are always the real
/// ones and cannot be set. Changes show up within about a minute.
/// </summary>
public interface IListing
{
    /// <summary>Shown as the map. Null for the value from the proxy's configuration.</summary>
    string? Map { get; set; }

    /// <summary>Shown as the game mode. Null for the value from the proxy's configuration.</summary>
    string? Mode { get; set; }
}
