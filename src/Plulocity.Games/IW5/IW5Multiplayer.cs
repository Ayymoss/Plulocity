using System.Buffers.Binary;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;
using Plulocity.Games.T4;

namespace Plulocity.Games.IW5;

/// <summary>Modern Warfare 3 multiplayer, on Plutonium. Its agent is in <c>src/agents/iw5</c>.</summary>
/// <remarks>
/// Another studio's branch of the engine, but in the game its packets are World at War's. Only
/// what is scrambled into them differs, which the proxy does not look at.
/// </remarks>
public sealed class IW5Multiplayer : IGame
{
    public string Id => "iw5mp";
    public string Name => "Modern Warfare 3 multiplayer";

    // Plutonium turned away 96 for World at War but took 64. It has taken this game at 36.
    public int ListedSlots => 64;

    public IAdminProtocol Admin { get; } = new IW5Admin();
    public IStatusProtocol Status { get; } = new IW5Status();

    // In game: sequence (4 bytes), connection id (2), then what T4Progress reads.
    public ClientPacket ReadClient(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body))
            return ReadId(packet, 4) is { } sender ? new(ClientPacketKind.Play, sender) : default;

        if (!OutOfBand.TryReadCommand(body, out var name, out var rest)) return default;
        var command = OutOfBand.Printable(name);
        if (NamesPlayer(name)) return rest is [0, ..] && ReadId(rest, 1) is { } id ? new(ClientPacketKind.PlayerData, id, command) : default;
        return new(OutOfBand.Same(name, "getchallenge"u8) ? ClientPacketKind.LoginStart
            : OutOfBand.Same(name, "rcon"u8) ? ClientPacketKind.RemoteControl : ClientPacketKind.Query, Command: command);
    }

    // Statistics, who hears whom, and tests of who could take the match over. The server believes them,
    // and from then on sends that player's packets to wherever this one came from.
    private static bool NamesPlayer(ReadOnlySpan<byte> name) =>
        OutOfBand.Same(name, "stats"u8) || OutOfBand.Same(name, "v"u8) || OutOfBand.Same(name, "ihear"u8) || OutOfBand.Same(name, "icanthear"u8)
        || OutOfBand.Same(name, "mrate"u8) || OutOfBand.Same(name, "mack"u8) || OutOfBand.Same(name, "mhack"u8) || OutOfBand.Same(name, "mtoack"u8) || OutOfBand.Same(name, "mbndres"u8);

    public ServerPacket ReadServer(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body)) return new(ServerPacketKind.Play);
        var name = OutOfBand.Name(body);
        return new(name.SequenceEqual("connectResponse"u8) ? ServerPacketKind.LoginAccepted
            : name.SequenceEqual("loadingnewmap"u8) ? ServerPacketKind.MapChange : ServerPacketKind.Other, OutOfBand.Printable(name));
    }

    // Signed, because that is how the engine stores and reports it.
    private static long? ReadId(ReadOnlySpan<byte> data, int at) =>
        data.Length >= at + 2 ? BinaryPrimitives.ReadInt16LittleEndian(data[at..]) : null;

    public IProgress FollowProgress() => new T4Progress();

    /// <param name="level">The map and game type.</param>
    public byte[] ChangeMap(string level) => OutOfBand.Create($"loadingnewmap\n{level.Replace(' ', '\n')}");

    public byte[] Disconnect() => OutOfBand.Create("disconnect");
}
