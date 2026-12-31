using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Activision;
using Plulocity.Games.BOIII;
using Plulocity.Games.CoD4x;
using Plulocity.Games.IW4x;
using Plulocity.Games.Plutonium.IW5;
using Plulocity.Games.Plutonium.T4;
using Plulocity.Games.Plutonium.T5;
using Plulocity.Games.Plutonium.T6;

// Feeds every game's packet readers damaged packets, and fails if one throws or takes long:
//   dotnet run -c Release --project tests/Fuzz [packets per game] [seed]
var count = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 2_000_000;
var seed = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : Environment.TickCount;
Console.WriteLine($"seed {seed}");
IGame[] games = [new CoD1Multiplayer(), new UnitedOffensive(), new CoD2Multiplayer(), new CoD2xMultiplayer(), new BOIIIMultiplayer(), new CoD4xMultiplayer(), new IW4xMultiplayer(), new IW5Multiplayer(), new T4Multiplayer(), new T4Zombies(), new T5Multiplayer(), new T5Zombies(), new T6Multiplayer(), new T6Zombies()];
var failed = 0;
Parallel.ForEach(games, game => { if (!new Fuzzer(game, new Random(seed)).Run(count)) Interlocked.Increment(ref failed); });
return failed;

internal sealed class Fuzzer(IGame game, Random random)
{
    private static readonly string[] Commands = ["getchallenge", "getchallenge 0 \"a\"", "getchallenge 1a \"b\" 5417", "getchallenge 0 \"010000000000001a\" 01234567890123456789012345678901 \"b\" 5417", "connect \"\\xuid\\1a\\steamid\\0000001a01000000\\bdOnlineUserID\\72057594037927962\\name\\a\\plulocity\\1\\challenge\\1\"", "connect 010000000000001a \"\\xuid\\10000000000001a\\name\\a\\challenge\\1\"", "ipAuthorize", "getinfo", "getstatus", "connect", "connectReq", "moddl_list", "rcon", "stats", "v", "dwcr", "cfl", "ihear", "mrate", "updatecmd", "HostMigrationPacket", "infoResponse\n", "statusResponse\n", "connectResponse", "loadingnewmap", "", "\u0002", "\u0003"];
    private static readonly byte[] Session = [1, 2, 3, 4, 5, 6, 7, 8];
    private static readonly IPEndPoint From = new(IPAddress.Loopback, 28960);
    private static readonly ServerStatus Status = new(64, ["5 50 \"Player\""]);

    private IProgress _progress = game.FollowProgress();
    private readonly ILoginReader _login = game.NewLoginReader();
    private IEnvelope? _envelope = game.NewEnvelope();
    private readonly Dictionary<string, int> _seen = [];

    public bool Run(int count)
    {
        byte[] packet = [];
        var (slowest, slowestLength) = (TimeSpan.Zero, 0);
        for (var i = 0; i < count; i++)
        {
            packet = Create();
            var started = Stopwatch.GetTimestamp();
            try { Read(packet); }
            catch (Exception e)
            {
                Console.WriteLine($"FAIL {game.Id}, {packet.Length} bytes {Convert.ToHexString(packet.AsSpan(0, Math.Min(packet.Length, 200)))}: {e}");
                return false;
            }
            if (i > 10_000 && Stopwatch.GetElapsedTime(started) is var took && took > slowest) (slowest, slowestLength) = (took, packet.Length);
        }
        Console.WriteLine($"PASS {game.Id}: {string.Join(", ", _seen.OrderBy(s => s.Key).Select(s => $"{s.Key} {s.Value}"))}; slowest {slowest.TotalMilliseconds:0.0} ms for {slowestLength} bytes");
        return true;
    }

    private void Note(string what) => _seen[what] = _seen.GetValueOrDefault(what) + 1;

    private void ReadLogin(byte[] packet)
    {
        if (game.Logins is not { } logins) return;
        if (logins.ReadTicket(packet) is not null) Note("ticket");
        if (logins.Describe(packet, 26).Any(c => c is < ' ' or > '~')) throw new InvalidDataException("the form of a login cannot be printed");
        if (logins.Mark(packet, "0123") is not { } marked) return;
        Note("marked");
        // The server must read the same of it as the proxy, and only the proxy's key.
        var (before, after) = (logins.ReadLogin(packet), logins.ReadLogin(marked));
        if (before.IsMalformed != after.IsMalformed || before.Account != after.Account || !before.Name.AsSpan().SequenceEqual(after.Name)) throw new InvalidDataException("the key changed who it is");
        if (Encoding.Latin1.GetString(marked).Split("\\plulocity\\", StringSplitOptions.None)[0].Contains('\\', StringComparison.Ordinal)) throw new InvalidDataException("the proxy's key is not the first");
    }

