using Plulocity.Api.Players;
using Plulocity.Api.Servers;

namespace Plulocity.Api.Events;

/// <summary>
/// A game script called <c>plulocity_send(channel, text)</c>. Those about the same player
/// arrive in order, within about a quarter of a second.
/// </summary>
/// <param name="Server">Where the script runs.</param>
/// <param name="Player">Who it was called on, or null if it was not called on a player.</param>
/// <param name="Channel">What kind of message it is.</param>
/// <param name="Text">What it says. Players may be able to influence it, depending on the script.</param>
public sealed record ScriptMessage(IGameServer Server, IPlayer? Player, string Channel, string Text) : NetworkEvent;
