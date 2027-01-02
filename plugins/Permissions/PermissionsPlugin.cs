using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Plulocity.Api.Plugins;

namespace Permissions;

/// <summary>
/// Decides what players may do from a file: groups have permissions, and players have groups.
/// Everyone is in the group <c>everyone</c>. For something bigger, replace this plugin.
/// </summary>
public sealed partial class PermissionsPlugin : Plugin
{
    /// <param name="Groups">What each group may do: <c>kick</c>, <c>moderation.*</c> for all that start so, or <c>*</c> for everything.</param>
    /// <param name="Players">Which groups players are in, by player id.</param>
    /// <param name="AlsoUnconfirmed">Whether that also counts for someone whose id is not certain, as in offline mode or a game that does not check it.</param>
    public sealed record Config(IReadOnlyDictionary<string, IReadOnlyList<string>> Groups, IReadOnlyDictionary<string, IReadOnlyList<string>> Players, bool AlsoUnconfirmed = false);

    public override string Name => "Permissions";
    public override string Description => "Who may do what, from a list in its settings";
    public override IReadOnlyList<string> Authors => ["Ayymoss"];
    public override string Website => "https://github.com/Ayymoss/Plulocity";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        var config = context.LoadConfig(new Config(
            Groups: new Dictionary<string, IReadOnlyList<string>> { ["everyone"] = [], ["admin"] = ["*"] },
            Players: new Dictionary<string, IReadOnlyList<string>>()));

        context.Network.Subscribe<PlayerJoined>(e =>
        {
            if (!config.AlsoUnconfirmed && !e.Player.IsConfirmed && config.Players.ContainsKey(e.Player.Id))
                LogNotCertain(context.Logger, e.Player.Name, e.Player.Id);
        });
        context.Network.AddPermissionSource((player, permission) =>
            (player.IsConfirmed || config.AlsoUnconfirmed ? config.Players.GetValueOrDefault(player.Id, []) : []).Append("everyone")
                .SelectMany(group => config.Groups.GetValueOrDefault(group, []))
                .Any(granted => Covers(granted, permission)) ? true : null); // not no, as another plugin may say yes
        return ValueTask.CompletedTask;
    }

    [LoggerMessage(LogLevel.Warning, "{Player} has the id {Id}, but it is not certain that it is theirs, so they are only in the group everyone. To accept such ids, set alsoUnconfirmed to true in Permissions.json")]
    private static partial void LogNotCertain(ILogger logger, string player, string id);

    private static bool Covers(string granted, string permission) => granted == permission
        || granted.EndsWith('*') && permission.StartsWith(granted[..^1], StringComparison.Ordinal);
}
