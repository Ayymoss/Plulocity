using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Plulocity.Proxy.Starting;

/// <summary>The few things the starter asks of Docker, over its socket.</summary>
internal sealed class Docker(string socket) : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) =>
        {
            var to = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try { await to.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct); }
            catch { to.Dispose(); throw; }
            return new NetworkStream(to, ownsSocket: true);
        },
    }) { BaseAddress = new("http://docker"), Timeout = TimeSpan.FromMinutes(2) };

    /// <summary>All containers with a label, also those that do not run. A label can be given as <c>name=value</c>.</summary>
    public async Task<JsonArray> ListAsync(string label, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Get, $"/containers/json?all=1&filters={Uri.EscapeDataString(new JsonObject { ["label"] = new JsonArray(label) }.ToJsonString())}", null, ct))!.AsArray();

    /// <summary>Null if there is no such container.</summary>
    public Task<JsonNode?> InspectAsync(string container, CancellationToken ct) => SendAsync(HttpMethod.Get, $"/containers/{container}/json", null, ct);

    public async Task CreateAsync(string name, JsonObject what, CancellationToken ct)
    {
        if (await SendAsync(HttpMethod.Post, $"/containers/create?name={name}", what, ct) is null) throw new InvalidOperationException("Docker does not have its image or network any more");
    }

    public async Task StartAsync(string container, CancellationToken ct) => await SendAsync(HttpMethod.Post, $"/containers/{container}/start", null, ct);

    /// <summary>Stops it, if it runs, and deletes it. Nothing happens if there is none.</summary>
    public async Task RemoveAsync(string container, CancellationToken ct)
    {
        await SendAsync(HttpMethod.Post, $"/containers/{container}/stop?t=10", null, ct);
        await SendAsync(HttpMethod.Delete, $"/containers/{container}?force=1&v=1", null, ct);
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var answer = await _http.SendAsync(request, ct);
        var text = await answer.Content.ReadAsStringAsync(ct);
        if (answer.StatusCode == HttpStatusCode.NotFound) return null;
        if (!answer.IsSuccessStatusCode && answer.StatusCode != HttpStatusCode.NotModified) throw new InvalidOperationException($"Docker says: {JsonNode.Parse(text)?["message"]}");
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    public void Dispose() => _http.Dispose();
}
