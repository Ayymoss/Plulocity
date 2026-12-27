using System.Collections.Concurrent;

namespace Plulocity.Core.Admin;

/// <summary>
/// The number each player has in the whole network, which stays theirs as they move. The lowest that is free, as tools
/// expect. Also those from before the proxy restarted, so that admin tools do not notice that it did.
/// </summary>
/// <remarks>There can be thousands of players, and every line of every log asks about some. So nothing here looks through all.</remarks>
internal sealed class Slots
{
    internal sealed record Remembered(int Slot, string Name);

    private readonly Lock _lock = new();
    private readonly ConcurrentDictionary<int, Player> _players = new();
    private readonly Dictionary<Player, int> _slots = [];
    // Servers can give several the same id, such as bots.
    private readonly Dictionary<string, SortedSet<int>> _byId = [];
    private readonly Dictionary<string, Remembered> _remembered;
    private readonly PriorityQueue<int, int> _free = new(); // of those below _next
    private int _next;

    public Slots(IReadOnlyDictionary<string, Remembered> before)
    {
        _remembered = new(before);
        HashSet<int> taken = [.. before.Values.Select(r => r.Slot)];
        _next = taken.Count == 0 ? 0 : taken.Max() + 1;
        for (var slot = 0; slot < _next; slot++)
            if (!taken.Contains(slot)) _free.Enqueue(slot, slot);
    }

    public IReadOnlyDictionary<int, Player> Players => _players;

    /// <summary>Gives a player a slot. Null if they have one.</summary>
    /// <param name="player">Who.</param>
    /// <param name="onNew">Called with the slot of someone who was not on before the restart either, before anyone else gets one.</param>
    public int? Add(Player player, Action<int> onNew)
    {
        lock (_lock)
        {
            if (_slots.ContainsKey(player)) return null;
            var known = _remembered.Remove(player.Id, out var before);
            var slot = known ? before!.Slot : _free.Count > 0 ? _free.Dequeue() : _next++;
            _players[slot] = player;
            _slots[player] = slot;
            if (!_byId.TryGetValue(player.Id, out var same)) _byId[player.Id] = same = [];
            same.Add(slot);
            if (!known) onNew(slot);
            return slot;
        }
    }

    /// <summary>Takes a player's slot back. False if they have none.</summary>
    public bool Remove(Player player, Action<int> onGone)
    {
        lock (_lock)
        {
            if (!_slots.Remove(player, out var slot)) return false;
            _players.TryRemove(slot, out _);
            if (_byId.TryGetValue(player.Id, out var same) && same.Remove(slot) && same.Count == 0) _byId.Remove(player.Id);
            _free.Enqueue(slot, slot);
            onGone(slot);
            return true;
        }
    }

    public int? Of(string id)
    {
        lock (_lock) return _byId.TryGetValue(id, out var slots) ? slots.Min : _remembered.GetValueOrDefault(id)?.Slot;
    }

    /// <summary>Lets go of those who have not come back since the restart.</summary>
    public bool Forget(Action<int, string, string> onGone)
    {
        lock (_lock)
        {
            if (_remembered.Count == 0) return false;
            foreach (var (id, was) in _remembered)
            {
                _free.Enqueue(was.Slot, was.Slot);
                onGone(was.Slot, id, was.Name);
            }
            _remembered.Clear();
            return true;
        }
    }

    /// <summary>What to give the next proxy.</summary>
    public Dictionary<string, Remembered> ToRemember()
    {
        lock (_lock)
        {
            var all = new Dictionary<string, Remembered>(_remembered);
            foreach (var (slot, player) in _players) all[player.Id] = new(slot, player.Name);
            return all;
        }
    }
}
