using System.Net;

namespace Plulocity.Core.Games;

/// <summary>A player, as admin tools see them.</summary>
/// <param name="Slot">Their number on the network. It stays theirs as they move.</param>
public sealed record AdminPlayer(int Slot, string Id, string Name, int Score, int Ping, IPEndPoint Address, long ConnectionId);

/// <summary>The network, as admin tools see it: one server.</summary>
/// <param name="LogFile">The name of the game log.</param>
public sealed record AdminNetwork(string Name, string Map, string Mode, int Slots, string LogFile, IReadOnlyList<AdminPlayer> Players)
{
    /// <summary>Tells tools that they can ask for more than a single server has to say, and in which version.</summary>
    public const int DetailsVersion = 1;
}

/// <summary>A command with a password.</summary>
public sealed record AdminRequest(string Password, string Command);

/// <summary>A question anyone may ask.</summary>
public sealed record InfoRequest(string Challenge);

/// <summary>Something else.</summary>
public sealed record NoRequest;

/// <summary>What an admin tool sent.</summary>
public union AdminPacket(AdminRequest, InfoRequest, NoRequest);

/// <summary>Who is on.</summary>
public sealed record ShowStatus;
/// <summary>A message for everyone.</summary>
public sealed record SayToAll(string Text);
/// <summary>A message for one player.</summary>
public sealed record SayTo(string Slot, string Text);
/// <summary>Remove a player.</summary>
public sealed record Kick(string Slot, string? Reason);
/// <summary>Something only a single server can do, such as changing maps.</summary>
public sealed record OneServerOnly;
/// <summary>Anything else, answered by the game itself.</summary>
public sealed record AnswerWith(string Text);

/// <summary>What an admin tool wants done.</summary>
public union AdminCommand(ShowStatus, SayToAll, SayTo, Kick, OneServerOnly, AnswerWith);

/// <summary>
/// How admin tools expect a game's servers to talk: remote control, and the game log. The
/// proxy uses it to pass the whole network off as one server.
/// </summary>
public interface IAdminProtocol
{
    /// <summary>Reads what a tool sent.</summary>
    AdminPacket Read(ReadOnlySpan<byte> packet);

    /// <summary>What the command asks for. Settings are looked up in the network.</summary>
    AdminCommand Parse(string command, AdminNetwork network);

    /// <summary>The answer to <see cref="ShowStatus"/>.</summary>
    string Status(AdminNetwork network);

    /// <summary>An answer to a command, in as many packets as it takes.</summary>
    IEnumerable<byte[]> Reply(string text);

    /// <summary>The answer to an <see cref="InfoRequest"/>. Has <see cref="AdminNetwork.DetailsVersion"/> as <c>plulocity</c>.</summary>
    byte[] Info(InfoRequest request, AdminNetwork network);

    /// <summary>What a wrong password is answered with.</summary>
    string WrongPassword { get; }

    /// <summary>The log's first line.</summary>
    string LogStart(AdminNetwork network);

    /// <summary>The log line for someone joining the network.</summary>
    string LogJoined(int slot, string id, string name);

    /// <summary>The log line for someone leaving the network.</summary>
    string LogLeft(int slot, string id, string name);

    /// <summary>
    /// Turns a line from one server's log into one for the network's, or null for lines that
    /// would mislead: a move looks like a quit and a join, and one server changing maps is not
    /// the network doing so.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <param name="slotOf">Finds a player's slot on the network by their id.</param>
    string? Translate(string line, Func<string, int?> slotOf);
}
