using Plulocity.Core.Games;

namespace Plulocity.Games.T5;

/// <summary>Black Ops zombies, on Plutonium. Its agent is in <c>src/agents/t5sp</c>.</summary>
public sealed class T5Zombies : T5Game
{
    public override string Id => "t5sp";
    public override string Name => "Black Ops zombies";

    // What one server can have. Nobody has tried listing more, and multiplayer has a limit.
    public override int ListedSlots => 4;

    public override IAdminProtocol Admin { get; } = new T5Admin("Plutonium T5 Co-Op (Plulocity)", "PT5SP");
}
