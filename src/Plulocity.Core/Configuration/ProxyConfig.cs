using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plulocity.Core.Configuration;

/// <summary>What all networks share. Each has a folder of its own next to this file, in <c>networks</c>.</summary>
internal sealed record ProxyConfig
{
    /// <summary>Where the file came from.</summary>
    [JsonIgnore]
    public string Directory { get; private set; } = "";

    /// <summary>Control port, for the owner on the same machine. It must be loopback.</summary>
    public required IPEndPoint Admin { get; init; }

    /// <summary>What others know this proxy by. Belongs in the backup.</summary>
    public string KeyDirectory => Path.Combine(Directory, "keys");

    /// <summary>What whoever uses the control port has to say first.</summary>
    public string ControlTokenPath => Path.Combine(Directory, "state", "control-token");

    /// <summary>What plugins in source were compiled to.</summary>
    public string CompiledDirectory => Path.Combine(Directory, "state", "compiled");

    public static ProxyConfig Load(string path)
    {
        using var file = File.OpenRead(path);
        var config = JsonSerializer.Deserialize(file, ConfigJson.Default.ProxyConfig)
            ?? throw new InvalidDataException($"{path} is empty");
        if (!IPAddress.IsLoopback(config.Admin.Address)) throw new InvalidDataException("admin must be a loopback address");
        config.Directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return config;
    }
}

/// <param name="Game">Where players' packets go.</param>
/// <param name="Agent">Where its agent listens.</param>
/// <param name="CopySeconds">How often its players are copied, in case it dies. More for one that is far away.</param>
internal sealed record ServerConfig(IPEndPoint Game, IPEndPoint Agent, int CopySeconds = 3);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(EndPointConverter)],
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ProxyConfig))]
[JsonSerializable(typeof(NetworkConfig))]
internal sealed partial class ConfigJson : JsonSerializerContext;

internal sealed class EndPointConverter : JsonConverter<IPEndPoint>
{
    public override IPEndPoint Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        IPEndPoint.TryParse(reader.GetString() ?? "", out var value) && value.Port != 0
            ? value : throw new JsonException("expected an address and port, such as 127.0.0.1:28960");

    public override void Write(Utf8JsonWriter writer, IPEndPoint value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
