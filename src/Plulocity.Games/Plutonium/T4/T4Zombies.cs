using Plulocity.Core.Games;

namespace Plulocity.Games.Plutonium.T4;

/// <summary>World at War zombies, on Plutonium. Its agent is in <c>src/agents/t4sp</c>.</summary>
public sealed class T4Zombies : T4Game
{
    public override string Id => "t4sp";
    public override string Name => "World at War zombies";

    // Far more than one server can have, but Plutonium lists a whole network at up to this many.
    public override int ListedSlots => 64;

    public override ILogins Logins { get; } = new PlutoniumLogins(isFormKnown: false);

    private protected override bool ShowsAnyMode => false;
}
