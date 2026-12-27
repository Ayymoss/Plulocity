using Plulocity.Core.Games;

namespace Plulocity.Games.Plutonium.T6;

/// <summary>Black Ops II zombies, on Plutonium. Its agent is in <c>src/agents/t6zm</c>.</summary>
public sealed class T6Zombies : T6Game
{
    public override string Id => "t6zm";
    public override string Name => "Black Ops II zombies";

    // Far more than one server can have, but Plutonium lists a whole network at up to this many.
    public override int ListedSlots => 64;

    public override IAdminProtocol Admin { get; } = new T6Admin("Plutonium T6 Zombies (Plulocity)", "PT6ZM");
}
