using System.Collections;
using System.Collections.Immutable;
using Plulocity.Api;

namespace Plulocity.Core.Plugins;

/// <summary>
/// What plugins have added, in the order they asked for. Then by their names, which is how they start, so that reloading one
/// changes nothing.
/// </summary>
internal sealed class Ordered<T> : IEnumerable<T> where T : class
{
    private sealed record Item(string Plugin, HandlerOrder Order, T Value)
    {
        public bool IsAfter(Item other) => Order != other.Order ? Order > other.Order : string.Compare(Plugin, other.Plugin, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private ImmutableList<Item> _items = [];

    /// <summary>Dispose the result to remove it.</summary>
    public IDisposable Add(string plugin, HandlerOrder order, T value)
    {
        if (!Enum.IsDefined(order)) throw new ArgumentOutOfRangeException(nameof(order));
        var item = new Item(plugin, order, value);
        ImmutableInterlocked.Update(ref _items, all => all.Insert(all.FindLastIndex(item.IsAfter) + 1, item));
        return new Subscription(() => ImmutableInterlocked.Update(ref _items, all => all.RemoveAll(i => ReferenceEquals(i, item))));
    }

    public IEnumerator<T> GetEnumerator()
    {
        foreach (var item in _items) yield return item.Value;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
