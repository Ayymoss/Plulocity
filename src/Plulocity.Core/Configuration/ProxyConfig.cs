using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plulocity.Core.Configuration;

internal sealed record ProxyConfig
{
    /// <summary>Where the file came from. Plugins' settings live in its <c>plugins</c> folder.</summary>
    [JsonIgnore]
    public string Directory { get; private set; } = "";

    /// <summary>Which game the servers run, such as <c>t4mp</c>. All of them the same.</summary>
    public required string Game { get; init; }

    public required IPEndPoint Listen { get; init; }

    /// <summary>Control port. Unauthenticated, so it must be loopback.</summary>
    public required IPEndPoint Admin { get; init; }

    /// <summary>The server new players start on.</summary>
    public required string Default { get; init; }

    /// <summary>File to record raw packets to. Contains login material.</summary>
    public string? Capture { get; init; }

    /// <summary>Answer server queries with totals for the whole network instead of one server.</summary>
    public bool NetworkTotals { get; init; }

    /// <summary>
    /// Put the network on the game's server list, for anyone to join. Only for games whose servers tell each
    /// other about themselves. Others have a listed server: see <see cref="Listing"/>.
    /// </summary>
    public bool Announce { get; init; }

    /// <summary>
    /// Let RCON packets from the internet through to the servers. Off by default: admin tools
    /// should connect to each server privately, not through the public port.
    /// </summary>
    public bool ForwardRcon { get; init; }

    /// <summary>
    /// Lets admin tools treat the network as a single server. Leave out if they watch each
    /// server instead. Both at once also works.
    /// </summary>
    public AdminViewConfig? AdminView { get; init; }

    /// <summary>
    /// The listed server, for games whose clients greet it before playing. Not one of the
    /// servers: nobody plays on it.
    /// </summary>
    public ServerConfig? FrontDoor { get; init; }

    /// <summary>The network's server list entry, if it has one.</summary>
    public ListingConfig? Listing { get; init; }

    public required IReadOnlyDictionary<string, ServerConfig> Servers { get; init; }

    public static ProxyConfig Load(string path)
    {
        using var file = File.OpenRead(path);
        var config = JsonSerializer.Deserialize(file, ConfigJson.Default.ProxyConfig)
            ?? throw new InvalidDataException($"{path} is empty");

        if (!IPAddress.IsLoopback(config.Admin.Address)) throw new InvalidDataException("admin must be a loopback address");
        if (!config.Servers.ContainsKey(config.Default)) throw new InvalidDataException($"default server '{config.Default}' is not in servers");
        Plulocity.Core.Admin.Listing.Check(config.Listing?.Map);
        Plulocity.Core.Admin.Listing.Check(config.Listing?.Mode);
        config.Directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return config;
    }
}

internal sealed record AdminViewConfig
{
    /// <summary>RCON address. Keep it private. The password is in PLULOCITY_ADMIN_PASSWORD.</summary>
    public required IPEndPoint Listen { get; init; }

    /// <summary>The network's name, as admin tools show it.</summary>
    public required string Name { get; init; }

    /// <summary>Game log to write, for the tools to read.</summary>
    public required string Log { get; init; }
}

internal sealed record ListingConfig
{
    /// <summary>Agent of the server whose entry it is. It then reports the whole network.</summary>
    public required IPEndPoint Beacon { get; init; }

    /// <summary>The most slots to list. Leave out for what the game's server list takes.</summary>
    public int? SlotLimit { get; init; }

    /// <summary>Shown as the map. Plugins can change it. Leave out for the beacon's own.</summary>
    public string? Map { get; init; }

    /// <summary>Shown as the game mode. Plugins can change it. Leave out for the beacon's own.</summary>
    public string? Mode { get; init; }
}

internal sealed record ServerConfig(IPEndPoint Game, IPEndPoint Agent);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(EndPointConverter)],
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ProxyConfig))]
internal sealed partial class ConfigJson : JsonSerializerContext;

internal sealed class EndPointConverter : JsonConverter<IPEndPoint>
{
    public override IPEndPoint Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        IPEndPoint.TryParse(reader.GetString() ?? "", out var value) && value.Port != 0
            ? value : throw new JsonException("expected an address and port, such as 127.0.0.1:28960");

    public override void Write(Utf8JsonWriter writer, IPEndPoint value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
