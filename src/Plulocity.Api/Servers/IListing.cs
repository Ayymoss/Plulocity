namespace Plulocity.Api.Servers;

/// <summary>
/// The text of the network's server list entry. Player and slot counts are always the real
/// ones and cannot be set. Changes show up within about a minute. IW4x keeps the real
/// map, and Black Ops III both, as people's games go by them when they join.
/// </summary>
public interface IListing
{
    /// <summary>Shown as the map. Null for that of the default server.</summary>
    string? Map { get; set; }

    /// <summary>Shown as the game mode. Null for that of the default server.</summary>
    string? Mode { get; set; }
}
