using System.Buffers.Binary;
using Plulocity.Core.Games;
using Plulocity.Games.Plutonium.T5;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.T6;

/// <summary>What Black Ops II multiplayer and zombies share. In the game it is Black Ops' netcode, but servers take plain traffic, so they need no online server to play.</summary>
public abstract class T6Game : IGame
{
    /// <summary>In game: sequence (4), connection id (2), map id (1), last message (4), last command (4).</summary>
    private const int Header = 15;

    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract int ListedSlots { get; }
    public IStatusProtocol Status { get; } = new T6Status();
    public bool ClientsFetchMods => true;
    public ILogins Logins { get; } = new PlutoniumLogins();

    public ClientPacket ReadClient(ReadOnlySpan<byte> packet)
    {
        // A header with nothing after it makes the server read far past the end.
        if (!OutOfBand.Is(packet, out var body))
            return packet.Length > Header ? new(ClientPacketKind.Play, ReadId(packet, 4)) : default;

        if (!OutOfBand.TryReadCommand(body, out var name, out var rest)) return default;
        var command = OutOfBand.Printable(name);
        // Statistics and voice name a player. The server believes them, and from then on sends
        // that player's packets to wherever this one came from.
        if (OutOfBand.Same(name, "stats"u8) || OutOfBand.Same(name, "v"u8))
            return rest is [0, ..] && ReadId(rest, 1) is { } id ? new(ClientPacketKind.PlayerData, id, command) : default;
        return new(OutOfBand.Same(name, "getchallenge"u8) ? ClientPacketKind.LoginStart
            : OtherMod.IsQuestion(name) ? ClientPacketKind.BeforeLogin
            : OutOfBand.Same(name, "rcon"u8) ? ClientPacketKind.RemoteControl : ClientPacketKind.Query, Command: command);
    }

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

    // The browser shows zombies maps by where on them people start, which is the last thing the server says of its level.
    public IRegistration NewRegistration() => new PlutoniumRegistration(e => $"\\rounds\\{e.Round ?? 0}\\aimassist\\1\\dof\\0" + (e.More.Split(' ')[^1] is { Length: > 0 } place ? $"\\loc\\{place}" : ""));

    private static readonly LoginText LoginText = new(isSigned: true);
    public ILoginReader NewLoginReader() => LoginText;

    public IProgress FollowProgress() => new T5Progress();

    /// <param name="level">The map and game type.</param>
    /// <param name="modFolder">Not said. Clients find out.</param>
    public byte[] ChangeMap(string level, string modFolder) => OutOfBand.Create($"loadingnewmap\n{level.Replace(' ', '\n')}");

    public string PlayersMod(string modFolder) => OtherMod.PlayersMod(modFolder);

    public byte[]? Rejoin(string level, string modFolder) => ChangeMap(OtherMod.Level(level), modFolder);

    public byte[] Disconnect() => OutOfBand.Create("disconnect");
}
