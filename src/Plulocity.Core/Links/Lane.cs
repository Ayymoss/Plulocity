using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Plulocity.Contract;

namespace Plulocity.Core.Links;

/// <summary>One lasting, encrypted connection, on which either side sends messages. See src/contract/link.proto.</summary>
internal sealed class Lane : IAsyncDisposable
{
    /// <summary>Raised when something changes in link.proto that older ones cannot cope with. What is only new does not count.</summary>
    public const uint ContractVersion = 1;

    /// <summary>What to say about someone who speaks another version of link.proto. Null if it is this one.</summary>
    public static string? OtherVersion(Hello hello) => hello.Version == ContractVersion ? null
        : $"it speaks version {hello.Version} of the link and this proxy version {ContractVersion}, so some things may not work. Update {(hello.Version < ContractVersion ? "it" : "the proxy")}";

    /// <summary>How long either side may be silent before the other hangs up, and how long a message may be. In link.proto too, and in the agents.</summary>
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(15);
    private const int LongestMessage = 1 << 20, LongestHello = 1 << 16; // strangers can send that
    private static readonly TimeSpan SignOfLife = TimeSpan.FromSeconds(3);

    private readonly TcpClient _tcp;
    private readonly SslStream _stream;
    private readonly SemaphoreSlim _sending = new(1);
    private readonly ConcurrentDictionary<ulong, Asked> _asked = new();
    private readonly byte[] _head = new byte[4];
    private ulong _lastRequest;

    private sealed class Asked(Action<Result> answer, int most)
    {
        public Action<Result> Answer => answer;
        public int Most => most;
        public long At { get; } = Stopwatch.GetTimestamp();
        public long Size { get; set; }  // under a lock on this, as the next one
        public bool IsOver { get; set; }
    }

    private Lane(TcpClient tcp, SslStream stream) => (_tcp, _stream) = (tcp, stream);

