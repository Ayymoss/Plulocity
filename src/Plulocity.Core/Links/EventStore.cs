using System.Diagnostics;
using Plulocity.Contract;

namespace Plulocity.Core.Links;

/// <summary>
/// What happened on one server, or at the proxy itself, for tools that were away for a while. As its agent numbered it:
/// nothing is added, held back or changed.
/// </summary>
internal sealed class EventStore(string server)
{
    private static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(10);
    private const int Most = 4 * 1024 * 1024;

    private readonly record struct Item(uint Start, ulong Number, long At, byte[] Packed);

    private readonly Lock _lock = new();
    private readonly List<Item> _items = []; // those before _first are gone, and tidied up now and then
    private int _first, _size;
    private ulong _removed; // how many were taken out of the list, so that a place in here can be told

    /// <summary>Called when there is something new.</summary>
    public event Action? Changed;

    /// <summary>The last one there is.</summary>
    public (uint Start, ulong Number) Last { get; private set; }

    /// <summary>Takes an event, unless it has been here before. It goes to tools with the server's name.</summary>
    public bool Add(Envelope message)
    {
        lock (_lock)
        {
            if (message.Start == Last.Start && message.Sequence <= Last.Number) return false;
            Last = (message.Start, message.Sequence);
            message.Server = server;
            var packed = Lane.Pack(message);
            _items.Add(new(message.Start, message.Sequence, Stopwatch.GetTimestamp(), packed));
            _size += packed.Length;
            for (; _first < _items.Count - 1 && (_size > Most || Stopwatch.GetElapsedTime(_items[_first].At) > KeptFor); _first++)
            {
                _size -= _items[_first].Packed.Length;
                _items[_first] = default;
            }
            if (_first > 1024 && _first > _items.Count / 2)
            {
                _items.RemoveRange(0, _first);
                (_removed, _first) = (_removed + (ulong)_first, 0);
            }
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>The place after an event that a tool has seen. Of one that nobody knows here any more, the oldest there is.</summary>
    public ulong After(uint start, ulong number)
    {
        lock (_lock)
        {
            var known = Last.Start == start && start != 0;
            for (var i = _first; i < _items.Count; i++)
            {
                if (_items[i].Start == start)
                {
                    if (_items[i].Number > number) return _removed + (ulong)i;
                    known = true;
                }
                else if (known && Last.Start != start) return _removed + (ulong)i; // the game has started again since
            }
            return _removed + (ulong)(known ? _items.Count : _first);
        }
    }

    public ulong End { get { lock (_lock) return _removed + (ulong)_items.Count; } }

    /// <summary>
    /// The next ones from a place on, up to a limit in bytes, and which place comes after them. Without those that a tool
    /// has seen: just after the proxy has started, it can be back before the agent has told again what happened.
    /// </summary>
    public (ulong Next, (uint Start, ulong Number) Last) Take(ulong place, (uint Start, ulong Number) seen, List<byte[]> to, int limit)
    {
        var last = default((uint, ulong));
        lock (_lock)
        {
            var i = place < _removed + (ulong)_first ? _first : (int)(place - _removed);
            for (var size = 0; i < _items.Count && size < limit; i++)
            {
                if (_items[i].Start == seen.Start && _items[i].Number <= seen.Number) continue;
                to.Add(_items[i].Packed);
                size += _items[i].Packed.Length;
                last = (_items[i].Start, _items[i].Number);
            }
            place = _removed + (ulong)i;
        }
        return (place, last);
    }
}
