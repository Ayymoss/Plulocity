using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.IW5;

/// <summary>The <c>getinfo</c> query, which is the only one Modern Warfare 3 answers.</summary>
internal sealed class IW5Status() : OutOfBandStatus("getinfo")
{
    private readonly Quake3Status _status = new();

    public override ReadOnlyMemory<byte> Query { get; } = OutOfBand.Create("getinfo x");

    /// <summary>Always null, because the players are not in it.</summary>
    public override ServerStatus? Read(ReadOnlySpan<byte> reply) => null;

    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status) => _status.Replace(packet, status);
}
