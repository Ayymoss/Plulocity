using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Plulocity.Core.Games;
using Plulocity.Games.Plutonium.T4;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.IW5;

/// <summary>The packets of Infinity Ward's branch of the engine, from Modern Warfare 2 on.</summary>
/// <remarks>
/// In the game they are World at War's. Only what is scrambled into them differs, which the proxy
/// does not look at.
/// </remarks>
public abstract class InfinityWardGame : IGame
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract int ListedSlots { get; }
    public virtual IRegistration? NewRegistration() => null;
    public virtual IAnnouncement? Announcement => null;
    public virtual bool TrustsLoopback => false;
    public abstract IStatusProtocol Status { get; }
    public virtual bool ClientsFetchMaps => false;
    public virtual bool ClientsFetchMods => false;
    public virtual Regex? Downloads => null;
    public virtual ILogins? Logins => null;

    // In game: sequence (4 bytes), connection id (2), then what T4Progress reads.
    public ClientPacket ReadClient(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body))
            return ReadId(packet, 4) is { } sender ? new(ClientPacketKind.Play, sender) : default;

        if (!OutOfBand.TryReadCommand(body, out var name, out var rest)) return default;
        var command = OutOfBand.Printable(name);
        if (NamesPlayer(name)) return rest is [0, ..] && ReadId(rest, 1) is { } id ? new(ClientPacketKind.PlayerData, id, command) : default;
        return new(OutOfBand.Same(name, "getchallenge"u8) ? ClientPacketKind.LoginStart
            : AsksToJoin(name) ? ClientPacketKind.BeforeLogin
            : OutOfBand.Same(name, "rcon"u8) ? ClientPacketKind.RemoteControl : ClientPacketKind.Query, Command: command);
    }

    /// <summary>True for what clients ask a server that they are about to join, and what it hears decides which mod they load.</summary>
    private protected virtual bool AsksToJoin(ReadOnlySpan<byte> name) => false;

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

    public abstract ILoginReader NewLoginReader();

    public IProgress FollowProgress() => new T4Progress();

    /// <param name="level">The map and game type.</param>
    /// <param name="modFolder">Not said. Clients find out.</param>
    public virtual byte[] ChangeMap(string level, string modFolder) => OutOfBand.Create($"loadingnewmap\n{level.Replace(' ', '\n')}");

    public virtual byte[]? Rejoin(string level, string modFolder) => null;

    public byte[] Disconnect() => OutOfBand.Create("disconnect");
}
