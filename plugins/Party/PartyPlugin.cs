using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace Party;

/// <summary>
/// Friends who stay together: <c>/party name</c> invites, and wherever the leader goes, the others follow. Other plugins ask
/// <c>party.of</c> who belongs together.
/// </summary>
public sealed partial class PartyPlugin : Plugin
{
    /// <param name="Most">How many players a party can have.</param>
    /// <param name="InviteSeconds">How long an invitation lasts.</param>
    /// <param name="AwaySeconds">How long somebody who has left the network keeps their place.</param>
    public sealed record Config(int Most, int InviteSeconds, int AwaySeconds);

    /// <summary>Only members whose id is certain, as by another id somebody else could take their place. The leader is first.</summary>
    public sealed record State(List<List<Saved>> Parties);
    public sealed record Saved(string Id, string Name, DateTimeOffset? AwayUntil);

    /// <param name="key">See <see cref="KeyOf"/>.</param>
    /// <param name="name">What they were called last.</param>
    private sealed class Member(object key, string name)
    {
        public object Key => key;
        public string Id => key is IPlayer player ? player.Id : (string)key;
        public string Name { get; set; } = name;
        /// <summary>When they lose their place. Null while they are on.</summary>
        public DateTimeOffset? AwayUntil { get; set; }
        public IGameServer? At { get; set; }
        /// <summary>Where they were when a move had them join again.</summary>
        public IGameServer? JoinsAgainFrom { get; set; }
    }

    private sealed class Group
    {
        /// <summary>By when they came, which is also the order they follow in. The first one leads.</summary>
        public List<Member> Members { get; } = [];
        public Task Following { get; set; } = Task.CompletedTask;
        public CancellationTokenSource Stop { get; set; } = new();
    }

    private sealed record Invitation(object From, string FromName, object To, string ToName, DateTimeOffset Until);
    private sealed record Asked(string Id);
    private sealed record Queued(string Text);

    // Who has to download a mod first takes longer than who only starts their game again.
    private static readonly TimeSpan Download = TimeSpan.FromMinutes(10);
    // Followers may still be loading the map before.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(50), Kept = TimeSpan.FromSeconds(70), TryAgain = TimeSpan.FromMilliseconds(500), AnswerTime = TimeSpan.FromSeconds(5);

    // With a resolver of its own, as .NET would keep the plugin's types in the shared one, and could never unload it.
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private readonly Lock _lock = new(); // for all below, and what is in it
    private readonly List<Group> _parties = [];
    private readonly List<Invitation> _invitations = [];

    private Config _config = new(Most: 4, InviteSeconds: 60, AwaySeconds: 120);
    private IPluginContext _context = null!;
    private INetwork _network = null!;
    private CancellationToken _stopping;

