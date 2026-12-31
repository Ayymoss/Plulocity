using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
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

    private sealed class Asked(Action<Result> answer)
    {
        public Action<Result> Answer => answer;
        public long At { get; } = Stopwatch.GetTimestamp();
        public long Size { get; set; }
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
    public async Task<ulong> AskAsync(string type, ByteString body, Action<Result?> answer, CancellationToken ct)
    {
        var request = Interlocked.Increment(ref _lastRequest);
        _asked[request] = new(answer);
        try { await SendAsync(new Envelope { Kind = Kind.Command, Request = request, Type = type, Body = body }, ct); }
        catch when (_asked.TryRemove(request, out _)) { throw; }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { } // it has been told already that the connection ended
        return request;
    }

    /// <summary>Whoever reads or waits finds that the connection has ended.</summary>
    public void HangUp() => _tcp.Close();

    // The longest there is, what is known of a player, takes less than one. Empty pieces take room as well.
    private const int LongestAnswer = 16 << 20, PieceCosts = 128;

    public void Forget(ulong request) => _asked.TryRemove(request, out _);

    /// <summary>Hands a result to who asked, and takes note of how long it took if it is of a sign of life.</summary>
    public void TakeAnswer(Envelope message)
    {
        if (message.Request == 0) return;
        if (message.Kind == Kind.Alive)
        {
            if (!_asked.TryRemove(message.Request, out var sign)) return;
            var took = Stopwatch.GetElapsedTime(sign.At);
            Delay = Delay == TimeSpan.Zero || took < Delay ? took : Delay + (took - Delay) / 4;
            return;
        }
        if (message.Kind != Kind.Result) return;
        var result = Result.Parser.ParseFrom(message.Body);
        // Its pieces are kept until the last one is there.
        if (result.More && _asked.TryGetValue(message.Request, out var growing) && (growing.Size += message.Body.Length + PieceCosts) > LongestAnswer)
            throw new EndlessAnswerException($"an answer of its is longer than {LongestAnswer >> 20} MB");
        if (result.More ? _asked.TryGetValue(message.Request, out var asked) : _asked.TryRemove(message.Request, out asked)) asked.Answer(result);
    }

    /// <summary>Tells the other side now and then that this one is there, and learns how far away it is.</summary>
    public async Task SaySignsOfLifeAsync(CancellationToken ct)
    {
        var request = 0UL;
        while (true)
        {
            _asked.TryRemove(request, out _);
            request = Interlocked.Increment(ref _lastRequest);
            _asked[request] = new(_ => { });
            await SendAsync(new Envelope { Kind = Kind.Alive, Request = request, Body = new Alive().ToByteString() }, ct);
            await Task.Delay(SignOfLife, ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await _stream.DisposeAsync(); }
        catch (Exception e) when (e is IOException or SocketException or InvalidOperationException) { }
        _tcp.Dispose();
        foreach (var (request, asked) in _asked) if (_asked.TryRemove(request, out _)) asked.Answer(null!);
    }
}

/// <summary>They went on and on.</summary>
internal sealed class EndlessAnswerException(string message) : IOException(message);

/// <summary>They hung up as soon as they had seen who this proxy is, as whoever does not know it does.</summary>
internal sealed class KeyRefusedException(string message) : IOException(message);
