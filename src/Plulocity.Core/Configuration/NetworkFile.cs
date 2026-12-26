using System.Text;
using System.Text.Json;

namespace Plulocity.Core.Configuration;

/// <summary>
/// Changes the servers in a <c>network.json</c>. Whoever wrote it keeps their order, layout and comments, so this edits
/// the text rather than writing the file anew. Nothing is written that the network could not start with.
/// </summary>
internal sealed class NetworkFile(NetworkConfig config)
{
    private readonly string _path = Path.Combine(config.Directory, "network.json");

    private readonly record struct Span(int Start, int End);

    // One character for each byte, as the reader counts in bytes.
    private sealed record Layout(string Text, IReadOnlyDictionary<string, Span> Servers, IReadOnlyDictionary<string, Span> Rescue, int ServersKey, int ServersEnd, bool HasDefault);

    /// <summary>What the file says with one more server. <see cref="Write"/> puts it there.</summary>
    /// <exception cref="InvalidOperationException">It cannot be added.</exception>
    public string With(string name, ServerConfig server, string defaultServer)
    {
        var layout = Read();
        if (layout.Servers.Keys.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"network.json already has a server called {name}");
        var last = layout.Servers.Values.MaxBy(s => s.Start);
        var gap = layout.Text[last.End..layout.ServersEnd];
        var space = SpaceBefore(layout.Text, last.Start);
        if (gap.Contains("//", StringComparison.Ordinal) && !space.Contains('\n')) space = "\n    ";
        var entry = $"{space}\"{name}\": {{ \"game\": \"{server.Game}\", \"agent\": \"{server.Agent}\" }}";
        var text = layout.Text.Insert(last.End + gap.TrimEnd().Length, entry);
        if (FindComma(layout.Text, last.End) < 0) text = text.Insert(last.End, ",");
        // Not needed for one server, but for two.
        if (!layout.HasDefault) text = text.Insert(layout.ServersKey, $"\"default\": \"{defaultServer}\",{SpaceBefore(layout.Text, layout.ServersKey)}");
        return Check(text, layout.Servers.Keys.Append(name));
    }

    /// <summary>What the file says without a server, or null if it does not have it.</summary>
    /// <exception cref="InvalidOperationException">It cannot be removed.</exception>
    public string? Without(string name)
    {
        var layout = Read();
        if (!layout.Servers.ContainsKey(name)) return null;
        var cuts = Cut(layout.Text, layout.Servers, name);
        // It cannot be named as a place to take people any more.
        if (layout.Rescue.ContainsKey(name)) cuts = [.. cuts, .. Cut(layout.Text, layout.Rescue, name)];
        var text = cuts.OrderByDescending(c => c.Start).Aggregate(layout.Text, (t, c) => t.Remove(c.Start, c.End - c.Start));
        return Check(text, layout.Servers.Keys.Where(n => n != name));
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

    private Layout Read()
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(File.ReadAllText(_path));
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = ConfigJson.Default.Options.ReadCommentHandling, AllowTrailingCommas = ConfigJson.Default.Options.AllowTrailingCommas });
            Dictionary<string, Span> servers = [], rescue = [];
            int key = -1, end = -1;
            var hasDefault = false;
            reader.Read();
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var (name, start) = (reader.GetString()!.ToLowerInvariant(), (int)reader.TokenStartIndex); // either is taken
                reader.Read();
                if (name == "servers")
                {
                    key = start;
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                    {
                        var (server, from) = (reader.GetString()!, (int)reader.TokenStartIndex);
                        reader.Read();
                        reader.Skip();
                        servers[server] = new(from, (int)reader.BytesConsumed);
                    }
                    end = (int)reader.TokenStartIndex;
                }
                else if (name == "rescue" && reader.TokenType == JsonTokenType.StartArray)
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) rescue[reader.GetString()!] = new((int)reader.TokenStartIndex, (int)reader.BytesConsumed);
                else
                {
                    hasDefault |= name == "default" && reader.TokenType == JsonTokenType.String;
                    reader.Skip();
                }
            }
            if (servers.Count == 0) throw new InvalidOperationException("network.json has no servers any more");
            return new(Encoding.Latin1.GetString(bytes), servers, rescue, key, end, hasDefault);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"network.json cannot be read: {e.Message}", e); }
    }

    /// <summary>Goes by what a start would make of it, so that a permanent change never keeps the network from starting.</summary>
    private string Check(string latin1, IEnumerable<string> servers)
    {
        var text = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(latin1));
        try
        {
            var changed = NetworkConfig.Parse(text, config.Directory, [config.Adapter]);
            if (!changed.Servers.Keys.ToHashSet().SetEquals(servers)) throw new InvalidDataException("its layout is not understood");
            if (changed.FindSharedServer() is { } shared) throw new InvalidDataException(shared);
            return text;
        }
        catch (InvalidDataException e) { throw new InvalidOperationException($"network.json cannot be changed: {e.Message}", e); }
    }

    /// <summary>Which parts to take out for one of several things with commas between them.</summary>
    private static Span[] Cut(string text, IReadOnlyDictionary<string, Span> all, string name)
    {
        var item = all[name];
        var comma = FindComma(text, item.End);
        var end = EndOfRemark(text, comma < 0 ? item.End : comma + 1);
        if (all.Values.Any(s => s.Start > item.Start))
        {
            while (end < text.Length && char.IsWhiteSpace(text[end])) end++; // what follows takes its place
            return [new(item.Start, end)];
        }
        var start = item.Start - SpaceBefore(text, item.Start).Length;
        if (all.Values.Where(s => s.Start < item.Start).Select(s => (int?)s.End).Max() is not { } before) return [new(start, end)];
        var separator = FindComma(text, before);
        return separator == start - 1 ? [new(separator, end)] : [new(separator, separator + 1), new(start, end)];
    }

    private static string SpaceBefore(string text, int at)
    {
        var start = at;
        while (start > 0 && char.IsWhiteSpace(text[start - 1])) start--;
        return text[start..at];
    }

    /// <summary>The comma after something, past space and comments, or -1 if there is none.</summary>
    private static int FindComma(string text, int at)
    {
        while (at < text.Length)
        {
            if (text[at] == ',') return at;
            if (char.IsWhiteSpace(text[at])) at++;
            else if (text.AsSpan(at).StartsWith("//")) at = text.IndexOf('\n', at) is >= 0 and var line ? line : text.Length;
            else if (text.AsSpan(at).StartsWith("/*")) at = text.IndexOf("*/", at + 2, StringComparison.Ordinal) + 2;
            else return -1;
        }
        return -1;
    }

    /// <summary>Past a comment on the rest of the line, which is about what is before it.</summary>
    private static int EndOfRemark(string text, int at)
    {
        var next = at;
        while (next < text.Length && text[next] is ' ' or '\t') next++;
        return text.AsSpan(next).StartsWith("//") ? text.IndexOf('\n', next) is >= 0 and var line ? line : text.Length : at;
    }
}
