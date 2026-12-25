using Plulocity.Core.Games;

namespace Plulocity.Games.T6;

/// <summary>Black Ops II zombies, on Plutonium. Its agent is in <c>src/agents/t6zm</c>.</summary>
public sealed class T6Zombies : T6Game
{
    public override string Id => "t6zm";
    public override string Name => "Black Ops II zombies";

    // The most one server can have. Nobody has tried listing more.
    public override int ListedSlots => 8;

    public override IAdminProtocol Admin { get; } = new T6Admin("Plutonium T6 Zombies (Plulocity)", "PT6ZM");
}
