using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Plulocity.Contract;
using Plulocity.Core.Plugins;

namespace Plulocity.Core.Servers;

/// <summary>
/// Game scripts of plugins and admin tools, which the servers' agents put where the game loads them. So nobody has to copy any to the
/// servers. They count from a server's next map, and an owner's own scripts come first: see given_scripts.h.
/// </summary>
internal sealed partial class GivenScripts(NetworkConfig config, ILogger<GivenScripts> log)
{
    public const string Command = "scripts.set";

    /// <summary>What fits into one message to an agent.</summary>
    private const int MostBytes = 900 * 1024;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10), Settle = TimeSpan.FromSeconds(1);

    /// <summary>Of tools, which may not be connected when a server or the proxy starts.</summary>
    private sealed record Saved(List<string> Sets);

    private readonly Lock _lock = new();
    private readonly string _file = config.StatePath("scripts.json");
    private SortedDictionary<string, ScriptSet>? _ofTools;
    private readonly SortedDictionary<string, ScriptSet> _ofPlugins = new(StringComparer.Ordinal);
    private int _version = 1;
    private long _changed;

    /// <summary>Where each game looks for scripts to run with a map.</summary>
    private static string? FolderOf(string game) => game switch
    {
        "t4mp" => "storage/t4/raw/scripts/mp",
        "t4sp" => "storage/t4/raw/scripts/sp",
        "t5mp" => "storage/t5/scripts/mp",
        "t5sp" => "storage/t5/scripts/sp/zom",
        "t6mp" => "storage/t6/scripts/mp",
        "t6zm" => "storage/t6/scripts/zm",
        "iw5mp" => "storage/iw5/scripts",
        "iw4x" => "userraw/scripts",
        // These have none, so their agents start the scripts.
        "cod1" or "coduo" or "cod2" or "cod2x" or "cod4x" => "main/scripts",
        _ => null,
    };

    private SortedDictionary<string, ScriptSet> OfTools => _ofTools ??= new((StateFile.LoadIfPossible<Saved>(_file, log)?.Sets ?? []).Select(s => ScriptSet.Parser.ParseFrom(Convert.FromBase64String(s))).ToDictionary(s => s.Name), StringComparer.Ordinal);

    public IDisposable AddFromPlugin(string plugin, string name, string source)
    {
        if (!ValidName.IsMatch(name)) throw new ArgumentException("use 1 to 32 lower case letters, digits and underscores", nameof(name));
        if (FolderOf(config.Adapter.Id) is not { } folder) throw new NotSupportedException($"{config.Adapter.Name} cannot be given scripts");
        var script = new Script { Place = $"{folder}/plulocity_{plugin.ToLowerInvariant()}_{name}.{(config.Adapter.Id == "cod4x" ? "gsx" : "gsc")}", Runs = folder == "main/scripts", Text = ByteString.CopyFrom(Encoding.Latin1.GetBytes(source)) };
        var set = $"plugin.{plugin}";
        lock (_lock)
        {
            var mine = _ofPlugins.GetValueOrDefault(set) ?? new ScriptSet { Name = set };
            if (mine.Scripts.Any(s => s.Place == script.Place)) throw new InvalidOperationException($"{plugin} has a script {name} already");
            var with = mine.Clone();
            with.Scripts.Add(script);
            if (Size() - mine.CalculateSize() + with.CalculateSize() > MostBytes) throw new ArgumentException("the scripts are too long", nameof(source));
            _ofPlugins[set] = with;
            Change();
        }
        return new Subscription(() =>
        {
            lock (_lock)
            {
                if (_ofPlugins.GetValueOrDefault(set)?.Clone() is not { } left) return;
                left.Scripts.Remove(script);
                if (left.Scripts.Count == 0) _ofPlugins.Remove(set); else _ofPlugins[set] = left;
                Change();
            }
        });
    }

    /// <summary>Returns what is wrong, or null.</summary>
    public string? TakeFromTool(ByteString body)
    {
        ScriptSet set;
        try { set = ScriptSet.Parser.ParseFrom(body); }
        catch (InvalidProtocolBufferException) { return "it cannot be read"; }
        if (!ValidSet.IsMatch(set.Name)) return "a set needs a name of letters, digits, dashes and underscores";
        if (set.Scripts.FirstOrDefault(s => !ValidPlace.IsMatch(s.Place) || s.Place.Contains("..", StringComparison.Ordinal)) is { } wrong) return $"{wrong.Place} is no place for a script";
        lock (_lock)
        {
            var before = OfTools.GetValueOrDefault(set.Name);
            if (set.Scripts.Count == 0 ? before is null : set.Equals(before)) return null;
            if (Size() - (before?.CalculateSize() ?? 0) + set.CalculateSize() > MostBytes) return "these are too many scripts";
            if (set.Scripts.Count == 0) OfTools.Remove(set.Name); else OfTools[set.Name] = set;
            Change();
            StateFile.Save(_file, new Saved([.. OfTools.Values.Select(s => Convert.ToBase64String(s.ToByteArray()))]));
        }
        LogTaken(set.Name, set.Scripts.Count);
        return null;
    }

    private void Change() => (_version, _changed) = (_version + 1, Environment.TickCount64);

    private int Size() => OfTools.Values.Concat(_ofPlugins.Values).Sum(s => s.CalculateSize() + 8);

    /// <summary>Tells a server of them if they have changed, or if it has started anew.</summary>
    public async Task GiveAsync(GameServer server, CancellationToken ct)
    {
        if (server.StartStamp is not { } stamp || server.ScriptsKnownTo == (stamp, Volatile.Read(ref _version))) return;
        // A plugin that is replaced takes its scripts back first.
        if (Environment.TickCount64 - Volatile.Read(ref _changed) < Settle.TotalMilliseconds) return;
        int version;
        var all = new ScriptSets();
        lock (_lock)
        {
            version = _version;
            all.Sets.Add(OfTools.Values);
            all.Sets.Add(_ofPlugins.Values);
        }
        switch (await server.Link.SendAsync("scripts", ct, payload: all.ToByteArray(), timeout: Patience))
        {
            case AgentOk ok:
                server.ScriptsKnownTo = (stamp, version);
                foreach (var problem in Encoding.Latin1.GetString(ok.Payload).Split('\n', StringSplitOptions.RemoveEmptyEntries)) LogLeftOut(server, problem);
                if (!int.TryParse(ok.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var changed) || changed == 0) return;
                var isEmpty = server.Occupants is null or { Count: 0 };
                LogGiven(server, changed, isEmpty ? "now" : "from its next map on");
                if (isEmpty) await server.Link.RunAsync("exec", new Exec { Text = ByteString.CopyFromUtf8("map_restart") }.ToByteString(), Patience, ct);
                break;
            // Loading a map, or gone. Any other answer is from an agent that knows nothing of this.
            case AgentError { Kind: AgentFailure.Refused, Cause: not Cause.LoadingMap, Reason: not "no map running" }: server.ScriptsKnownTo = (stamp, version); if (all.Sets.Count > 0) LogOldAgent(server); break;
        }
    }

    [GeneratedRegex("^[a-z0-9_]{1,32}\\z")]
    private static partial Regex ValidName { get; }
    [GeneratedRegex("^[A-Za-z0-9_-]{1,32}\\z")]
    private static partial Regex ValidSet { get; }
    [GeneratedRegex(@"^[A-Za-z0-9_][\w./-]{0,190}\.gs[cxh]\z", RegexOptions.ECMAScript)]
    private static partial Regex ValidPlace { get; }

    [LoggerMessage(LogLevel.Information, "{Name} has given {Count} scripts for the servers")]
    private partial void LogTaken(string name, int count);
    [LoggerMessage(LogLevel.Information, "{Server} has {Count} new or changed scripts, which it uses {When}")]
    private partial void LogGiven(GameServer server, int count, string when);
    [LoggerMessage(LogLevel.Warning, "{Server} goes without the scripts of {Problem}")]
    private partial void LogLeftOut(GameServer server, string problem);
    [LoggerMessage(LogLevel.Warning, "{Server} cannot be given scripts, as its agent is from before that")]
    private partial void LogOldAgent(GameServer server);
}