    private void Read(byte[] packet)
    {
        if (random.Next(500) == 0) (_progress, _envelope) = (game.FollowProgress(), game.NewEnvelope());
        if (_envelope is not null)
        {
            var copy = packet.ToArray();
            var opened = _envelope.FromClient(copy, [Session]);
            Note($"envelope {opened.Kind}");
            if (opened.Kind == EnvelopeKind.Packet) ReadClient(copy.AsSpan(opened.Content));
            _envelope.FromOnlineServer(packet);
            var into = new byte[packet.Length + _envelope.Overhead];
            _envelope.Wrap(packet, into);
            if (_envelope.Save() is { } state && game.RestoreEnvelope(state) is null) throw new InvalidDataException("what was saved could not be restored");
        }
        ReadClient(packet);

        ReadLogin(packet);

        // Nobody can send these but a server. They should do no harm all the same.
        if (game.ReadServer(packet).Kind == ServerPacketKind.Play) _progress.FromServer(packet);
        game.Status.Read(packet);
        game.Status.Replace(packet, Status);
    }

    private void ReadClient(ReadOnlySpan<byte> packet)
    {
        game.Status.TryReadPublic(packet, out _, out _);
        game.Announcement?.TryAnswer(packet, 28960, out _);
        game.TryAnswer(packet, out _);
        var read = game.ReadClient(packet);
        Note(read.Kind.ToString());
        if (read.Kind == ClientPacketKind.Play)
        {
            Note($"goes on {_progress.GoesOn(packet, TimeSpan.FromSeconds(1))}");
            _progress.FromClient(packet);
        }
        if (string.Equals(read.Command, "connect", StringComparison.OrdinalIgnoreCase)) Note($"connect {_login.Read(packet).Kind}");
        if (read.Kind == ClientPacketKind.LoginStart) game.Introduce(packet.ToArray(), From);
        _progress.Describe();
    }

    private byte[] Create()
    {
        var packet = new byte[random.Next(20) switch { 0 => random.Next(65508), < 4 => random.Next(1500), _ => random.Next(64) }];
        if (random.Next(3) > 0) random.NextBytes(packet);
        var into = packet.AsSpan();
        switch (random.Next(8))
        {
            case 0 or 1: // a text command, perhaps after a first byte of its own
                if (random.Next(4) == 0 && into.Length > 0) into = into[1..];
                Put(into, [0xFF, 0xFF, 0xFF, 0xFF, .. Encoding.Latin1.GetBytes(Commands[random.Next(Commands.Length)]), .. random.Next(3) == 0 ? [(byte)0] : random.Next(2) == 0 ? " "u8 : ""u8]);
                break;
            case 2: // text throughout, with what separates its parts
                for (var i = 0; i < into.Length; i++) into[i] = "\\\n; \"\0a1-"u8[random.Next(9)];
                Put(into, [0xFF, 0xFF, 0xFF, 0xFF, .. Encoding.Latin1.GetBytes(Commands[random.Next(Commands.Length)])]);
                break;
            case 3 or 4: // DemonWare's, with lengths around the true one
                Put(into, [(byte)random.Next(1, 8), 2]);
                if (into.Length > 16)
                {
                    into[6..14].Clear();
                    BinaryPrimitives.WriteUInt16LittleEndian(into[14..], (ushort)Math.Max(0, into.Length - 16 + random.Next(-9, 10)));
                    if (random.Next(2) == 0) Put(into[random.Next(into.Length)..], Session);
                }
                break;
            case 5: // Black Ops III's
                Put(into, [0x40, 0xE0]);
                if (into.Length > 29)
                {
                    into[18] = (byte)random.Next(2);
                    (into[25], into[26]) = (0, 1);
                    BinaryPrimitives.WriteUInt16LittleEndian(into[27..], (ushort)Math.Max(0, into.Length - 29 + random.Next(-2, 3)));
                }
                break;
            case 6: // second channels, pieces and other special numbers
                Put(into, [(byte)random.Next(0xF0, 0x100), 0xFF, 0xFF, (byte)random.Next(256)]);
                break;
        }
        return packet;
    }

    private static void Put(Span<byte> into, ReadOnlySpan<byte> data) => data[..Math.Min(data.Length, into.Length)].CopyTo(into);
}
