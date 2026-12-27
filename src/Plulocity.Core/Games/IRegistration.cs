using System.Net;

namespace Plulocity.Core.Games;

/// <summary>
/// How a game's servers register with its list, for lists that ask for a key. The proxy then does it in the network's
/// place, so none of the servers has one. Each network has its own, used by one thread.
/// </summary>
public interface IRegistration
{
    /// <summary>What the list calls it, and where to get one.</summary>
    string Key { get; }

    Task<RegistrationResult> RegisterAsync(ListEntry entry, string key, CancellationToken ct);
}

/// <param name="Problem">Why the network is not in the list. Null if it is.</param>
/// <param name="Again">How long to wait before the next time. Lists forget those they do not hear from.</param>
public sealed record RegistrationResult(string? Problem, TimeSpan Again);

/// <summary>What the list is told.</summary>
/// <param name="Listen">Where players join.</param>
/// <param name="Mode">What to show as the game mode, which can be a plugin's text.</param>
/// <param name="PlayedMode">The one the default server plays.</param>
/// <param name="Round">The round to show, if a plugin says so.</param>
/// <param name="More">What else the default server says about its level, if the game has more to it than map and mode.</param>
/// <param name="Platform">Which version of the platform the default server runs, such as 5417 for Plutonium. Null if it does not say.</param>
/// <param name="Slots">Those of all servers together, or as many as the list takes.</param>
/// <param name="Players">People only.</param>
/// <param name="Answer">
/// What the default server answered one of the game's <see cref="IStatusProtocol.PublicQueries"/>, with the network's
/// numbers in it: the part before the asker's own text, and the part after. Null if there is no answer.
/// </param>
public sealed record ListEntry(IPEndPoint Listen, string Map, string Mode, string PlayedMode, int? Round, string More, string? Platform, int Slots, IReadOnlyList<ListedPlayer> Players, Func<string, (byte[] Before, byte[]? After)?> Answer);

public sealed record ListedPlayer(string Id, int Ping, string Name);
