using System.Net;
using System.Runtime.InteropServices;

namespace Plulocity.Core.Networking;

/// <summary>
/// The sessions of those no server knows yet. Anyone can open them, with forged addresses too, so
/// there is only room for so many, and the oldest make way. Players do not count, and are never closed for it.
/// </summary>
/// <remarks>
/// Whoever forges an address does not see what is sent there. So those who went on after an
/// answer have room of their own, which a flood of first packets does not reach. And when many
/// arrive at once, they have to ask twice: games do so by themselves after a moment.
/// </remarks>
internal sealed class Strangers(Action<Session> close)
{
    // Whole households share an address, but no more people than fit on a server.
    private const int Most = 1024, MostPerAddress = 64;

    // Many times what a busy network sees, and few enough for a game server to answer without its players noticing.
    private const int Calm = 200, MostPerSecond = 1000;
    private const int MostWaiting = 200_000;
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private Queue<Session> _new = new(), _answering = new();
    private Dictionary<uint, Queue<Session>> _byAddress = [];

    private static bool IsStranger(Session session) => session is { IsClosed: false, IsKnown: false };

    private readonly AddressLimit _limit = new(perSecond: 500);
    private HashSet<ulong> _waiting = [], _waitingLonger = [];
    private long _second, _turned;
    private int _arrivals, _fromSessions;
    private const int MostFromSessions = 2000, FewFromEach = 3;

    // For logins that come in pieces: so many more in so long.
    private const int MostOfLogin = 32;
    private static readonly TimeSpan LoginTime = TimeSpan.FromSeconds(10);
    private readonly Dictionary<ulong, int> _logins = [];
    private long _loginsSince;
    private readonly Dictionary<ulong, int> _ofEach = []; // in this second, by address and port

    /// <summary>True while newcomers have to ask twice.</summary>
    public bool IsCrowded => _arrivals > Calm;

    /// <summary>Whether to pass on a packet from someone unknown, who may not have a session yet. For one thread.</summary>
    /// <param name="from">Who.</param>
    /// <param name="hasSession">Whether they have one.</param>
    /// <param name="isAnswered">Whether a server has answered them that they may log in. That can take many packets at once.</param>
    public bool MayPass(SocketAddress from, bool hasSession, bool isAnswered)
    {
        if (!_limit.Allows(from)) return false;
        var now = Environment.TickCount64;
        if (now / 1000 != _second)
        {
            (_second, _arrivals, _fromSessions) = (now / 1000, 0, 0);
            _ofEach.Clear();
        }
        if (hasSession)
        {
            // A login is a few packets, and repeated after seconds. So nobody who logs in notices this, but a server does not get it all.
            var times = ++CollectionsMarshal.GetValueRefOrAddDefault(_ofEach, from.HostAndPort, out _);
            if (++_fromSessions <= MostFromSessions || times <= FewFromEach) return true;
            if (!isAnswered) return false;
            if (now - _loginsSince > LoginTime.TotalMilliseconds) { _loginsSince = now; _logins.Clear(); }
            return ++CollectionsMarshal.GetValueRefOrAddDefault(_logins, from.HostAndPort, out _) <= MostOfLogin;
        }
        if (now - _turned > Retry.TotalMilliseconds || _waiting.Count >= MostWaiting)
            (_waiting, _waitingLonger, _turned) = ([], _waiting, now);
        if (_arrivals < Calm)
        {
            _arrivals++;
            return true;
        }
        var who = from.HostAndPort;
        if (!_waiting.Remove(who) && !_waitingLonger.Remove(who))
        {
            _arrivals = Math.Max(_arrivals, Calm + 1);
            _waiting.Add(who);
            return false;
        }
        return _arrivals++ < MostPerSecond;
    }

    /// <summary>Makes room for one more.</summary>
    public void Admit(Session session)
    {
        lock (_lock)
        {
            if (_byAddress.Count > Most * 4) ForgetKnown();
            var address = session.ClientAddress.Host;
            if (!_byAddress.TryGetValue(address, out var same)) _byAddress[address] = same = new();
            MakeRoom(same, MostPerAddress);
            while (_new.Count >= Most)
            {
                var oldest = _new.Dequeue();
                if (!IsStranger(oldest)) continue;
                if (oldest.HasAnswered)
                {
                    MakeRoom(_answering, Most);
                    _answering.Enqueue(oldest);
                }
                else close(oldest);
            }
            same.Enqueue(session);
            _new.Enqueue(session);
        }
    }

    private void MakeRoom(Queue<Session> queue, int most)
    {
        while (queue.Count >= most)
            if (queue.Dequeue() is var oldest && IsStranger(oldest)) close(oldest);
    }

    /// <summary>Drops those who have left, or are strangers no more.</summary>
    public void ForgetKnown()
    {
        lock (_lock)
        {
            (_new, _answering) = (new(_new.Where(IsStranger)), new(_answering.Where(IsStranger)));
            _byAddress = _byAddress.Select(a => (a.Key, Left: new Queue<Session>(a.Value.Where(IsStranger)))).Where(a => a.Left.Count > 0).ToDictionary(a => a.Key, a => a.Left);
        }
    }
}
