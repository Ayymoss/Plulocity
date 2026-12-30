using System.Buffers.Binary;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.T4;

/// <summary>What World at War multiplayer and zombies share, which is nearly everything: they are two builds of one engine.</summary>
public abstract class T4Game : IGame
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract int ListedSlots { get; }
    public IStatusProtocol Status { get; } = new Quake3Status();
    public bool ClientsFetchMods => true;
    public ILogins Logins { get; } = new PlutoniumLogins();

    // In game: sequence (4 bytes), connection id (2), then what T4Progress reads.
    public ClientPacket ReadClient(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body))
            return ReadId(packet, 4) is { } sender ? new(ClientPacketKind.Play, sender) : default;

        if (!OutOfBand.TryReadCommand(body, out var name, out var rest)) return default;
        var command = OutOfBand.Printable(name);
        // Statistics and voice name a player, and the server believes them.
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

    // The round, which is 0 where there are none, and that there is aim assist, for the browser.
    public IRegistration NewRegistration() => new PlutoniumRegistration(e => $"\\rounds\\{e.Round ?? (e.PlayedMode == "zom" ? 1 : 0)}\\aimassist\\1", takesAnyMode: ShowsAnyMode);
    private protected abstract bool ShowsAnyMode { get; }

    private static readonly LoginText LoginText = new(isSigned: true);
    public ILoginReader NewLoginReader() => LoginText;

    public IProgress FollowProgress() => new T4Progress();

    /// <param name="level">The map and game type.</param>
    /// <param name="modFolder">Not said. Clients find out.</param>
    public byte[] ChangeMap(string level, string modFolder) => OutOfBand.Create($"loadingnewmap\n{level.Replace(' ', '\n')}");

    public string PlayersMod(string modFolder) => OtherMod.PlayersMod(modFolder);

    public byte[]? Rejoin(string level, string modFolder) => ChangeMap(OtherMod.Level(level), modFolder);

    public byte[] Disconnect() => OutOfBand.Create("disconnect");
}
