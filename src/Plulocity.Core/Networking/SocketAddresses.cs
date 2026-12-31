using System.Buffers.Binary;
using System.Net;

namespace Plulocity.Core.Networking;

internal static class SocketAddresses
{
    extension(SocketAddress address)
    {
        /// <summary>The IPv4 address without the port, for comparing.</summary>
        public uint Host => BinaryPrimitives.ReadUInt32BigEndian(address.Buffer.Span[4..]);

        /// <summary>The first three numbers of the IPv4 address. Whoever has one of them has most likely the others as well.</summary>
        public uint Network => address.Host >> 8;

        /// <summary>Whether it is of a network that the internet does not lead to. Not true for this machine itself.</summary>
        public bool IsPrivate => address.Host is var host && (host >> 24 == 10 || host >> 20 == 0xAC1 || host >> 16 == 0xC0A8 || host >> 22 == 0x191);

        /// <summary>The IPv4 address and port, for comparing.</summary>
        public ulong HostAndPort => (ulong)address.Host << 16 | BinaryPrimitives.ReadUInt16BigEndian(address.Buffer.Span[2..]);

        /// <summary>The same in the other form.</summary>
        public IPEndPoint ToEndPoint() => (IPEndPoint)new IPEndPoint(IPAddress.Any, 0).Create(address);
    }
}
