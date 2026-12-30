namespace Plulocity.Games.Activision;

/// <summary>
/// The packing of <c>connect</c> in Call of Duty and United Offensive, which is Quake III's: Huffman codes that follow from what
/// has come so far.
/// </summary>
internal static class PackedLogin
{
    // Longer than any login. Whoever sends more is not a game.
    private const int Longest = 1024;

    private sealed class Node { public Node? Parent, Left, Right; public int Weight; public byte Symbol; }

    /// <summary>Null if it is cut off or far too long.</summary>
    public static byte[]? Unpack(ReadOnlySpan<byte> packed)
    {
        if (packed.Length < 3) return null;
        var length = packed[0] << 8 | packed[1];
        if (length is 0 or > Longest) return null;
        var unseen = new Node(); // stands for every byte that has not come yet
        var root = unseen;
        List<Node> byWeight = [unseen];
        var known = new Node?[256];
        var result = new byte[length];
        var at = 16;
        for (var i = 0; i < length; i++)
        {
            var node = root;
            while (node.Left is not null)
            {
                if (at >= packed.Length * 8) return null;
                node = (Bit(packed, at++) ? node.Right : node.Left)!;
            }
            var symbol = node.Symbol;
            if (node == unseen)
            {
                if (at + 8 > packed.Length * 8) return null;
                symbol = 0;
                for (var bit = 0; bit < 8; bit++) symbol = (byte)(symbol << 1 | (Bit(packed, at++) ? 1 : 0));
            }
            result[i] = symbol;
            if (known[symbol] is { } seen) Increment(seen);
            else
            {
                var leaf = known[symbol] = new Node { Symbol = symbol, Weight = 1 };
                var inner = new Node { Weight = 1, Left = unseen, Right = leaf, Parent = unseen.Parent };
                Replace(unseen.Parent, unseen, inner);
                unseen.Parent = leaf.Parent = inner;
                byWeight.InsertRange(1, [leaf, inner]);
                Increment(inner.Parent);
            }
        }
        return result;

        void Replace(Node? parent, Node old, Node by)
        {
            if (parent is null) root = by;
            else if (parent.Left == old) parent.Left = by;
            else parent.Right = by;
        }

        void Increment(Node? node)
        {
            if (node is null) return;
            var place = byWeight.IndexOf(node);
            var last = place;
            while (last + 1 < byWeight.Count && byWeight[last + 1].Weight == node.Weight) last++;
            if (last != place)
            {
                var other = byWeight[last];
                if (other != node.Parent)
                {
                    var (parent, others) = (node.Parent, other.Parent);
                    // Both at once, as they can have the same parent.
                    var (isLeft, isOtherLeft) = (parent?.Left == node, others?.Left == other);
                    if (parent is null) root = other; else if (isLeft) parent.Left = other; else parent.Right = other;
                    if (others is null) root = node; else if (isOtherLeft) others.Left = node; else others.Right = node;
                    (node.Parent, other.Parent) = (others, parent);
                }
                (byWeight[place], byWeight[last]) = (other, node);
            }
            node.Weight++;
            if (node.Parent is not { } above) return;
            Increment(above);
            place = byWeight.IndexOf(node);
            if (place > 0 && byWeight[place - 1] == node.Parent) (byWeight[place - 1], byWeight[place]) = (byWeight[place], byWeight[place - 1]);
        }
    }

    private static bool Bit(ReadOnlySpan<byte> packed, int at) => (packed[at >> 3] >> (at & 7) & 1) != 0;
}
