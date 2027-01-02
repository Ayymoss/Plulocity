using System.Globalization;
using Plulocity.Api.Players;

namespace Plulocity.Core.Plugins;

/// <summary>What <c>/help</c> says. Nobody is told of a command that they may not use.</summary>
internal static class Help
{
    /// <summary>More would push each other out of the chat.</summary>
    private const int LinesPerPage = 6;

    public static void Add(Commands commands) => commands.Register(
        new("help", "the commands there are, and how to use one", Commands.OfTheProxy, null) { Usage = ["/help [page]", "/help <command>, or /help <plugin>:<command>", "/help <plugin>"] },
        async (call, ct) => { foreach (var line in For([.. commands.All.Where(c => c.Permission is not { } needed || call.Player.HasPermission(needed))], call.Text.Trim().TrimStart('/'))) await call.ReplyAsync(line, ct); });

    public static IEnumerable<string> For(CommandInfo[] usable, string wanted)
    {
        if (wanted.Length == 0) return Page(usable, 1, "");
        if (int.TryParse(wanted, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return Page(usable, number, "");

        var parts = wanted.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = usable.Where(c => c.FullName.Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (found is []) found = [.. usable.Where(c => c.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))];
        if (found is [var one]) return About(one);
        if (found.Length > 1) return [$"several plugins have that: {string.Join(", ", found.Select(c => $"/help {c.FullName}"))}"];

        // All of a plugin, which can have more than one page too.
        var page = parts is [_, var last] && int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 1;
        var plugin = parts.Length == 1 || page > 1 ? parts[0].TrimEnd(':') : wanted;
        found = [.. usable.Where(c => c.Plugin.Equals(plugin, StringComparison.OrdinalIgnoreCase))];
        return found is [] ? [$"there is no command or plugin {wanted}, or not for you"] : Page(found, page, $" {plugin.ToLowerInvariant()}");
    }

    private static IEnumerable<string> Page(CommandInfo[] all, int number, string of)
    {
        var pages = Math.Max(1, (all.Length + LinesPerPage - 1) / LinesPerPage);
        number = Math.Clamp(number, 1, pages);
        yield return pages == 1 ? $"help{of}: /help <command> tells more" : $"help{of}, page {number} of {pages}: /help{of} <page>, or /help <command>";
        foreach (var c in all.OrderBy(c => c.FullName, StringComparer.Ordinal).Skip((number - 1) * LinesPerPage).Take(LinesPerPage)) yield return $"{c.FullName} - {c.Description}";
    }

    private static IEnumerable<string> About(CommandInfo command)
    {
        yield return $"/{command.Name} ({command.FullName}) - {command.Description}";
        foreach (var way in command.Usage) yield return way;
        if (command.Permission is { } permission) yield return $"for the permission {permission}";
    }
}
