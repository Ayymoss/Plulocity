using System.Buffers.Binary;
using Plulocity.Core.Games;
using Plulocity.Games.Plutonium.IW5;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.BOIII;

/// <summary>Black Ops III multiplayer with Ezz BOIII. Its agent is in <c>src/agents/boiii</c>.</summary>
/// <remarks>
/// Packets start with a byte for which of a computer's players they are from and for, which BOIII
/// leaves out of some that carry a text command. In the game they name both sides by account.
/// </remarks>
public sealed class BOIIIMultiplayer : IGame
{
    /// <summary>What comes after the first byte in the game.</summary>
    internal const byte Message = 0xE0;

    /// <summary>First byte, kind (1), receiver (8), sender (8).</summary>
    internal const int Header = 18;

    // From a server to the only player on a computer.
    private const byte ToClient = 0x04;

    public string Id => "boiii";
    public string Name => "Black Ops III (Ezz BOIII)";

    // Its server list may take more, which was not tried.
    public int ListedSlots => 64;

    /// <summary>From the Steam Workshop, or where the server says.</summary>
    public bool ClientsFetchMaps => true;

    public IStatusProtocol Status { get; } = new BOIIIStatus();
    public IAnnouncement? Announcement { get; } = new EzzMasters();

    /// <summary>
    /// Clients want to join the server's lobby, for the list of players on the loading screen. That lobby has the
    /// server's own name, while all servers of a network share one, so it cannot work. This tells them to go straight on.
    /// </summary>
    public bool TryAnswer(ReadOnlySpan<byte> packet, out ReadOnlyMemory<byte> answer)
    {
        answer = default;
        if (!IsText(packet, out var body) || !OutOfBand.Same(OutOfBand.Name(body), "lobbyJoin"u8)) return false;
        if (body["lobbyJoin".Length..] is [_, .. var rest] && rest.StartsWith("match "u8)) answer = GoOn;
        return true;
    }

    private static readonly byte[] GoOn = OutOfBand.Create("lobbyGame match");

    public ClientPacket ReadClient(ReadOnlySpan<byte> packet)
    {
        if (!IsText(packet, out var body))
            return packet.Length > Header && packet[1] == Message && AreSound(packet[Header..]) ? new(ClientPacketKind.Play, ReadAccount(packet, 10)) : default;

        if (!OutOfBand.TryReadCommand(body, out var name, out var rest)) return default;
        var command = OutOfBand.Printable(name);
        // Only clients that join through a lobby send this.
        if (OutOfBand.Same(name, "cfl"u8)) return rest.Length >= 9 ? new(ClientPacketKind.PlayerData, ReadAccount(rest, 1), command) : default;
        return new(OutOfBand.Same(name, "getchallenge"u8) ? ClientPacketKind.LoginStart
            : OutOfBand.Same(name, "rcon"u8) ? ClientPacketKind.RemoteControl : ClientPacketKind.Query, Command: command);
    }

    public IdsAre Ids => IdsAre.Claimed;
    public ILoginReader NewLoginReader() => new BOIIILogin();

    public ServerPacket ReadServer(ReadOnlySpan<byte> packet)
    {
        if (!IsText(packet, out var body)) return new(ServerPacketKind.Play);
        var name = OutOfBand.Name(body);
        return new(name.SequenceEqual("connectResponse"u8) ? ServerPacketKind.LoginAccepted
            : name.SequenceEqual("loadingnewmap"u8) ? ServerPacketKind.MapChange : ServerPacketKind.Other, OutOfBand.Printable(name));
    }

    private static bool IsText(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> body) =>
        OutOfBand.Is(packet, out body) || (packet.Length > 1 && OutOfBand.Is(packet[1..], out body));

    // Records follow each other to the end of the packet. A server crashes on a message from the game that
    // ends right after its own header: map id (1), last message (4), last command (4).
    private static bool AreSound(ReadOnlySpan<byte> records)
    {
        while (!records.IsEmpty)
        {
            var (kind, channel) = (records[0] >> 6, records[0] & BOIIIProgress.Channel);
            var length = kind switch { 3 => 5, 2 => 21, _ => BOIIIProgress.PieceHeader };
            if (records.Length < length) return false;
            if (kind < 2)
            {
                var (piece, of, content) = (records[7], records[8], BinaryPrimitives.ReadUInt16LittleEndian(records[9..]));
                if (piece >= of || (channel == BOIIIProgress.FromClientChannel && piece == 0 && content < 10)) return false;
                length += content;
                if (records.Length < length) return false;
            }
            records = records[length..];
        }
        return true;
    }

    private static long ReadAccount(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt64LittleEndian(data[at..]);

    public IProgress FollowProgress() => new BOIIIProgress();

    /// <param name="level">The map and game type.</param>
    /// <param name="modFolder">Not said. Clients find out.</param>
    public byte[] ChangeMap(string level, string modFolder) => [ToClient, .. OutOfBand.Create($"loadingnewmap\n{level.Replace(' ', '\n')}")];

    public byte[] Disconnect() => [ToClient, .. OutOfBand.Create("disconnect")];
}
