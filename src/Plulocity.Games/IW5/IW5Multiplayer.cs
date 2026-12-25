using Plulocity.Core.Games;

namespace Plulocity.Games.IW5;

/// <summary>Modern Warfare 3 multiplayer, on Plutonium. Its agent is in <c>src/agents/iw5</c>.</summary>
public sealed class IW5Multiplayer : InfinityWardGame
{
    public override string Id => "iw5mp";
    public override string Name => "Modern Warfare 3 multiplayer";

    // Plutonium turned away 96 for World at War but took 64. It has taken this game at 36.
    public override int ListedSlots => 64;

    public override IAdminProtocol Admin { get; } = new IW5Admin();
    public override IStatusProtocol Status { get; } = new IW5Status();
}
