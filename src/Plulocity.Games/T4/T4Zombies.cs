using Plulocity.Core.Games;

namespace Plulocity.Games.T4;

/// <summary>World at War zombies, on Plutonium. Its agent is in <c>src/agents/t4sp</c>.</summary>
public sealed class T4Zombies : T4Game
{
    public override string Id => "t4sp";
    public override string Name => "World at War zombies";

    // More than the 4 one server can have. The server browser showed 16; nobody has tried more.
    public override int ListedSlots => 16;

    public override IAdminProtocol Admin { get; } = new T4Admin("Plutonium T4 Co-Op (Plulocity)", "PT4SP");
}