    public override string Name => "Party";
    public override string Description => "Friends who stay together when they change servers";
    public override IReadOnlyList<string> Authors => ["Ayymoss"];
    public override string Website => "https://github.com/Ayymoss/Plulocity";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        (_context, _network, _stopping, _config) = (context, context.Network, stopping, context.LoadConfig(_config));
        lock (_lock) // so that nobody comes or goes unnoticed in between
        {
            foreach (var saved in context.LoadState<State>()?.Parties ?? [])
            {
                var party = new Group();
                party.Members.AddRange(saved.Select(s => new Member(s.Id, s.Name) { AwayUntil = s.AwayUntil }));
                _parties.Add(party);
            }
            _network.Subscribe<PlayerJoined>(e => IsHere(e.Player));
            _network.Subscribe<PlayerRestored>(e => IsHere(e.Player));
            _network.Subscribe<PlayerLeft>(HasLeft);
            _network.Subscribe<PlayerMoved>(HasMoved);
            // After a restart of the proxy, nobody is on yet.
            var until = DateTimeOffset.UtcNow.AddSeconds(_config.AwaySeconds);
            foreach (var member in _parties.SelectMany(p => p.Members))
            {
                member.At = Find(member.Key)?.Server;
                member.AwayUntil = member.At is not null ? null : member.AwayUntil > until ? member.AwayUntil : until;
            }
        }
        _network.AddCommand("party", "stay together with friends", ["/party <name>", "/party accept or /party decline", "/party list", "/party kick <name>", "/party leave"], async (call, ct) => await call.ReplyAsync(Answer(call.Player, call.Text.Trim()), ct));
        _network.AddCommand("p", "write to your party", ["/p <text>"], async (call, ct) =>
        {
            if (Say(call.Player, call.Text.Trim()) is { } problem) await call.ReplyAsync(problem, ct);
        });
        _network.AddFunction("party.of", (sent, _) => ValueTask.FromResult(JsonSerializer.SerializeToUtf8Bytes(PartyOf(JsonSerializer.Deserialize<Asked>(sent.Span, _json)?.Id ?? ""), _json)));
        _ = TendAsync();
        return ValueTask.CompletedTask;
    }

    // ---- who is who ----

    /// <summary>
    /// What to know somebody by: their id, which stays when they join again. If it is not certain, only the player themselves, or
    /// somebody else who claims it would be in their party. Then their place ends when they leave, or the proxy restarts.
    /// </summary>
    private static object KeyOf(IPlayer player) => player.IsConfirmed ? player.Id : player;

    // Somebody who is back may be on twice for a moment.
    private IPlayer? Find(object key) => _network.Players.Where(p => KeyOf(p).Equals(key)).MaxBy(p => p.IsConnected);

    private (Group Party, Member Member)? PlaceOf(object key)
    {
        foreach (var party in _parties) if (party.Members.Find(m => m.Key.Equals(key)) is { } member) return (party, member);
        return null;
    }

    /// <summary>Other plugins only know ids. Null if theirs could as well mean somebody else.</summary>
    private string? IdFor(IPlayer player) => player.Id.Length > 0 && (player.IsConfirmed || _network.Players.Count(p => p.Id == player.Id) == 1) ? player.Id : null;

    private object PartyOf(string id)
    {
        lock (_lock)
        {
            var place = PlaceOf(id) ?? (_network.Players.Where(p => p.Id == id).ToArray() is [var only] && IdFor(only) is not null ? PlaceOf(KeyOf(only)) : null);
            return new { Leader = place?.Party.Members[0].Id, Members = place?.Party.Members.Select(m => m.Id).ToArray() ?? [] };
        }
    }

    [GeneratedRegex(@"\^[0-9]")]
    private static partial Regex Colours { get; }
    private static string Plain(string name) => Colours.Replace(name, "").Trim();

    /// <summary>Finds somebody by their name, or a part of it that only one has.</summary>
    private static T? Pick<T>(IEnumerable<T> among, Func<T, string> nameOf, string wanted, out string problem) where T : class
    {
        var name = Plain(wanted);
        T[] all = [.. among], fits = [.. all.Where(x => Plain(nameOf(x)).Equals(name, StringComparison.OrdinalIgnoreCase))];
        if (fits.Length == 0 && name.Length > 0) fits = [.. all.Where(x => Plain(nameOf(x)).Contains(name, StringComparison.OrdinalIgnoreCase))];
        problem = fits.Length == 0 ? $"nobody called {name}" : $"several fit: {string.Join(", ", fits.Select(x => Plain(nameOf(x))).Order(StringComparer.OrdinalIgnoreCase).Take(5))}";
        return fits is [var one] ? one : null;
    }

    // ---- what players type ----

    private string Answer(IPlayer player, string text)
    {
        var space = text.IndexOf(' ', StringComparison.Ordinal);
        var (word, rest) = space < 0 ? (text, "") : (text[..space], text[(space + 1)..].Trim());
        lock (_lock) return (word.ToLowerInvariant(), rest) switch
        {
            ("" or "list", "") => Describe(player),
            ("accept", _) => Accept(player, rest),
            ("decline", _) => Decline(player, rest),
            ("leave", "") => Leave(player),
            ("kick", not "") => Kick(player, rest),
            ("invite", not "") => Invite(player, rest), // for names such as "leave"
            _ => Invite(player, text),
        };
    }

    private string Describe(IPlayer player) => PlaceOf(KeyOf(player)) is not var (party, _) ? "you are in no party. /party <name> invites somebody"
        : "party: " + string.Join(", ", party.Members.Select((m, i) => m.Name + (i == 0 ? " (leads)" : "") + (Find(m.Key) is { } on ? $" on {on.Server.Name}" : " (away)")));

    private string Invite(IPlayer player, string name)
    {
        var (key, party) = (KeyOf(player), PlaceOf(KeyOf(player))?.Party);
        if (party?.Members.Count >= _config.Most) return $"your party is full: {_config.Most} is the most";
        if (Pick(_network.Players.Where(p => !KeyOf(p).Equals(key)), p => p.Name, name, out var problem) is not { } whom) return problem;
        var (to, called) = (KeyOf(whom), Plain(whom.Name));
        if (PlaceOf(to) is var (theirs, _)) return theirs == party ? $"{called} is in your party already" : $"{called} is in another party";
        if (_invitations.Exists(i => i.From.Equals(key) && i.To.Equals(to) && i.Until > DateTimeOffset.UtcNow)) return $"{called} has yet to answer";
        _invitations.Add(new(key, Plain(player.Name), to, called, DateTimeOffset.UtcNow.AddSeconds(_config.InviteSeconds)));
        Tell(to, $"{Plain(player.Name)} invites you to a party: /party accept or /party decline");
        return $"invited {called}";
    }

    private string Accept(IPlayer player, string name)
    {
        var key = KeyOf(player);
        if (Choose(key, name, out var problem) is not [var invitation]) return problem;
        // The party of whoever has invited them, whichever that is by now.
        var party = PlaceOf(invitation.From)?.Party;
        if (party is null)
        {
            if (Find(invitation.From) is not { } inviter) { _invitations.Remove(invitation); return $"{invitation.FromName} has left"; }
            party = new Group { Members = { new(invitation.From, invitation.FromName) { At = inviter.Server } } };
        }
        else if (party.Members.Count >= _config.Most) return $"the party of {invitation.FromName} is full";
        if (!_parties.Contains(party)) _parties.Add(party);
        party.Members.Add(new(key, Plain(player.Name)) { At = player.Server });
        _invitations.RemoveAll(i => party.Members.Exists(m => m.Key.Equals(i.To)));
        Save();
        TellAll(party, $"{Plain(player.Name)} is in the party", except: key);
        var leader = party.Members[0];
        return $"you are in the party of {leader.Name}" + (Find(leader.Key) is { } on ? $", who is on {on.Server.Name}" : "");
    }

    private string Decline(IPlayer player, string name)
    {
        var mine = name.Length == 0 ? OpenFor(KeyOf(player)) : Choose(KeyOf(player), name, out _);
        foreach (var invitation in mine)
        {
            _invitations.Remove(invitation);
            Tell(invitation.From, $"{invitation.ToName} does not want to join the party");
        }
        return mine.Count == 0 ? "nobody has invited you" : "declined";
    }

    private List<Invitation> OpenFor(object key) => _invitations.FindAll(i => i.To.Equals(key) && i.Until > DateTimeOffset.UtcNow);

    /// <summary>The one invitation that is meant, or none and why.</summary>
    private List<Invitation> Choose(object key, string name, out string problem)
    {
        var open = OpenFor(key);
        problem = open.Count == 0 ? "nobody has invited you" : $"several have invited you: /party accept <name>, of {string.Join(", ", open.Select(i => i.FromName))}";
        if (name.Length == 0) return open.Count == 1 ? open : [];
        if (Pick(open, i => i.FromName, name, out var which) is { } one) return [one];
        if (open.Count > 0) problem = which;
        return [];
    }

    private string Leave(IPlayer player)
    {
        if (PlaceOf(KeyOf(player)) is not var (party, member)) return "you are in no party";
        Remove(party, member, "has left the party");
        return "you have left the party";
    }

    private string Kick(IPlayer player, string name)
    {
        if (PlaceOf(KeyOf(player)) is not var (party, me)) return "you are in no party";
        if (party.Members[0] != me) return $"only {party.Members[0].Name} can do that";
        if (Pick(party.Members.Skip(1), m => m.Name, name, out var problem) is not { } whom) return problem;
        Tell(whom.Key, $"{me.Name} has removed you from the party");
        Remove(party, whom, "is out of the party");
        return $"removed {whom.Name}";
    }

    /// <summary>Writes to the party. Returns what was wrong, if anything.</summary>
    private string? Say(IPlayer player, string text)
    {
        lock (_lock)
        {
            if (PlaceOf(KeyOf(player)) is not var (party, _)) return "you are in no party";
            if (text.Length == 0) return "/p <text> writes to your party";
            if (player.IsMuted) return "you are muted";
            TellAll(party, $"[party] {Plain(player.Name)}: {text}");
            return null;
        }
    }

    // ---- coming and going ----

    private void IsHere(IPlayer player)
    {
        lock (_lock)
        {
            if (PlaceOf(KeyOf(player)) is not var (party, member)) return;
            var from = member.JoinsAgainFrom;
            (member.At, member.JoinsAgainFrom, member.Name) = (player.Server, null, Plain(player.Name));
            if (member.AwayUntil is not null) { member.AwayUntil = null; Save(); }
            // To a server with another mod, they have not moved but joined again.
            if (from is not null && from != player.Server && party.Members[0] == member) Follow(party, player.Server);
        }
    }

    private void HasLeft(PlayerLeft left)
    {
        lock (_lock)
        {
            if (PlaceOf(KeyOf(left.Player)) is not var (party, member)) return;
            if (member.Key is IPlayer) { Remove(party, member, "has left"); return; }
            var joinsAgain = left.Reason == LeaveReason.JoiningAgain;
            // If that server is down, they are being rescued.
            member.JoinsAgainFrom = joinsAgain && member.At is { IsOnline: true } ? member.At : null;
            if (Find(member.Key) is not null) return; // back already
            member.AwayUntil = DateTimeOffset.UtcNow + (joinsAgain ? Download : TimeSpan.FromSeconds(_config.AwaySeconds));
            Save();
        }
    }

    private void HasMoved(PlayerMoved moved)
    {
        lock (_lock)
        {
            if (PlaceOf(KeyOf(moved.Player)) is not var (party, member)) return;
            member.At = moved.To;
            if (!moved.Rescued && moved.From != moved.To && party.Members[0] == member) Follow(party, moved.To);
        }
    }

    /// <summary>Takes somebody out. If they led, the next one who is on does now.</summary>
    private void Remove(Group party, Member member, string why)
    {
        var led = party.Members[0] == member;
        party.Members.Remove(member);
        if (party.Members.Count < 2)
        {
            TellAll(party, $"{member.Name} {why}, so the party is over");
            _parties.Remove(party);
            party.Members.Clear(); // whoever is on their way to the leader stays
        }
        else
        {
            if (led && party.Members.Find(m => m.AwayUntil is null) is { } next) { party.Members.Remove(next); party.Members.Insert(0, next); }
            TellAll(party, $"{member.Name} {why}" + (led ? $". {party.Members[0].Name} leads now" : ""));
        }
        Save();
    }

    /// <summary>Ends what has run out.</summary>
    private async Task TendAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(_stopping))
            {
                try { Tend(DateTimeOffset.UtcNow); }
                catch (Exception e) when (!_stopping.IsCancellationRequested) { LogFailed(_context.Logger, e); }
            }
        }
        catch (Exception) when (_stopping.IsCancellationRequested) { }
    }

    private void Tend(DateTimeOffset now)
    {
        lock (_lock)
        {
            foreach (var invitation in _invitations.FindAll(i => i.Until <= now))
            {
                _invitations.Remove(invitation);
                Tell(invitation.From, $"{invitation.ToName} has not answered");
            }
            foreach (var (party, member) in _parties.SelectMany(p => p.Members.Select(m => (p, m))).Where(x => x.m.AwayUntil <= now).ToArray())
                if (party.Members.Contains(member)) Remove(party, member, "has not come back");
        }
    }

    private void Save() => _context.SaveState(new State([.. _parties
        .Select(p => p.Members.Where(m => m.Key is string).Select(m => new Saved(m.Id, m.Name, m.AwayUntil)).ToList()).Where(p => p.Count > 1)]));

    // Not awaited, as it waits for those who are loading.
    private void Tell(object key, string text) => _ = Find(key)?.SendMessageAsync(text, CancellationToken.None);

    private void TellAll(Group party, string text, object? except = null)
    {
        foreach (var member in party.Members) if (!member.Key.Equals(except)) Tell(member.Key, text);
    }

    // ---- following ----

    /// <summary>Has the others go where the leader went. If they are still on their way to where the leader was before, that ends first.</summary>
    private void Follow(Group party, IGameServer target)
    {
        _ = party.Stop.CancelAsync(); // not here, where the lock is held
        party.Stop = new();
        party.Following = FollowAsync(party.Following, party, [.. party.Members], target, party.Stop.Token);
    }

    /// <param name="before">Two moves of one player at once could end in the wrong order.</param>
    /// <param name="party">The party.</param>
    /// <param name="members">As it was then, the leader first.</param>
    /// <param name="target">Where to.</param>
    /// <param name="replaced">The leader has gone on.</param>
    private async Task FollowAsync(Task before, Group party, Member[] members, IGameServer target, CancellationToken replaced)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding); // the lock is held
        using var either = CancellationTokenSource.CreateLinkedTokenSource(replaced, _stopping);
        var ct = either.Token;
        try
        {
            if (Find(members[0].Key) is not { } leader || await IsInDuelAsync(leader, ct)) return;
            var going = new List<Member>();
            foreach (var member in members[1..])
                if (Find(member.Key) is { } player && player.Server != target && !await IsInDuelAsync(player, ct)) going.Add(member);

            // Kept at once for as many as there is room for, so that nobody else takes it while some are still loading.
            var (room, places) = (Math.Min(going.Count, target.FreeSlots), (IReservation?)null);
            while (room > 0 && (places = target.Reserve(room, Kept)) is null) room--;
            using (places) await Task.WhenAll(going.Select((member, i) => BringAsync(party, member, members[0].Name, target, i < room ? places : null, ct)));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { LogFailed(_context.Logger, e); }
    }

    /// <param name="party">The party.</param>
    /// <param name="member">Who.</param>
    /// <param name="leader">Whom they follow.</param>
    /// <param name="target">Where to.</param>
    /// <param name="places">Slots to take one of. Null if there is none for them.</param>
    /// <param name="ct">The leader has gone on.</param>
    private async Task BringAsync(Group party, Member member, string leader, IGameServer target, IReservation? places, CancellationToken ct)
    {
        for (var end = Environment.TickCount64 + Patience.TotalMilliseconds; ; await Task.Delay(TryAgain, ct))
        {
            lock (_lock) if (!party.Members.Contains(member)) return;
            if (Find(member.Key) is not { } player || player.Server == target || await IsInDuelAsync(player, ct)) return;
            var result = places is null ? new NotMoved(NotMovedKind.Full, "") : await player.MoveToAsync(new(places), cancellationToken: ct);
            if (result is not NotMoved no) { Tell(member.Key, $"following {leader} to {target.Name}"); return; }
            switch (no.Kind)
            {
                case NotMovedKind.Replaced or NotMovedKind.AlreadyThere or NotMovedKind.Left: return;
                case NotMovedKind.Busy when Environment.TickCount64 < end: continue;
                case NotMovedKind.Full:
                    var queued = IdFor(player) is { } id ? await AskAsync<Queued>("queue.join", new { Id = id, Server = target.Name }, ifFailed: null, ct) : null;
                    Tell(member.Key, queued?.Text ?? $"{leader} went to {target.Name}, which has no room for you");
                    return;
                default: Tell(member.Key, $"cannot follow {leader} to {target.Name}: {no.Reason}"); return;
            }
        }
    }

    // If it cannot be told, they stay, as nobody is to be taken out of a duel.
    private async Task<bool> IsInDuelAsync(IPlayer player, CancellationToken ct) => IdFor(player) is { } id && await AskAsync("duel.has", new { Id = id }, ifFailed: true, ct);

    /// <summary>Asks another plugin. Returns the default if that is not in use.</summary>
    private async Task<T?> AskAsync<T>(string function, object sent, T? ifFailed, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(AnswerTime);
        try { return await _network.CallAsync(function, JsonSerializer.SerializeToUtf8Bytes(sent, _json), limit.Token) is { } answer ? JsonSerializer.Deserialize<T>(answer, _json) : default; }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogNoAnswer(_context.Logger, e, function);
            return ifFailed;
        }
    }

    [LoggerMessage(LogLevel.Error, "could not look after the parties")]
    private static partial void LogFailed(ILogger logger, Exception exception);
    [LoggerMessage(LogLevel.Warning, "{Function} gave no answer")]
    private static partial void LogNoAnswer(ILogger logger, Exception exception, string function);
}
