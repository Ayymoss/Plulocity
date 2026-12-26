using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Plulocity.Core.Configuration;

/// <summary>
/// Changes the servers in a <c>network.json</c>. The file is written anew, so its layout changes and comments are lost.
/// Nothing is written that the network could not start with.
/// </summary>
internal sealed class NetworkFile(NetworkConfig config)
{
    private static readonly JsonSerializerOptions Written = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string _path = Path.Combine(config.Directory, "network.json");

    /// <summary>What the file says with one more server. <see cref="Write"/> puts it there.</summary>
    /// <exception cref="InvalidOperationException">It cannot be added.</exception>
    public string With(string name, ServerConfig server, string defaultServer)
    {
        var (file, servers) = Read();
        if (servers.Any(s => s.Key.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"network.json already has a server called {name}");
        servers.Add(name, new JsonObject { ["game"] = server.Game.ToString(), ["agent"] = server.Agent.ToString() });
        file["default"] ??= defaultServer; // not needed for one server, but for two
        return Check(file);
    }

    /// <summary>What the file says without a server, or null if it does not have it.</summary>
    /// <exception cref="InvalidOperationException">It cannot be removed.</exception>
    public string? Without(string name)
    {
        var (file, servers) = Read();
        if (!servers.Remove(name)) return null;
        // It cannot be named as a place to take people any more.
        if (file["rescue"] is JsonArray rescue) rescue.RemoveAll(server => server?.ToString() == name);
        return Check(file);
    }

    /// <exception cref="InvalidOperationException">The file cannot be written.</exception>
    public void Write(string text)
    {
        try
        {
            var target = File.ResolveLinkTarget(_path, returnFinalTarget: true)?.FullName ?? _path;
            // Never leaves half a file, even if the process dies here.
            var draft = target + ".new";
            File.WriteAllText(draft, text);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(draft, File.GetUnixFileMode(target));
            File.Move(draft, target, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"network.json cannot be written: {e.Message}", e); }
    }

    private (JsonObject File, JsonObject Servers) Read()
    {
        try
        {
            var usual = ConfigJson.Default.Options;
            var file = JsonNode.Parse(File.ReadAllText(_path), new() { PropertyNameCaseInsensitive = true }, new() { CommentHandling = usual.ReadCommentHandling, AllowTrailingCommas = usual.AllowTrailingCommas }) as JsonObject;
            return file?["servers"] is JsonObject servers ? (file, servers) : throw new InvalidOperationException("network.json has no servers any more");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"network.json cannot be read: {e.Message}", e); }
    }

    /// <summary>Goes by what a start would make of it, so that a permanent change never keeps the network from starting.</summary>
    private string Check(JsonObject file)
    {
        var text = file.ToJsonString(Written) + "\n";
        try
        {
            var changed = NetworkConfig.Parse(text, config.Directory, [config.Adapter]);
            return changed.FindSharedServer() is { } shared ? throw new InvalidDataException(shared) : text;
        }
        catch (InvalidDataException e) { throw new InvalidOperationException($"network.json cannot be changed: {e.Message}", e); }
    }
}
