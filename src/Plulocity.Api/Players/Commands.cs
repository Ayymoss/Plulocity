using Plulocity.Api.Plugins;

namespace Plulocity.Api.Players;

/// <summary>A command players can use.</summary>
/// <param name="Name">What they type after the slash.</param>
/// <param name="Description">What it does.</param>
/// <param name="Plugin">The plugin that added it.</param>
/// <param name="Permission">What players need to use it. Null if anyone may.</param>
public sealed record CommandInfo(string Name, string Description, string Plugin, string? Permission)
{
    /// <summary>How to use it, a line for each way, such as <c>/duel &lt;name&gt; [map]</c>.</summary>
    public IReadOnlyList<string> Usage { get; init; } = [];

    /// <summary>With the plugin's name in front, for when several have one of the same name: <c>duel:duel</c>.</summary>
    public string FullName => $"{Plugin.ToLowerInvariant()}:{Name}";
}

/// <summary>A command a player typed.</summary>
/// <param name="Player">Who typed it.</param>
/// <param name="Name">The command.</param>
/// <param name="Arguments">What followed it, by words. Written by the player, so do not trust it.</param>
/// <param name="Text">
/// The same as it was typed, such as for a message. From the console the game only gives words, so more than one space between
/// them becomes one, and quotes are gone. Games also stop at a certain length: about 100 characters in the chat, and 9 words in the console. What is beyond 200 is cut off everywhere.
/// </param>
public sealed record CommandCall(IPlayer Player, string Name, IReadOnlyList<string> Arguments, string Text)
{
    /// <summary>Answers the player.</summary>
    public Task<bool> ReplyAsync(string text, CancellationToken cancellationToken = default) => Player.SendMessageAsync(text, cancellationToken);
}
