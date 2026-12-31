using Plulocity.Api.Servers;

namespace Plulocity.Api.Players;

/// <summary>It is as was asked for: their server does it now.</summary>
public sealed record MuteSet;

/// <summary>Their server does not do it, or not yet.</summary>
/// <param name="Kind">Why, for the plugin.</param>
/// <param name="Reason">Why, in words fit to show a player.</param>
public sealed record MuteNotSet(MuteNotSetKind Kind, string Reason);

/// <summary>Why somebody was not muted, or is still.</summary>
public enum MuteNotSetKind
{
    /// <summary>They have left the network.</summary>
    Left,
    /// <summary>Their server is down. Nothing has changed.</summary>
    Offline,
    /// <summary>Their server cannot do it: see <see cref="IGameServer.CanMute"/>. Nothing has changed.</summary>
    CannotMute,
    /// <summary>Their server did not answer, such as while it loads a map. It is told again until it does, so there is nothing to do.</summary>
    Later,
}

/// <summary>What came of <see cref="IPlayer.SetMutedAsync"/>.</summary>
public union MuteResult(MuteSet, MuteNotSet);
