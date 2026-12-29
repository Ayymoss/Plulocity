namespace Plulocity.Games.Plutonium;

/// <summary>
/// Clients load and unload a mod only when they join, and keep the old one through a change of maps. They join again by
/// themselves if they do not have the map, so this is one that nobody has.
/// </summary>
internal static class OtherMod
{
    private const string NoMap = "plulocity_other_mod";

    /// <param name="level">The map and what else there is to say of the level.</param>
    public static string Level(string level) => string.Join(' ', [NoMap, .. level.Split(' ')[1..]]);
}
