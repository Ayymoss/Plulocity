namespace Plulocity.Api;

/// <summary>
/// When a plugin has its turn, before or after others. Those with the same order go by their plugins' names, and those of one
/// plugin in the order they were added.
/// </summary>
public enum HandlerOrder
{
    /// <summary>Before all others.</summary>
    First,
    /// <summary>Before most.</summary>
    Early,
    /// <summary>What it is if you do not say.</summary>
    Normal,
    /// <summary>After most.</summary>
    Late,
    /// <summary>After all others.</summary>
    Last,
}
