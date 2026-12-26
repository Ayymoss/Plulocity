using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using Plulocity.Core.Games;

namespace Plulocity.Games.Quake3;

/// <summary>What the server queries of all these games have in common.</summary>
internal abstract class OutOfBandStatus(params IReadOnlyList<string> queries) : IStatusProtocol
{
    private const int LongestText = 128;
    // Without what separates words, commands, or the fields of an answer.
    private static readonly SearchValues<byte> TextCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-+=.,:/|!?#*()[]{}<>~^&@"u8);

    public IReadOnlyList<string> PublicQueries => queries;

    public abstract ReadOnlyMemory<byte> Query { get; }
    public abstract ServerStatus? Read(ReadOnlySpan<byte> reply);
    public abstract ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status);

    public byte[] Ask(string query, string text) => OutOfBand.Create($"{query} {text}");

    public bool TryReadPublic(ReadOnlySpan<byte> packet, [NotNullWhen(true)] out string? query, out ReadOnlySpan<byte> text)
    {
        query = null;
        text = default;
        if (!OutOfBand.Is(packet, out var body)) return false;
        foreach (var known in queries)
            if (body.Length >= known.Length && System.Text.Ascii.EqualsIgnoreCase(body[..known.Length], known) && OutOfBand.Name(body[known.Length..]).IsEmpty) query = known;
        if (query is null) return false;
        var rest = body[query.Length..].Trim(" \n\r\t\0\""u8);
        if (rest.Length <= LongestText && !rest.ContainsAnyExcept(TextCharacters)) text = rest;
        return true;
    }
}
