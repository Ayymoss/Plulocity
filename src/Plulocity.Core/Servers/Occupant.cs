using System.Net;

namespace Plulocity.Core.Servers;

/// <summary>Someone a server says it has.</summary>
/// <param name="Id">Who they are, or <see cref="NotKnownYet"/>.</param>
/// <param name="Arriving">True if they have been handed over but not shown up yet.</param>
/// <param name="Address">Their real address, or null if the server has not been told.</param>
/// <param name="IsConfirmed">True if the server says that who they are has been checked, by the proxy when they logged in or by itself.</param>
/// <param name="IsMuted">True if nobody sees what they write.</param>
/// <param name="Visit">What the server calls this stay of theirs.</param>
internal sealed record Occupant(string Id, string Name, long ConnectionId, int Ping, int Score, bool IsEmulated, bool Arriving, IPEndPoint? Address, bool IsConfirmed = false, ulong Visit = 0, bool IsMuted = false)
{
    /// <summary>In place of the id of someone who has only just connected, in games where that takes a moment.</summary>
    public const string NotKnownYet = "-";

    /// <summary>Whether it is certain that they are who their id says.</summary>
    /// <param name="game">Theirs.</param>
    /// <param name="id">Theirs.</param>
    /// <param name="isChecked">See <see cref="IsConfirmed"/>.</param>
    public static bool IsCertain(IGame game, string id, bool isChecked) =>
        game.Logins is { } rules ? isChecked && rules.AccountOf(id) is not null : IsId(id) && (game.Ids == IdsAre.Checked || game.Ids == IdsAre.CheckedForSome && isChecked);

    /// <summary>Whether that is an id at all. Some games have 0 for those that they do not know, or not yet.</summary>
    public static bool IsId(string id) => id.AsSpan().Trim("0-").Length > 0;

    // Test players skip the login, so nobody has vouched for their address.
    public bool Matches(IPEndPoint client, long connection) =>
        ConnectionId == connection && (Address is null ? IsEmulated : Address.Address.Equals(client.Address));
}
