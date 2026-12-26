using System.Buffers.Binary;
using System.Text;

namespace Plulocity.Core.Networking;

/// <summary>
/// Raw packet log for protocol work, if configured. Holds login material, so treat files as secret.
/// Record: int64 unix ms, int32 session, byte direction ('C'/'S'), byte name length, name, int32 length, data.
/// </summary>
internal sealed class PacketCapture : IDisposable
{
    private readonly FileStream? _file;
    private readonly Lock _lock = new();

    public PacketCapture(NetworkConfig config)
    {
        if (string.IsNullOrEmpty(config.Capture)) return;
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.Read };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        _file = new FileStream(config.Capture, options);
    }

    public void Write(int session, char direction, string server, ReadOnlySpan<byte> data)
    {
        if (_file is null) return;
        var name = Encoding.UTF8.GetBytes(server);
        Span<byte> head = stackalloc byte[14], length = stackalloc byte[4];
        BinaryPrimitives.WriteInt64LittleEndian(head, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        BinaryPrimitives.WriteInt32LittleEndian(head[8..], session);
        head[12] = (byte)direction;
        head[13] = (byte)name.Length;
        BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
        lock (_lock)
        {
            _file.Write(head);
            _file.Write(name);
            _file.Write(length);
            _file.Write(data);
            _file.Flush();
        }
    }

    public void Dispose() => _file?.Dispose();
}
