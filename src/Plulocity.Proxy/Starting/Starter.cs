using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Plulocity.Proxy.Starting;

/// <summary>
/// Starts and stops copies of game servers, for the Scaler plugin. It runs in a container of its own, the only one with Docker's socket, and
/// listens nowhere but at a Unix socket that the proxy has as well.
/// </summary>
/// <remarks>
/// <para>A template is a server in the owner's compose file with the label <c>plulocity.template</c>. All that can be asked for is
/// a template's name and the number of a copy. So whoever gets hold of the proxy can start and stop these, and nothing else.</para>
/// <para>One line of JSON each way, and then the connection ends: <c>{"do":"start","template":"duel","number":1}</c>, <c>stop</c>, or <c>list</c>.</para>
/// </remarks>
[UnsupportedOSPlatform("windows")]
internal sealed class Starter(Docker docker, string self)
{
    private const string TemplateLabel = "plulocity.template", CopiesLabel = "plulocity.copies", CopyLabel = "plulocity.copy-of", NumberLabel = "plulocity.copy", ProjectLabel = "com.docker.compose.project";
    private const string App = "/home/plutainer/app";
    private const int UsualCopies = 4, LongestLine = 4096;

    /// <param name="Name">What the label says.</param>
    /// <param name="Container">All that Docker says of it.</param>
    private sealed record Template(string Name, int Copies, JsonNode Container);

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _busy = new();

    public static async Task RunAsync(string socket, CancellationToken stopping)
    {
        using var docker = new Docker("/var/run/docker.sock");
        var starter = new Starter(docker, Environment.MachineName);
        foreach (var t in await starter.TemplatesAsync(stopping)) Log($"template {t.Name}, up to {t.Copies} copies");
        Directory.CreateDirectory(Path.GetDirectoryName(socket)!);
        File.Delete(socket);
        using var door = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        door.Bind(new UnixDomainSocketEndPoint(socket));
        File.SetUnixFileMode(socket, (UnixFileMode)0b110_110_110); // the folder is only shared with the proxy
        door.Listen();
        Log("ready");
        while (true) _ = starter.ServeAsync(await door.AcceptAsync(stopping), stopping);
    }

    private static void Log(string what) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {what}");

