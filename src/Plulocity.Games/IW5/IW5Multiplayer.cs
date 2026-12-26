using Plulocity.Core.Games;
using Plulocity.Games.Plutonium;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.IW5;

/// <summary>Modern Warfare 3 multiplayer, on Plutonium. Its agent is in <c>src/agents/iw5mp</c>.</summary>
public sealed class IW5Multiplayer : InfinityWardGame
{
    public override string Id => "iw5mp";
    public override string Name => "Modern Warfare 3 multiplayer";

    // Plutonium turned away 96 for World at War but took 64. It has taken this game at 36.
    public override int ListedSlots => 64;

    public override IRegistration NewRegistration() => new PlutoniumRegistration(_ => "");

    public override IAdminProtocol Admin { get; } = new IW5Admin();
    public override IStatusProtocol Status { get; } = new IW5Status();

    // Plutonium's own form. Clients ignore the older games', and stand still until the map itself arrives.
    // What the last two are is not known: servers without a mod send these.
    public override byte[] ChangeMap(string level) =>
        OutOfBand.Create($"loadingnewmap {string.Join(' ', level.Split(' ').Select(word => $"\"{word}\""))} \"\" 0\0");
}
