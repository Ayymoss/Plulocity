namespace Plulocity.Core.Players;

/// <summary>
/// Who someone is, as far as this proxy knows. That comes from their login, or from the first server that said so. What other
/// servers say later does not change it: each of them could be in somebody else's hands.
/// </summary>
/// <param name="Id">As the game writes it.</param>
/// <param name="IsCertain">True if somebody has checked that it is theirs.</param>
internal sealed record KnownAs(string Id, bool IsCertain)
{
    /// <summary>Null if nothing is known yet.</summary>
    public static KnownAs? Of(Session session, IGame game) =>
        session.Confirmed is { } who && game.Logins is { } rules ? new(rules.IdOf(who.Account), true)
        : session.Player is { } player && Occupant.IsId(player.Id) ? new(player.Id, player.IsConfirmed) : null;

    /// <summary>Whether a server means the same with an id.</summary>
    public bool Is(string id) => id.Equals(Id, StringComparison.OrdinalIgnoreCase);
}
