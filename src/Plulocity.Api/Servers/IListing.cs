namespace Plulocity.Api.Servers;

/// <summary>
/// The text of the network's server list entry. Player and slot counts are always the real
/// ones and cannot be set. Changes show up within about a minute. IW4x and Black
/// Ops III keep the real map, as people's games go by it when they join.
/// </summary>
public interface IListing
{
    /// <summary>Shown as the map. Null for that of the default server.</summary>
    string? Map { get; set; }

    /// <summary>Shown as the game mode. Null for that of the default server.</summary>
    string? Mode { get; set; }

    /// <summary>
    /// Shown as the current round, in the browsers of zombies games. What it means for a network is yours to say: that of
    /// one server, the highest of all, or none. Null for what an empty server shows.
    /// </summary>
    int? Round { get; set; }

    /// <summary>A few words on the network, for the browser of Black Ops III. Null for <c>description</c> in its settings, or that of the default server.</summary>
    string? Description { get; set; }
}
