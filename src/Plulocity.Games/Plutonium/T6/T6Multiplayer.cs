using Plulocity.Core.Games;

namespace Plulocity.Games.Plutonium.T6;

/// <summary>Black Ops II multiplayer, on Plutonium. Its agent is in <c>src/agents/t6mp</c>.</summary>
public sealed class T6Multiplayer : T6Game
{
    public override string Id => "t6mp";
    public override string Name => "Black Ops II multiplayer";

    // The server browser shows 64. Plutonium turned away 96 for World at War, so nobody has tried more.
    public override int ListedSlots => 64;

    public override IAdminProtocol Admin { get; } = new T6Admin("Plutonium T6 Multiplayer (Plulocity)", "PT6MP");
}
