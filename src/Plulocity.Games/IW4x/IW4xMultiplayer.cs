using Plulocity.Core.Games;
using Plulocity.Games.Plutonium.IW5;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.IW4x;

/// <summary>Modern Warfare 2 multiplayer with IW4x. Its agent is in <c>src/agents/iw4x</c>.</summary>
public sealed class IW4xMultiplayer : InfinityWardGame
{
    public override string Id => "iw4x";
    public override string Name => "Modern Warfare 2 (IW4x)";

    // The game's browser leaves out any server that says more, as "faking for sure".
    public override int ListedSlots => 18;

    public override IAnnouncement? Announcement { get; } = new IW4xNodes();

    public override IAdminProtocol Admin { get; } = new IW4xAdmin();
    public override IStatusProtocol Status { get; } = new Quake3Status();

    // Its servers send one more line than the older games'.
    public override byte[] ChangeMap(string level) => OutOfBand.Create($"loadingnewmap\n{level.Replace(' ', '\n')}\n0\0");
}
