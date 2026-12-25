using Plulocity.Core.Games;

namespace Plulocity.Games.T5;

/// <summary>Black Ops multiplayer, on Plutonium. Its agent is in <c>src/agents/t5</c>.</summary>
public sealed class T5Multiplayer : T5Game
{
    public override string Id => "t5mp";
    public override string Name => "Black Ops multiplayer";

    // With more, creating the session fails and nobody can join.
    public override int ListedSlots => 18;

    public override IAdminProtocol Admin { get; } = new T5Admin("Plutonium T5 Multiplayer (Plulocity)", "PT5MP");
}
