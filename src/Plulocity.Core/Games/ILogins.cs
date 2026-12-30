namespace Plulocity.Core.Games;

/// <summary>
/// How people log in to a game whose own service gives them a ticket that says who they are. The proxy has it checked, as
/// servers that take everyone's word are easier to run.
/// </summary>
public interface ILogins
{
    /// <summary>Reads a <see cref="ClientPacketKind.LoginStart"/> packet. Null if it does not have the form that games send.</summary>
    TicketClaim? ReadTicket(ReadOnlySpan<byte> loginStart);

    /// <summary>True for the packet that asks to be let in, after the server has answered the first.</summary>
    bool IsLogin(string? command);

    /// <summary>What such a packet says of who they are.</summary>
    LoginClaim ReadLogin(ReadOnlySpan<byte> login);

    /// <summary>
    /// The form of such a packet, to find out why it was not read: which keys it has, and for each how long the value is and of what
    /// characters. No value itself, and no more of an id than where in it the account is.
    /// </summary>
    string Describe(ReadOnlySpan<byte> login, uint account);

    /// <summary>
    /// Puts a key into such a packet, by which the server's agent knows that it came through the proxy, and takes out any that
    /// was there. Null if it does not have the form that games send, or no room.
    /// </summary>
    byte[]? Mark(ReadOnlySpan<byte> login, string key);

    /// <summary>The account's number, from the id that a server knows a player by. Null if it has none.</summary>
    uint? AccountOf(string playerId);

    /// <summary>The other way round.</summary>
    string IdOf(uint account);

    /// <summary>What a server answers to the first packet. The game sends the number back in the second.</summary>
    byte[] Challenge(int number);

    /// <summary>Has a game stop logging in, and show the player why.</summary>
    byte[] Refuse(string text);
}

/// <param name="Account">Whose it is said to be. 0 if that is not an id of this game.</param>
/// <param name="Ticket">As good as a password for some minutes, so for nobody but whoever checks it.</param>
/// <param name="Revision">Which version of the platform the game runs. 0 if it does not say.</param>
/// <param name="OtherUpperHalf">What the id begins with, if that is what is wrong with it.</param>
public sealed record TicketClaim(uint Account, byte[] Ticket, int Revision, uint? OtherUpperHalf = null)
{
    /// <summary>True if their game is not connected to its service, so there is nothing to check.</summary>
    public bool IsOffline => Ticket.Length == 0 || Ticket.AsSpan().SequenceEqual("offline"u8);
    /// <summary>Without the ticket.</summary>
    public override string ToString() => $"a ticket of {Ticket.Length} characters";
}

/// <param name="IsMalformed">It says something twice, or in a form that no game sends. A server could read it differently.</param>
/// <param name="Account">Whose number it names. Null if it does not say in a way that can be read.</param>
/// <param name="Name">Null as well.</param>
/// <param name="Challenge">The number from the server's answer to the first packet. Null as well.</param>
/// <param name="OtherUpperHalf">What the id begins with, if that is what is wrong with it.</param>
public readonly record struct LoginClaim(bool IsMalformed, uint? Account = null, byte[]? Name = null, int? Challenge = null, uint? OtherUpperHalf = null)
{
    /// <summary>True if it says who they are in a way that can be read, and so be compared.</summary>
    public bool IsReadable => !IsMalformed && Account is not null && Name is not null;
}
