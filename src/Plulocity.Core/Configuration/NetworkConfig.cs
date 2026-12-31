using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Plulocity.Core.Configuration;

/// <summary>One network: a group of servers that players can move between, or a single server.</summary>
internal sealed partial record NetworkConfig
{
    private const int LongestName = 64;
    public const int LongestDescription = 128;

    /// <summary>The network's folder. Its plugins' settings, its state and its log for admin tools are in there.</summary>
    [JsonIgnore]
    public string Directory { get; private set; } = "";

    /// <summary>The folder's name, for the control port and the log.</summary>
    [JsonIgnore]
    public string Id => Path.GetFileName(Directory);

    [JsonIgnore]
    public IGame Adapter { get; private set; } = null!;

    /// <summary>What people see. Leave out to show the names the servers have.</summary>
    public string? Name { get; init; }

    /// <summary>A few words on it, which the browser of Black Ops III shows. Leave out to show what the default server says.</summary>
    public string? Description { get; init; }

    /// <summary>Which game the servers run, such as <c>t4mp</c>. All of them the same.</summary>
    public required string Game { get; init; }

    /// <summary>The public address.</summary>
    public required IPEndPoint Listen { get; init; }

    /// <summary>Put the network on the game's server list. If that takes a key, it is in the environment: see <see cref="KeyVariable"/>.</summary>
    public bool Announce { get; init; }

    /// <summary>
    /// Whether the network has the game's service say who its players are. False is for a network at home: people without a
    /// connection to that service get in, and it cannot be in the server list.
    /// </summary>
    public bool OnlineMode { get; init; } = true;

    /// <summary>
    /// Whether the game's browser calls it modded. Leave out for what the default server says, which some games do for any mod,
    /// even one of scripts alone that players need nothing of. Black Ops and Black Ops II do not say it at all.
    /// </summary>
    public bool? Modded { get; init; }

    /// <summary>The server new players start on. Not needed if there is only one.</summary>
    public string? Default { get; init; }

    public required IReadOnlyDictionary<string, ServerConfig> Servers { get; init; }

    /// <summary>
    /// Where to take players whose server died, in this order. Leave out for servers with the same game mode.
    /// </summary>
    public IReadOnlyList<string> Rescue { get; init; } = [];

    /// <summary>
    /// Whether people may join a server that runs without its agent, if no other has room. Nobody can be kicked, banned or
    /// moved there. False rather keeps them out.
    /// </summary>
    public bool WithoutAgent { get; init; } = true;

    /// <summary>
    /// Whether a server with another agent than this proxy hands out is restarted once it is empty, to get that. Only where whatever
    /// runs it starts it again, as Plutainer does.
    /// </summary>
    public bool UpdateAgents { get; init; } = true;

    /// <summary>
    /// Where admin tools such as IW4MAdmin connect. What to paste into theirs is shown by the command "tools". Leave out
    /// if there are none.
    /// </summary>
    public IPEndPoint? Tools { get; init; }

    /// <summary>What they reach that by, if it is another address: a name or address, and a port.</summary>
    public string? ToolsAddress { get; init; }

    /// <summary>File to record raw packets to, to find faults. Contains login material.</summary>
    public string? Capture { get; init; }

    /// <summary>
    /// The one that players' games greet, in games where they do that. It is the default server. None in offline mode, as
    /// games in LAN mode greet nobody.
    /// </summary>
    [JsonIgnore]
    public ServerConfig? OnlineServer => OnlineMode && Adapter.ClientsGreet ? Servers[DefaultServer] : null;

    public string PublicName => Name ?? Id;
    public string DefaultServer => Default ?? Servers.Keys.First();
    /// <summary>Where the key for the game's server list is, if it asks for one.</summary>
    public string KeyVariable => "PLULOCITY_LISTING_KEY_" + Id.ToUpperInvariant().Replace('-', '_');
    public string StatePath(string file) => Path.Combine(Directory, "state", file);

    /// <exception cref="InvalidDataException">There are mistakes in it.</exception>
    public static NetworkConfig Load(string directory, IReadOnlyCollection<IGame> games)
    {
        if (!ValidId.IsMatch(Path.GetFileName(directory))) throw new InvalidDataException("a network's folder is named with small letters, digits and dashes, at most 32");
        var path = Path.Combine(directory, "network.json");
        if (!File.Exists(path)) throw new InvalidDataException("there is no network.json in it");
        return Parse(File.ReadAllText(path), directory, games);
    }

