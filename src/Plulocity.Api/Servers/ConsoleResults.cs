namespace Plulocity.Api.Servers;

/// <summary>
/// The command ran. Whether it did what it was meant to is only in what the game printed, if anywhere. To be certain of a map
/// change, wait for <see cref="Events.MatchStarted"/>.
/// </summary>
/// <param name="Output">What the game printed. Null if that was not asked for, or this game does not let it be read.</param>
public sealed record CommandRan(string? Output)
{
    /// <summary>True if the game stopped in the middle of it. That is what a command does that changes the map.</summary>
    public bool IsBrokenOff { get; init; }
}

/// <summary>The command did not run, so it can be tried again.</summary>
/// <param name="Reason">Why, such as that the server is down, or that its game cannot do this.</param>
public sealed record CommandNotRun(string Reason);

/// <summary>Nobody can tell whether the command ran, as the server did not say in time. Do not repeat one that must not run twice.</summary>
/// <param name="Reason">What happened.</param>
public sealed record CommandUnknown(string Reason);

/// <summary>What came of a console command.</summary>
public union ConsoleResult(CommandRan, CommandNotRun, CommandUnknown);