    private async Task ServeAsync(Socket caller, CancellationToken stopping)
    {
        await using var stream = new NetworkStream(caller, ownsSocket: true);
        JsonNode answer;
        try { answer = await AnswerAsync(await ReadLineAsync(stream, stopping), stopping); }
        catch (Exception e) when (!stopping.IsCancellationRequested) { Log(e.Message); answer = new JsonObject { ["error"] = e.Message }; }
        try { await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(answer), stopping); }
        catch (IOException) { } // no longer wanted
    }

    private static async Task<JsonNode> ReadLineAsync(NetworkStream stream, CancellationToken stopping)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        patience.CancelAfter(TimeSpan.FromSeconds(10));
        var (line, length) = (new byte[LongestLine], 0);
        while (length < line.Length && !line.AsSpan(0, length).Contains((byte)'\n'))
        {
            var read = await stream.ReadAsync(line.AsMemory(length), patience.Token);
            if (read == 0) break;
            length += read;
        }
        return JsonNode.Parse(line.AsSpan(0, length)) ?? throw new InvalidOperationException("nothing was asked for");
    }

    private async Task<JsonNode> AnswerAsync(JsonNode asked, CancellationToken ct)
    {
        var templates = await TemplatesAsync(ct);
        if ((string?)asked["do"] == "list")
        {
            var running = (await docker.ListAsync(CopyLabel, ct)).Where(c => (string?)c!["State"] is "running" or "restarting").ToLookup(c => (string?)c!["Labels"]![CopyLabel], c => (string?)c!["Labels"]![NumberLabel]);
            return new JsonArray([.. templates.Select(t => new JsonObject { ["template"] = t.Name, ["copies"] = t.Copies, ["running"] = new JsonArray([.. running[Id(t)].Select(n => JsonValue.Create(int.Parse(n!)))]) })]);
        }
        var name = (string?)asked["template"];
        var template = templates.FirstOrDefault(t => t.Name == name) ?? throw new InvalidOperationException($"there is no template '{name}'");
        var number = (int?)asked["number"] is { } n && n >= 1 && n <= template.Copies ? n : throw new InvalidOperationException($"{template.Name} has copies 1 to {template.Copies}");
        var one = _busy.GetOrAdd($"{template.Name}-{number}", _ => new(1));
        await one.WaitAsync(ct);
        try
        {
            switch ((string?)asked["do"])
            {
                case "start": return await StartAsync(template, number, ct);
                case "stop": await docker.RemoveAsync(ContainerOf(template, number), ct); Log($"stopped {template.Name}-{number}"); return new JsonObject();
                default: throw new InvalidOperationException("start, stop and list are all it does");
            }
        }
        finally { one.Release(); }
    }

    private static string Id(Template t) => $"{t.Container["Config"]!["Labels"]![ProjectLabel]}/{t.Name}";
    private static string ContainerOf(Template t, int number) => $"{t.Container["Config"]!["Labels"]![ProjectLabel] ?? "plulocity"}-{t.Name}-copy{number}";

    /// <summary>Those of the same compose file as this, as others on this machine are somebody else's.</summary>
    private async Task<List<Template>> TemplatesAsync(CancellationToken ct)
    {
        var project = (string?)(await docker.InspectAsync(self, ct))?["Config"]!["Labels"]![ProjectLabel];
        var found = new List<Template>();
        foreach (var c in await docker.ListAsync(TemplateLabel, ct))
        {
            var labels = c!["Labels"]!;
            if ((string?)labels[ProjectLabel] != project || await docker.InspectAsync((string)c["Id"]!, ct) is not { } all) continue;
            found.Add(new((string)labels[TemplateLabel]!, int.TryParse((string?)labels[CopiesLabel], out var copies) ? copies : UsualCopies, all));
        }
        return found;
    }

    private async Task<JsonNode> StartAsync(Template template, int number, CancellationToken ct)
    {
        var (from, name) = (template.Container, $"{template.Name}-{number}");
        var config = from["Config"]!;
        var settings = config["Env"]!.AsArray().Select(e => ((string)e!).Split('=', 2)).ToDictionary(e => e[0], e => e[1]);
        string Setting(string key) => settings.GetValueOrDefault(key) is { Length: > 0 } value ? value : throw new InvalidOperationException($"the template {template.Name} does not set {key}");
        var (game, agent) = (Setting("PLUTAINER_PORT"), Setting("PLULOCITY_AGENT_PORT"));

        // Its networks, with the address that many after the template's.
        var networks = new JsonObject();
        IPAddress? address = null;
        foreach (var (network, end) in from["NetworkSettings"]!["Networks"]!.AsObject())
        {
            var own = new JsonObject();
            if ((string?)end!["IPAMConfig"]?["IPv4Address"] is { Length: > 0 } fixedOne)
            {
                var at = After(IPAddress.Parse(fixedOne), number);
                address ??= at;
                own["IPAMConfig"] = new JsonObject { ["IPv4Address"] = at.ToString() };
            }
            networks[network] = own;
        }
        if (address is null) throw new InvalidOperationException($"the template {template.Name} needs a fixed address: ipv4_address in the compose file");
        var answer = new JsonObject { ["name"] = name, ["game"] = $"{address}:{game}", ["agent"] = $"{address}:{agent}" };

        var container = ContainerOf(template, number);
        if ((bool?)(await docker.InspectAsync(container, ct))?["State"]!["Running"] == true) return answer;
        await docker.RemoveAsync(container, ct);

        var host = from["HostConfig"]!.DeepClone().AsObject();
        var (source, copy) = UseOwnFolder(host, template.Name, name);
        host["PortBindings"] = new JsonObject(); // two cannot have the same, and the proxy does not need them
        await Task.Run(async () => AppFolder.Update(await HereAsync(source, ct), await HereAsync(copy, ct)), ct);

        var labels = new JsonObject { [CopyLabel] = Id(template), [NumberLabel] = number.ToString() };
        var what = new JsonObject { ["Image"] = from["Image"]!.DeepClone(), ["Labels"] = labels, ["HostConfig"] = host, ["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = networks } };
        foreach (var same in (string[])["Env", "Cmd", "Entrypoint", "User", "WorkingDir", "StopSignal", "StopTimeout", "Healthcheck", "Tty", "OpenStdin"]) what[same] = config[same]?.DeepClone();
        await docker.CreateAsync(container, what, ct);
        try { await docker.StartAsync(container, ct); }
        catch { await docker.RemoveAsync(container, CancellationToken.None); throw; }
        Log($"started {name} at {address}");
        return answer;
    }

    private static IPAddress After(IPAddress first, int number)
    {
        var bytes = first.GetAddressBytes();
        if (bytes[^1] + number > 254) throw new InvalidOperationException($"there are no addresses for {number} copies after {first}");
        bytes[^1] += (byte)number;
        return new(bytes);
    }

    /// <summary>Has it use a folder beside the template's. Returns both, as the machine knows them.</summary>
    private static (string Template, string Copy) UseOwnFolder(JsonObject host, string template, string name)
    {
        static string Beside(string folder, string name) => $"{folder[..folder.TrimEnd('/').LastIndexOf('/')]}/{name}";
        if (host["Binds"] is JsonArray binds)
        {
            for (var i = 0; i < binds.Count; i++)
            {
                if (((string)binds[i]!).Split(':') is not [var folder, App, ..] parts || !folder.StartsWith('/')) continue;
                binds[i] = string.Join(':', [Beside(folder, name), .. parts[1..]]);
                return (folder, Beside(folder, name));
            }
        }
        foreach (var mount in host["Mounts"] as JsonArray ?? [])
        {
            if ((string?)mount!["Target"] != App || (string?)mount["Type"] != "bind") continue;
            var folder = (string)mount["Source"]!;
            mount["Source"] = Beside(folder, name);
            return (folder, Beside(folder, name));
        }
        throw new InvalidOperationException($"the template {template} needs a folder of this machine as {App}, not a volume");
    }

    /// <summary>Where a folder of the machine is in this container.</summary>
    private async Task<string> HereAsync(string folder, CancellationToken ct)
    {
        foreach (var mount in (await docker.InspectAsync(self, ct))?["Mounts"] as JsonArray ?? [])
            if (folder.StartsWith((string)mount!["Source"]! + "/", StringComparison.Ordinal)) return (string)mount["Destination"]! + folder[((string)mount["Source"]!).Length..];
        throw new InvalidOperationException($"the starter does not have {folder}: mount the folder above it into the starter");
    }
}
