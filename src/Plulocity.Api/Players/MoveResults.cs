namespace Plulocity.Api.Players;

/// <summary>The player was moved.</summary>
public sealed record Moved;

/// <summary>The player was not moved.</summary>
/// <param name="Reason">Why, in words fit to show the player.</param>
public sealed record NotMoved(string Reason)
{
    /// <summary>True if they asked for another move while this one waited, so there is nothing to tell them.</summary>
    public bool IsReplaced { get; init; }
}

/// <summary>How an attempt to move a player went.</summary>
public union MoveResult(Moved, NotMoved);

/// <summary>Some of a group were moved, but others then failed, such as by losing their connection.</summary>
/// <param name="NotMoved">Who was not, and why.</param>
public sealed record PartlyMoved(IReadOnlyDictionary<IPlayer, NotMoved> NotMoved);

/// <summary>How an attempt to move a group went.</summary>
public union GroupMoveResult(Moved, NotMoved, PartlyMoved);