    /// <exception cref="InvalidDataException">There are mistakes in it.</exception>
    public static NetworkConfig Parse(string text, string directory, IReadOnlyCollection<IGame> games)
    {
        NetworkConfig config;
        try { config = JsonSerializer.Deserialize(text, ConfigJson.Default.NetworkConfig) ?? throw new InvalidDataException("network.json is empty"); }
        catch (JsonException e) { throw new InvalidDataException($"network.json: {Explain(e.Message)}"); }
        config.Directory = directory;
        config.Adapter = games.FirstOrDefault(g => g.Id.Equals(config.Game, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"there is no game '{config.Game}', only {string.Join(", ", games.Select(g => g.Id))}");
        if (config.FindMistake() is { } mistake) throw new InvalidDataException(mistake);
        return config;
    }

    // The two most likely ones are said in terms of .NET's types otherwise.
    private static string Explain(string problem) =>
        Unknown.Match(problem) is { Success: true, Groups: [_, { Value: "adminView" }, ..] } ? "'adminView' is gone. Admin tools now connect to the address in 'tools', and the command \"tools\" shows what to paste into theirs"
        : Unknown.Match(problem) is { Success: true } unknown ? $"there is no setting '{unknown.Groups[1].Value}'"
        : Missing.Match(problem) is { Success: true } missing ? $"it has to have {missing.Groups[1].Value}" : problem;

    [GeneratedRegex("JSON property '([^']*)' could not be mapped")]
    private static partial Regex Unknown { get; }
    [GeneratedRegex("missing required properties including: (.*?)\\.?$")]
    private static partial Regex Missing { get; }

    private string? FindMistake()
    {
        if (Servers.Count == 0) return "it has no servers";
        if (Servers.Keys.FirstOrDefault(n => !ServerRegistry.IsValidName(n)) is { } odd) return $"'{odd}' cannot be a server's name: use 1 to 32 letters, digits, dashes and underscores";
        if (Default is null && Servers.Count > 1) return "it has several servers, so 'default' has to say where players start";
        if (!Servers.ContainsKey(DefaultServer)) return $"default server '{Default}' is not in servers";
        if (Rescue.FirstOrDefault(n => !Servers.ContainsKey(n)) is { } unknown) return $"rescue server '{unknown}' is not in servers";
        if (Servers.Values.SelectMany(s => new[] { ("game", s.Game), ("agent", s.Agent) }).GroupBy(a => a).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return $"two of its servers have {twice.Key.Item2} as '{twice.Key.Item1}'";
        if (Servers.FirstOrDefault(s => s.Value.CopySeconds is < 1 or > 300) is { Key: { } seldom }) return $"'copySeconds' of {seldom} is 1 to 300";
        if (ToolsAddress is not null && !Address.IsMatch(ToolsAddress)) return "'toolsAddress' is a name or address and a port, such as proxy.example.com:28951";
        if (!IsText(Name, LongestName)) return $"'name' is 1 to {LongestName} characters, without quotes and backslashes";
        if (!IsText(Description, LongestDescription)) return $"'description' is 1 to {LongestDescription} characters, without quotes and backslashes";
        if (Announce && !OnlineMode) return "'announce' is true and 'onlineMode' is false. A network in the server list has to check who its players are, so change one of the two";
        if (Announce && Adapter.Announcement is null && Adapter.NewRegistration() is null) return $"{Adapter.Name} is put on its server list by the default server, which has the key, so 'announce' does nothing for it";
        return null;
    }

    private static bool IsText(string? text, int longest) =>
        text is null || (text.Length > 0 && text.Length <= longest && !text.Any(c => char.IsControl(c) || c is '\\' or '"' or > 'ÿ'));

    /// <summary>What two networks both want, and only one can have. Null if there is nothing.</summary>
    public string? FindConflict(NetworkConfig other)
    {
        foreach (var mine in Listeners)
            if (other.Listeners.Any(o => o.Port == mine.Port && (o.Address.Equals(mine.Address) || IsAny(o) || IsAny(mine)))) return $"port {mine.Port}";
        return Backends.Intersect(other.Backends).FirstOrDefault() is { } shared ? $"the server at {shared}" : null;
    }

    /// <summary>Says if a network beside this one has one of its servers, as then neither would start. Null if none has.</summary>
    public string? FindSharedServer()
    {
        foreach (var directory in System.IO.Directory.EnumerateDirectories(Path.GetDirectoryName(Directory)!).Where(d => Path.GetFileName(d) != Id))
        {
            try
            {
                if (JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(directory, "network.json")), ConfigJson.Default.NetworkConfig)?.Backends.Intersect(Backends).FirstOrDefault() is { } shared)
                    return $"the network {Path.GetFileName(directory)} has the server at {shared}";
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { } // it does not run either
        }
        return null;
    }

    private IEnumerable<IPEndPoint> Listeners => Tools is null ? [Listen] : [Listen, Tools];
    private IEnumerable<string> Backends => Servers.Values.SelectMany(s => new[] { $"{s.Game}", $"{s.Agent} (agent)" });
    private static bool IsAny(IPEndPoint address) => address.Address.Equals(IPAddress.Any) || address.Address.Equals(IPAddress.IPv6Any);

    [GeneratedRegex("^[A-Za-z0-9.-]{1,253}:[0-9]{1,5}\\z")]
    private static partial Regex Address { get; }
    [GeneratedRegex("^[a-z0-9-]{1,32}\\z")]
    private static partial Regex ValidId { get; }
}
