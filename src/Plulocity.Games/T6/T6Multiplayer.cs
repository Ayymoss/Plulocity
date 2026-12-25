using Plulocity.Core.Games;

namespace Plulocity.Games.T6;

/// <summary>Black Ops II multiplayer, on Plutonium. Its agent is in <c>src/agents/t6</c>.</summary>
public sealed class T6Multiplayer : T6Game
{
    public override string Id => "t6mp";
    public override string Name => "Black Ops II multiplayer";

    // The most one server can have. Nobody has tried listing more.
    public override int ListedSlots => 18;

    public override IAdminProtocol Admin { get; } = new T6Admin("Plutonium T6 Multiplayer (Plulocity)", "PT6MP");
}
