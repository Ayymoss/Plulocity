using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.IW5;

/// <summary>Modern Warfare 3 multiplayer, on Plutonium. Its agent is in <c>src/agents/iw5mp</c>.</summary>
public sealed class IW5Multiplayer : InfinityWardGame
{
    public override string Id => "iw5mp";
    public override string Name => "Modern Warfare 3 multiplayer";

    // Plutonium turned away 96 for World at War but took 64. It has taken this game at 36.
    public override int ListedSlots => 64;

    public override IRegistration NewRegistration() => new PlutoniumRegistration(_ => "", tellsVoice: false);

    public override IStatusProtocol Status { get; } = new IW5Status();
    public override bool ClientsFetchMods => true;
    private protected override bool AsksToJoin(ReadOnlySpan<byte> name) => OtherMod.IsQuestion(name);
    // Unlike the other games of Plutonium's this has no PlayersMod: Plutainer makes its mod of scripts for none of its servers.
    // getchallenge 0 "<id>" <32 digits> "<ticket>" <revision>, and then connect <id> "\key\value...". Servers know players by the id
    // before the text, and look for someone who is already on by the one in it.
    public override ILogins Logins { get; } = new PlutoniumLogins(accountAt: 2, ticketAt: 4, upperHalf: 0x01000000, hasIdBefore: true);

    private static readonly LoginText LoginText = new(isSigned: true, hasIdBefore: true);
    public override ILoginReader NewLoginReader() => LoginText;

    // Plutonium's own form. Clients ignore the older games', and stand still until the map itself arrives.
    // After map and mode come the mod, for which clients leave and join again if it is another than theirs, and whether the
    // map is one of someone's own, outside of a mod.
    public override byte[] ChangeMap(string level, string modFolder) =>
        OutOfBand.Create($"loadingnewmap {string.Join(' ', level.Split(' ').Select(word => $"\"{word}\""))} \"{modFolder}\" 0\0");

    // For which the mod is enough.
    public override byte[]? Rejoin(string level, string modFolder) => ChangeMap(level, modFolder);
}
