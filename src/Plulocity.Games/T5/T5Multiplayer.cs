using System.Buffers.Binary;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.T5;

/// <summary>Black Ops multiplayer, on Plutonium. Its agent is in <c>src/agents/t5</c>.</summary>
/// <remarks>
/// Clients only connect to a listed server, so that is the front door. The servers people
/// play on run with <c>-lan</c> and are not listed.
/// </remarks>
public sealed class T5Multiplayer : IGame
{
    /// <summary>In game: sequence (4), connection id (2), map id (1), last message (4), last command (4).</summary>
    private const int Header = 15;

    public string Id => "t5mp";
    public string Name => "Black Ops multiplayer";

    // With more, creating the session fails and nobody can join.
    public int ListedSlots => 18;

    public IStatusProtocol Status { get; } = new T5Status();
    public IAdminProtocol Admin { get; } = new T5Admin();

    public IEnvelope NewEnvelope() => new T5Envelope();
    public IEnvelope? RestoreEnvelope(ReadOnlySpan<byte> state) => T5Envelope.Restore(state);

    public ClientPacket ReadClient(ReadOnlySpan<byte> packet)
    {
        // A header with nothing after it crashes the server.
        if (!OutOfBand.Is(packet, out var body))
            return packet.Length > Header ? new(ClientPacketKind.Play, ReadId(packet, 4)) : default;

        if (!OutOfBand.TryReadCommand(body, out var name, out var rest)) return default;
        var command = OutOfBand.Printable(name);
        // Statistics, voice and answers to the server's challenge name a player. The server believes
        // them, and from then on sends that player's packets to wherever this one came from.
        if (OutOfBand.Same(name, "stats"u8) || OutOfBand.Same(name, "v"u8) || OutOfBand.Same(name, "dwcr"u8))
            return rest is [0, ..] && ReadId(rest, 1) is { } id ? new(ClientPacketKind.PlayerData, id, command) : default;
        return new(OutOfBand.Same(name, "getchallenge"u8) ? ClientPacketKind.LoginStart
            : OutOfBand.Same(name, "rcon"u8) ? ClientPacketKind.RemoteControl : ClientPacketKind.Query, Command: command);
    }

    public ServerPacket ReadServer(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body)) return new(ServerPacketKind.Play);
        var name = OutOfBand.Name(body);
        return new(name.SequenceEqual("connectResponse"u8) ? ServerPacketKind.LoginAccepted : ServerPacketKind.Other, OutOfBand.Printable(name));
    }

    // Signed, because that is how the engine stores and reports it.
    private static long? ReadId(ReadOnlySpan<byte> data, int at) =>
        data.Length >= at + 2 ? BinaryPrimitives.ReadInt16LittleEndian(data[at..]) : null;

    public IProgress FollowProgress() => new T5Progress();

    /// <param name="level">The map and game type.</param>
    public byte[] ChangeMap(string level) => OutOfBand.Create($"loadingnewmap\n{level.Replace(' ', '\n')}");

    public byte[] Disconnect() => OutOfBand.Create("disconnect");
}
