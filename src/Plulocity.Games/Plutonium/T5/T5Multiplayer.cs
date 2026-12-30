using Plulocity.Core.Games;

namespace Plulocity.Games.Plutonium.T5;

/// <summary>Black Ops multiplayer, on Plutonium. Its agent is in <c>src/agents/t5mp</c>.</summary>
public sealed class T5Multiplayer : T5Game
{
    public override string Id => "t5mp";
    public override string Name => "Black Ops multiplayer";

    // As for the other games. The browser has shown 48. The online server itself cannot have more than 18.
    public override int ListedSlots => 64;

    // The same key as in zombies, but there it is decimal.
    public override ILogins Logins { get; } = new PlutoniumLogins(onlineIdBase: 16);
}
