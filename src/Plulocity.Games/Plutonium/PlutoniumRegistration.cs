using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Plulocity.Core.Games;

namespace Plulocity.Games.Plutonium;

/// <summary>
/// Registers a network with Plutonium as its servers do: with one request now and then, that says all there is to know,
/// and which the server's key is sent along with. The name in the list is the one the key was given. With Plutonium's permission
/// (2026-12-26), as a proxy cannot do without.
/// </summary>
/// <param name="about">What the game's browser is told besides, in the engine's \key\value form.</param>
/// <param name="tellsVoice">Whether the game's servers say how voice chat is set. If not, they always say 0.</param>
/// <param name="takesAnyMode">Whether the game's browser shows a mode it does not know, rather than nothing.</param>
internal sealed partial class PlutoniumRegistration(Func<ListEntry, string> about, bool tellsVoice = true, bool takesAnyMode = true) : IRegistration
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private static readonly HttpClient Http = new() { BaseAddress = new(Environment.GetEnvironmentVariable("PLULOCITY_TEST_PLUTONIUM") ?? "https://nix.plutonium.pw"), Timeout = TimeSpan.FromSeconds(10) };

    // Alphabetical, as they send it.
    private sealed record Heartbeat(int Bots, string CodInfo, string Description, string Gametype, bool Hardcore, string Map, [property: JsonPropertyName("maxplayers")] int MaxPlayers, bool Password, Person[] Players, int Port, int Voice);
    private sealed record Person(int Id, int Ping, string Username);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Heartbeat))]
    private sealed partial class Wire : JsonSerializerContext;

    public string Key => "server key from https://platform.plutonium.pw/serverkeys";

    public async Task<RegistrationResult> RegisterAsync(ListEntry entry, string key, CancellationToken ct)
    {
        // Without it the list takes the entry, but no game shows it to anyone.
        if (entry.Platform is null) return new("its default server has yet to say which Plutonium it runs. If this stays, its agent is too old", TimeSpan.FromSeconds(1));
        var info = entry.Answer("getinfo") is { } answer ? Encoding.Latin1.GetString([.. answer.Before, .. answer.After ?? []]) : "";
        var beat = new Heartbeat(0, about(entry), "", takesAnyMode ? entry.Mode : entry.PlayedMode, Read(info, "hc") == 1, entry.Map, entry.Slots, false,
            [.. entry.Players.Select(p => new Person(AccountOf(p.Id), p.Ping, p.Name))], entry.Listen.Port, tellsVoice ? Read(info, "voice") : 0);
        // Of a known length, which a JsonContent is not.
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(beat, Wire.Default.Heartbeat));
        content.Headers.ContentType = new("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/servers") { Content = content };
        request.Headers.TryAddWithoutValidation("Authorization", $"ServerKey {key}");
        // The service only lets in what calls itself by this name. So that they can still tell, the other says who it is.
        request.Headers.TryAddWithoutValidation("User-Agent", "Nix/3.0");
        request.Headers.TryAddWithoutValidation("X-Proxy", "Plulocity");
        request.Headers.TryAddWithoutValidation("X-Plutonium-Revision", entry.Platform);
        try
        {
            using var response = await Http.SendAsync(request, ct);
            return new(response.StatusCode == HttpStatusCode.Unauthorized ? "Plutonium does not accept its server key"
                : response.IsSuccessStatusCode ? null : $"Plutonium answered {(int)response.StatusCode}", Interval);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { return new($"Plutonium cannot be reached: {e.Message}", Interval); }
    }

    private static int Read(string info, string name) => int.TryParse(Quake3.InfoString.Get(info, name), CultureInfo.InvariantCulture, out var value) ? value : 0;

    /// <summary>Longer ids are hexadecimal, and may lack zeros at the front.</summary>
    public const int LongestNumber = 11;

    /// <summary>Where a game has long ids, the account's number is the lower half of them.</summary>
    private static int AccountOf(string id) =>
        id.Length > LongestNumber && ulong.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var full) ? unchecked((int)full)
        : int.TryParse(id, CultureInfo.InvariantCulture, out var number) ? number : 0;
}
