using Plulocity.Core.Games;

namespace Plulocity.Games.Plutonium.T4;

/// <summary>World at War multiplayer, on Plutonium. Its agent is in <c>src/agents/t4mp</c>.</summary>
public sealed class T4Multiplayer : T4Game
{
    public override string Id => "t4mp";
    public override string Name => "World at War multiplayer";

    // Plutonium turned a listing away at 96 but took 64.
    public override int ListedSlots => 64;

    public override IAdminProtocol Admin { get; } = new T4Admin("Plutonium T4 Multiplayer (Plulocity)", "PT4MP");
    private protected override bool ShowsAnyMode => true;
}
