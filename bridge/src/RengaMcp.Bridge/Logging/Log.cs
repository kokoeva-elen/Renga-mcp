using System.Globalization;

namespace RengaMcp.Bridge.Logging;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3,
}

/// <summary>
/// Diagnostic logger. Writes ONLY to stderr: stdout is reserved for the protocol.
/// The MCP server forwards these lines to its own stderr log.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static TextWriter writer = Console.Error;

    public static LogLevel MinLevel { get; set; } = LogLevel.Info;

    /// <summary>Redirects output (used by tests).</summary>
    public static void SetWriter(TextWriter w)
    {
        lock (Gate)
        {
            writer = w;
        }
    }

    public static LogLevel ParseLevel(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "debug" => LogLevel.Debug,
        "warn" or "warning" => LogLevel.Warn,
        "error" => LogLevel.Error,
        _ => LogLevel.Info,
    };

    public static void Debug(string message) => Write(LogLevel.Debug, message);

    public static void Info(string message) => Write(LogLevel.Info, message);

    public static void Warn(string message) => Write(LogLevel.Warn, message);

    public static void Error(string message) => Write(LogLevel.Error, message);

    private static void Write(LogLevel level, string message)
    {
        if (level < MinLevel)
        {
            return;
        }

        var line = string.Create(CultureInfo.InvariantCulture,
            $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} [bridge] {level.ToString().ToUpperInvariant()} {message.Replace('\n', ' ').Replace('\r', ' ')}");
        lock (Gate)
        {
            writer.WriteLine(line);
            writer.Flush();
        }
    }
}
