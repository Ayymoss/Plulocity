using System.Buffers.Binary;
using System.Net;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Plutonium.T4;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Activision;

/// <summary>What Call of Duty, United Offensive and Call of Duty 2 share, which is everything here but their names.</summary>
public abstract class EarlyGame : IGame
{
    public abstract string Id { get; }
    public abstract string Name { get; }

    // The most that one of these servers can have.
    public int ListedSlots => 64;
    public abstract IAnnouncement? Announcement { get; }
    public IStatusProtocol Status { get; } = new EarlyStatus();

    public virtual bool HasToRejoin(ServerFiles current, ServerFiles target) => false;

    /// <summary>By what the agents say. One from before they did says nothing, and then servers count as having the same.</summary>
    protected static bool HaveOtherFiles(ServerFiles current, ServerFiles target) => current.Allowed.Length > 0 && target.Allowed.Length > 0 && current.Allowed != target.Allowed;

    /// <summary>Whether players send something made from their key along, which the server has to get.</summary>
    protected virtual bool SendsProof => false;

    // In game: sequence (4 bytes), connection id (2), then what T4Progress reads.
    public ClientPacket ReadClient(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body))
            return packet.Length >= 6 ? new(ClientPacketKind.Play, BinaryPrimitives.ReadUInt16LittleEndian(packet[4..])) : default;

        if (!OutOfBand.TryReadCommand(body, out var name, out var rest)) return default;
        var command = OutOfBand.Printable(name);
        // Only ever from the service that knows whose key is whose. Servers check that too, but by an address that can be forged.
        if (OutOfBand.Same(name, "ipAuthorize"u8)) return default;
        // Voice names a player, and the server believes it. Only Call of Duty 2 has that.
        if (OutOfBand.Same(name, "v"u8))
            return rest.Length >= 3 && rest[0] == 0 ? new(ClientPacketKind.PlayerData, BinaryPrimitives.ReadUInt16LittleEndian(rest[1..]), command) : default;
        return new(IsLogin(name) ? ClientPacketKind.LoginStart
            : OutOfBand.Same(name, "rcon"u8) ? ClientPacketKind.RemoteControl : ClientPacketKind.Query, Command: command);
    }

    private static bool IsLogin(ReadOnlySpan<byte> name) => OutOfBand.Same(name, "getchallenge"u8);

    /// <summary>
    /// The server finds out who a player is by asking the game's makers whose key is in use at their address. It only knows the
    /// proxy's, so its agent takes theirs from here: in place of a 0 that means nothing, or alone in the older games. The
    /// agent only looks at the first word, which is never the player's own.
    /// </summary>
    public ReadOnlyMemory<byte> Introduce(ReadOnlyMemory<byte> login, IPEndPoint from)
    {
        var words = Encoding.Latin1.GetString(login.Span[4..]).Split(' ', 3);
        var address = from.Address.IsIPv4MappedToIPv6 ? from.Address.MapToIPv4() : from.Address;
        return OutOfBand.Create($"getchallenge {address}:{from.Port}{(SendsProof && words.Length > 2 ? $" {words[2]}" : "")}");
    }

    public ServerPacket ReadServer(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body)) return new(ServerPacketKind.Play);
        var name = OutOfBand.Name(body);
        return new(name.SequenceEqual("connectResponse"u8) ? ServerPacketKind.LoginAccepted
            : name.SequenceEqual("loadingnewmap"u8) ? ServerPacketKind.MapChange : ServerPacketKind.Other, OutOfBand.Printable(name));
    }

    public virtual IdsAre Ids => IdsAre.Checked;

    /// <summary>Whether what follows <c>connect</c> is packed.</summary>
    protected virtual bool PacksLogin => false;
    private static readonly LoginText Plain = new(isSigned: false), Packed = new(isSigned: false, unpack: PackedLogin.Unpack);
    public ILoginReader NewLoginReader() => PacksLogin ? Packed : Plain;

    public IProgress FollowProgress() => new T4Progress();

    /// <param name="level">The map and game type.</param>
    /// <param name="modFolder">Not said. Clients find out.</param>
    public byte[] ChangeMap(string level, string modFolder) => OutOfBand.Create($"loadingnewmap\n{level.Replace(' ', '\n')}");

    public byte[] Disconnect() => OutOfBand.Create("disconnect");
}

/// <summary>Call of Duty 1.5, on the game's own server for Linux. Its agent is in <c>src/agents/cod1</c>.</summary>
public sealed class CoD1Multiplayer : EarlyGame
{
    public override string Id => "cod1";
    public override string Name => "Call of Duty";
    protected override bool PacksLogin => true;
    public override IAnnouncement? Announcement { get; } = new ActivisionMasters("COD-1", ("codauthorize.activision.com", 20500), "", ("codmaster.activision.com", 20510));
}

/// <summary>United Offensive 1.51, on the game's own server for Linux. Its agent is in <c>src/agents/coduo</c>.</summary>
public sealed class UnitedOffensive : EarlyGame
{
    public override string Id => "coduo";
    public override string Name => "Call of Duty: United Offensive";
    protected override bool PacksLogin => true;
    public override IAnnouncement? Announcement { get; } = new ActivisionMasters("COD-1", ("coduoauthorize.activision.com", 20600), "", ("coduomaster.activision.com", 20610));
}

/// <summary>Call of Duty 2 1.3, on the game's own server for Linux. Its agent is in <c>src/agents/cod2</c>.</summary>
public sealed class CoD2Multiplayer : EarlyGame
{
    public override string Id => "cod2";
    public override string Name => "Call of Duty 2";
    // With sv_pure, it only starts over with another list of files when it joins.
    public override bool HasToRejoin(ServerFiles current, ServerFiles target) => HaveOtherFiles(current, target);
    protected override bool SendsProof => true;
    public override IAnnouncement? Announcement { get; } = new ActivisionMasters("COD-2", ("cod2master.activision.com", 20700), "\"\"", ("cod2master.activision.com", 20710));
}

/// <summary>
/// Call of Duty 2 with CoD2x on both sides. A game of its own here, as its servers turn away players without it, and
/// moving them there would get around that.
/// </summary>
public sealed class CoD2xMultiplayer : EarlyGame
{
    public override string Id => "cod2x";
    public override IdsAre Ids => IdsAre.Claimed; // made on the player's computer
    public override string Name => "CoD2x";
    public override bool HasToRejoin(ServerFiles current, ServerFiles target) => HaveOtherFiles(current, target);
    protected override bool SendsProof => true;
    public override IAnnouncement? Announcement { get; } = new ActivisionMasters("COD-2", ("cod2master.activision.com", 20700), "\"\"", ("cod2master.activision.com", 20710), ("master.cod2x.me", 20710));
}
