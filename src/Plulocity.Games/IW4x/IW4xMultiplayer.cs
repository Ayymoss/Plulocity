using System.Text.RegularExpressions;
using Plulocity.Core.Games;
using Plulocity.Games.Plutonium.IW5;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.IW4x;

/// <summary>Modern Warfare 2 multiplayer with IW4x. Its agent is in <c>src/agents/iw4x</c>.</summary>
public sealed partial class IW4xMultiplayer : InfinityWardGame
{
    public override string Id => "iw4x";
    public override string Name => "Modern Warfare 2 (IW4x)";

    // The game's browser leaves out any server that says more, as "faking for sure".
    public override int ListedSlots => 18;

    public override IAnnouncement? Announcement { get; } = new IW4xNodes();

    public override IStatusProtocol Status { get; } = new IW4xStatus();

    private static readonly IW4xLogin Login = new();
    public override ILoginReader NewLoginReader() => Login;

    public override bool ClientsFetchMaps => true;
    public override bool TrustsLoopback => true;

    // The list of a mod's files or a map's, and each of them. The hash is of the server's password, if it has one.
    [GeneratedRegex(@"^/(list|map|file/(map/)?(?!.*\.\.)([A-Za-z0-9_.,;=!@&'()+~$^{}[\]-]|%20)+\.(iwd|ff|arena))(\?password=[0-9A-Fa-f]{64})?\z")]
    public override partial Regex Downloads { get; }

    // One more line than in the older games: a hash of a custom map's files, or 0. A client that has others or none leaves,
    // and joins again to get them.
    public override byte[] ChangeMap(string level, string modFolder) => ChangeMap(Words(level));
    private static byte[] ChangeMap(string[] level) => OutOfBand.Create($"loadingnewmap\n{level[0]}\n{level[1]}\n{level[2]}\0");

    // With a hash that nobody's files have.
    public override byte[]? Rejoin(string level, string modFolder) => ChangeMap([.. Words(level)[..2], "1"]);

    // Map, mode and hash, whatever the server left out.
    private static string[] Words(string level) => level.Split(' ') is [var map, var mode, var hash, ..] ? [map, mode, hash] : level.Split(' ') is [var on, var how] ? [on, how, "0"] : [level, "", "0"];
}
