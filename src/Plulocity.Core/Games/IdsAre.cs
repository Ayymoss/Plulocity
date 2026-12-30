namespace Plulocity.Core.Games;

/// <summary>How far the ids that a game's servers give their players can be relied on.</summary>
public enum IdsAre
{
    /// <summary>A server only gives one to somebody whose it is, and 0 or none to the others.</summary>
    Checked,

    /// <summary>It says for each player whether it has checked that.</summary>
    CheckedForSome,

    /// <summary>They can be what a player's game says.</summary>
    Claimed,
}
