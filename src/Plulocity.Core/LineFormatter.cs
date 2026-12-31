using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace Plulocity.Core;

/// <summary>
/// One line for each message. The one that comes with .NET puts mistakes in a plugin and stack traces on one line too, but
/// only on Linux.
/// </summary>
internal sealed class LineFormatter(TimeProvider time) : ConsoleFormatter(FormatterName)
{
    public const string FormatterName = "lines";

    public override void Write<TState>(in LogEntry<TState> entry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var level = entry.LogLevel switch
        {
            LogLevel.Trace => "trce",
            LogLevel.Debug => "dbug",
            LogLevel.Information => "info",
            LogLevel.Warning => "warn",
            LogLevel.Error => "fail",
            _ => "crit",
        };
        textWriter.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{time.GetUtcNow():HH:mm:ss.fff} {level}: {entry.Category}[{entry.EventId.Id}] {Harmless(entry.Formatter(entry.State, entry.Exception))}"));
        if (entry.Exception is not null) textWriter.WriteLine(Harmless(entry.Exception.ToString()));
    }

    /// <summary>
    /// Servers, players and tools have a say in many lines. What follows a line break is set in, so that it does not look like a line
    /// of its own, and nothing gets through that a terminal would act on.
    /// </summary>
    internal static string Harmless(string text)
    {
        if (!text.Any(IsHarmful)) return text;
        var clean = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            if (c == '\n') clean.Append(Environment.NewLine).Append("    ");
            else if (c == '\t') clean.Append(' ');
            else if (c != '\r') clean.Append(IsHarmful(c) ? '\uFFFD' : c);
        }
        return clean.ToString();
    }

    // Control characters, other line breaks, and what turns the direction of writing around.
    private static bool IsHarmful(char c) => char.IsControl(c) || c is '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
