using System.Buffers.Binary;
using System.Net;

namespace Plulocity.Core.Networking;

internal static class SocketAddresses
{
    extension(SocketAddress address)
    {
        /// <summary>The IPv4 address without the port, for comparing.</summary>
        public uint Host => BinaryPrimitives.ReadUInt32BigEndian(address.Buffer.Span[4..]);

        /// <summary>The IPv4 address and port, for comparing.</summary>
        public ulong HostAndPort => (ulong)address.Host << 16 | BinaryPrimitives.ReadUInt16BigEndian(address.Buffer.Span[2..]);
    }
}
