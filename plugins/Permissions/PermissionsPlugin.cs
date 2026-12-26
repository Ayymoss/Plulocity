using Plulocity.Api.Plugins;

namespace Permissions;

/// <summary>
/// Decides what players may do from a file: groups have permissions, and players have groups.
/// Everyone is in the group <c>everyone</c>. For something bigger, replace this plugin.
/// </summary>
public sealed class PermissionsPlugin : Plugin
{
    /// <param name="Groups">What each group may do: <c>kick</c>, <c>moderation.*</c> for all that start so, or <c>*</c> for everything.</param>
    /// <param name="Players">Which groups players are in, by player id.</param>
    public sealed record Config(IReadOnlyDictionary<string, IReadOnlyList<string>> Groups, IReadOnlyDictionary<string, IReadOnlyList<string>> Players);

    public override string Name => "Permissions";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        var config = context.LoadConfig(new Config(
            Groups: new Dictionary<string, IReadOnlyList<string>> { ["everyone"] = [], ["admin"] = ["*"] },
            Players: new Dictionary<string, IReadOnlyList<string>>()));

        context.Network.AddPermissionSource((player, permission) =>
            config.Players.GetValueOrDefault(player.Id, []).Append("everyone")
                .SelectMany(group => config.Groups.GetValueOrDefault(group, []))
                .Any(granted => Covers(granted, permission)) ? true : null); // not no, as another plugin may say yes
        return ValueTask.CompletedTask;
    }

    private static bool Covers(string granted, string permission) => granted == permission
        || granted.EndsWith('*') && permission.StartsWith(granted[..^1], StringComparison.Ordinal);
}