    /// <summary>
    /// Shows the other side who this proxy is, and takes the first message. Whoever connected to whom, the proxy has the
    /// TLS server's part.
    /// </summary>
    /// <exception cref="IOException">They hung up or do not speak TLS.</exception>
    public static async Task<(Lane Lane, Hello Hello)> BeginAsync(TcpClient tcp, ProxyKey key, CancellationToken ct)
    {
        tcp.NoDelay = true;
        var stream = new SslStream(tcp.GetStream());
        var lane = new Lane(tcp, stream);
        try
        {
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = key.Certificate,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificateRequired = false,
            }, ct);
            Envelope? first;
            try { first = await lane.ReadAsync(ct, LongestHello) ?? throw new IOException("they hung up"); }
            catch (IOException e) { throw new KeyRefusedException(e.Message); }
            return first is { Kind: Kind.Hello } ? (lane, Hello.Parser.ParseFrom(first.Body)) : throw new IOException("they did not say who they are");
        }
        catch (Exception e)
        {
            await lane.DisposeAsync();
            if (e is AuthenticationException) throw new KeyRefusedException(e.Message);
            if (e is InvalidProtocolBufferException) throw new IOException(e.Message, e);
            throw;
        }
    }

    public static bool IsSame(string given, string expected) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));

    /// <summary>How long a message takes there and back, as far as is known.</summary>
    public TimeSpan Delay { get; private set; }

    /// <summary>Null once they have hung up.</summary>
    public async Task<Envelope?> ReadAsync(CancellationToken ct, int longest = LongestMessage)
    {
        try { await _stream.ReadExactlyAsync(_head, ct); }
        catch (EndOfStreamException) { return null; }
        var size = BinaryPrimitives.ReadUInt32LittleEndian(_head);
        if (size > longest) throw new IOException("a message that is too long");
        var message = new byte[size];
        await _stream.ReadExactlyAsync(message, ct);
        try { return Envelope.Parser.ParseFrom(message); }
        catch (InvalidProtocolBufferException e) { throw new IOException("a message that cannot be read", e); }
    }

    public Task SendAsync(Envelope message, CancellationToken ct) => SendAsync([Pack(message)], ct);

    /// <summary>A message as it goes out.</summary>
    public static byte[] Pack(Envelope message)
    {
        var size = message.CalculateSize();
        var bytes = new byte[4 + size];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, size);
        message.WriteTo(bytes.AsSpan(4));
        return bytes;
    }

    /// <param name="packed">From <see cref="Pack"/>.</param>
    /// <param name="ct">Gives up. Not in the middle, or the next message could not be told from the rest of this one.</param>
    public async Task SendAsync(IReadOnlyList<byte[]> packed, CancellationToken ct)
    {
        await _sending.WaitAsync(ct);
        try
        {
            using var limit = new CancellationTokenSource(Silence);
            try
            {
                foreach (var message in packed) await _stream.WriteAsync(message, limit.Token);
                await _stream.FlushAsync(limit.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { _tcp.Close(); throw new IOException("they do not read what they are sent", e); }
        }
        finally { _sending.Release(); }
    }

    /// <summary>Sends a command. The answer is called for every piece of the result, and with null if the connection ends before the last.</summary>
    public async Task<ulong> AskAsync(string type, ByteString body, Action<Result?> answer, CancellationToken ct, int most = ShortAnswer)
    {
        var request = Interlocked.Increment(ref _lastRequest);
        _asked[request] = new(answer, most);
        try { await SendAsync(new Envelope { Kind = Kind.Command, Request = request, Type = type, Body = body }, ct); }
        catch when (TryEnd(request, out _)) { throw; }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { } // it has been told already that the connection ended
        return request;
    }

    /// <summary>Whoever reads or waits finds that the connection has ended.</summary>
    public void HangUp() => _tcp.Close();

    /// <summary>How long an answer may be, in all its pieces: one that says how it went, what a game prints, and all that is known of a player.</summary>
    public const int ShortAnswer = 64 << 10, PrintedAnswer = 4 << 20, LongAnswer = 16 << 20;

    // Of all that are not complete. Empty pieces take room as well.
    private const int MostOpen = 24 << 20, PieceCosts = 128;
    private long _open;

    // Whoever is slow to say that they are there would have the proxy wait for ever longer.
    private static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(2);

    private bool TryEnd(ulong request, [NotNullWhen(true)] out Asked? asked)
    {
        if (!_asked.TryRemove(request, out asked)) return false;
        lock (asked)
        {
            asked.IsOver = true;
            Interlocked.Add(ref _open, -asked.Size);
        }
        return true;
    }

    public void Forget(ulong request) => TryEnd(request, out _);

    /// <summary>Hands a result to who asked, and takes note of how long it took if it is of a sign of life.</summary>
    public void TakeAnswer(Envelope message)
    {
        if (message.Request == 0) return;
        if (message.Kind == Kind.Alive)
        {
            if (!TryEnd(message.Request, out var sign)) return;
            var took = Stopwatch.GetElapsedTime(sign.At);
            var now = Delay == TimeSpan.Zero || took < Delay ? took : Delay + (took - Delay) / 4;
            Delay = now < LongestDelay ? now : LongestDelay;
            return;
        }
        if (message.Kind != Kind.Result) return;
        var result = Result.Parser.ParseFrom(message.Body);
        if (!_asked.TryGetValue(message.Request, out var asked)) return;
        // Its pieces are kept until the last one is there.
        long open;
        lock (asked)
        {
            if (asked.IsOver) return;
            var size = message.Body.Length + PieceCosts;
            asked.Size += size;
            open = Interlocked.Add(ref _open, size);
        }
        if (asked.Size > asked.Most) throw new EndlessAnswerException($"an answer of its is longer than {asked.Most >> 10} KB");
        if (open > MostOpen) throw new EndlessAnswerException($"its answers that are not complete take up more than {MostOpen >> 20} MB");
        if (result.More || TryEnd(message.Request, out _)) asked.Answer(result);
    }

    /// <summary>Tells the other side now and then that this one is there, and learns how far away it is.</summary>
    public async Task SaySignsOfLifeAsync(CancellationToken ct)
    {
        var request = 0UL;
        while (true)
        {
            Forget(request);
            request = Interlocked.Increment(ref _lastRequest);
            _asked[request] = new(_ => { }, ShortAnswer);
            await SendAsync(new Envelope { Kind = Kind.Alive, Request = request, Body = new Alive().ToByteString() }, ct);
            await Task.Delay(SignOfLife, ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await _stream.DisposeAsync(); }
        catch (Exception e) when (e is IOException or SocketException or InvalidOperationException) { }
        _tcp.Dispose();
        foreach (var (request, asked) in _asked) if (TryEnd(request, out _)) asked.Answer(null!);
    }
}

/// <summary>They went on and on.</summary>
internal sealed class EndlessAnswerException(string message) : IOException(message);

/// <summary>They hung up as soon as they had seen who this proxy is, as whoever does not know it does.</summary>
internal sealed class KeyRefusedException(string message) : IOException(message);
