using Plulocity.Api.Plugins;

namespace Plulocity.Api.Players;

/// <summary>A command players can use.</summary>
/// <param name="Name">What they type after the slash.</param>
/// <param name="Description">What it does.</param>
/// <param name="Plugin">The plugin that added it.</param>
/// <param name="Permission">What players need to use it. Null if anyone may.</param>
public sealed record CommandInfo(string Name, string Description, string Plugin, string? Permission);

/// <summary>A command a player typed.</summary>
/// <param name="Player">Who typed it.</param>
/// <param name="Name">The command.</param>
/// <param name="Arguments">What followed it, at most 9 words. Written by the player, so do not trust it.</param>
public sealed record CommandCall(IPlayer Player, string Name, IReadOnlyList<string> Arguments)
{
    /// <summary>Answers the player.</summary>
    public Task<bool> ReplyAsync(string text, CancellationToken cancellationToken = default) => Player.SendMessageAsync(text, cancellationToken);
}
