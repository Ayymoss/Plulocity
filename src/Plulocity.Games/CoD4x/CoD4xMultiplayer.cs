using System.Buffers.Binary;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.CoD4x;

/// <summary>Call of Duty 4 multiplayer with the CoD4x server and client. Its agent is in <c>src/agents/cod4x</c>.</summary>
public sealed class CoD4xMultiplayer : IGame
{
    /// <summary>In game: sequence (4), connection id (2), map id (4), last message (4), last command (4), settings (4).</summary>
    internal const int Header = 22;

    public string Id => "cod4x";
    public string Name => "Call of Duty 4 (CoD4x)";

    // The game's browser leaves out any server that says more.
    public int ListedSlots => 64;
    public IRegistration NewRegistration() => new CoD4xRegistration();

    public IStatusProtocol Status { get; } = new CoD4xStatus();

    // The second channel has the connection id in the same place.
    public ClientPacket ReadClient(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body))
            return ReadId(packet, 4) is { } sender && !IsForUpdates(packet) ? new(ClientPacketKind.Play, sender) : default;

        if (!OutOfBand.TryReadCommand(body, out var name, out var rest)) return default;
        var command = OutOfBand.Printable(name);
        // Statistics and voice name a player, and the server believes them.
        if (OutOfBand.Same(name, "stats"u8) || OutOfBand.Same(name, "v"u8))
            return rest is [0 or (byte)'\n', ..] && ReadId(rest, 1) is { } id ? new(ClientPacketKind.PlayerData, id, command) : default;
        // Between servers and for the service that updates clients, never from a player.
        if (command.StartsWith("upd", StringComparison.OrdinalIgnoreCase) || OutOfBand.Same(name, "HostMigrationPacket"u8)) return default;
        return new(OutOfBand.Same(name, "getchallenge"u8) ? ClientPacketKind.LoginStart
            : OutOfBand.Same(name, "rcon"u8) ? ClientPacketKind.RemoteControl : ClientPacketKind.Query, Command: command);
    }

    private static bool IsForUpdates(ReadOnlySpan<byte> packet) => BinaryPrimitives.ReadUInt32LittleEndian(packet) == 0xFFFFFFFE;

    public ServerPacket ReadServer(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body)) return new(ServerPacketKind.Play);
        var name = OutOfBand.Name(body);
        return new(name.SequenceEqual("connectResponse"u8) ? ServerPacketKind.LoginAccepted : ServerPacketKind.Other, OutOfBand.Printable(name));
    }

    // From 0 to 65535, unlike in the other games, where half of them are below zero.
    private static long? ReadId(ReadOnlySpan<byte> data, int at) =>
        data.Length >= at + 2 ? BinaryPrimitives.ReadUInt16LittleEndian(data[at..]) : null;

    // Those that Steam has confirmed. CoD4x gives others an id made of what their game says.
    public IdsAre Ids => IdsAre.CheckedForSome;
    private static readonly LoginText LoginText = new(isSigned: false, takesBoth: true); // clients write it as if it were signed
    public ILoginReader NewLoginReader() => LoginText;

    public IProgress FollowProgress() => new CoD4xProgress();

    /// <summary>
    /// Clients pay no attention to this. They take it from a server's numbered text commands, so the
    /// agent of the server they go to sends that. Nothing would do as well, but a packet has to be sent.
    /// </summary>
    public byte[] ChangeMap(string level, string modFolder) => OutOfBand.Create($"loadingnewmap\n{level.Replace(' ', '\n')}");

    // It hangs if its mod changes.
    public bool HasToRejoin(ServerFiles current, ServerFiles target) => !current.Mod.Equals(target.Mod, StringComparison.OrdinalIgnoreCase);

    public byte[] Disconnect() => OutOfBand.Create("disconnect");
}
