using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium;

/// <summary>
/// Clients load and unload a mod only when they join, and keep the old one through a change of maps. They join again by
/// themselves if they do not have the map, so this is one that nobody has.
/// </summary>
internal static class OtherMod
{
    private const string NoMap = "plulocity_other_mod";

    // Plutainer's own, which has nothing in it but scripts for the server.
    private const string ScriptsOnly = "mods/iw4madmin";

    /// <summary>See <see cref="Core.Games.IGame.PlayersMod"/>.</summary>
    public static string PlayersMod(string modFolder) => modFolder.Equals(ScriptsOnly, StringComparison.OrdinalIgnoreCase) ? "" : modFolder;

    /// <summary>True for what clients ask a server that they are about to join: what is on, and which files its mod has.</summary>
    public static bool IsQuestion(ReadOnlySpan<byte> command) => OutOfBand.Same(command, "connectReq"u8) || OutOfBand.Same(command, "moddl_list"u8);

    /// <param name="level">The map and what else there is to say of the level.</param>
    public static string Level(string level) => string.Join(' ', [NoMap, .. level.Split(' ')[1..]]);
}
