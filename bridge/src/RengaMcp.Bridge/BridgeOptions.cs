using System.Globalization;

namespace RengaMcp.Bridge;

/// <summary>
/// Bridge settings. Read from environment variables set by the MCP server
/// (see server/src/config/config.ts and docs/installation.md).
/// </summary>
public sealed class BridgeOptions
{
    /// <summary>Maximum size of one incoming request line.</summary>
    public int MaxRequestBytes { get; init; } = 1024 * 1024;

    /// <summary>Maximum size of one outgoing response line.</summary>
    public int MaxResponseBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>Maximum number of requests waiting for the worker.</summary>
    public int MaxQueuedRequests { get; init; } = 16;

    public int DefaultTimeoutMs { get; init; } = 60_000;

    /// <summary>How long COM calls rejected as "busy" are retried by the message filter.</summary>
    public int BusyRetryWindowMs { get; init; } = 5_000;

    /// <summary>Preferred Renga process id when several instances are running (0 = first found).</summary>
    public int PreferredProcessId { get; init; }

    public int MaxPageSize { get; init; } = 1000;

    public int MaxIdsPerRequest { get; init; } = 200;

    public int MaxBatchItems { get; init; } = 500;

    public int MaxDeleteItems { get; init; } = 50;

    public int MaxSnapshotPage { get; init; } = 2000;

    public static BridgeOptions FromEnvironment() => new()
    {
        MaxRequestBytes = Env("RENGA_MCP_MAX_REQUEST_BYTES", 1024 * 1024, 1024, 64 * 1024 * 1024),
        MaxResponseBytes = Env("RENGA_MCP_MAX_RESPONSE_BYTES", 16 * 1024 * 1024, 64 * 1024, 256 * 1024 * 1024),
        MaxQueuedRequests = Env("RENGA_MCP_MAX_QUEUE", 16, 1, 256),
        DefaultTimeoutMs = Env("RENGA_MCP_DEFAULT_TIMEOUT_MS", 60_000, 100, 3_600_000),
        BusyRetryWindowMs = Env("RENGA_MCP_BUSY_RETRY_MS", 5_000, 0, 120_000),
        PreferredProcessId = Env("RENGA_MCP_RENGA_PID", 0, 0, int.MaxValue),
        MaxPageSize = Env("RENGA_MCP_MAX_PAGE_SIZE", 1000, 1, 10_000),
        MaxBatchItems = Env("RENGA_MCP_MAX_BATCH", 500, 1, 10_000),
        MaxDeleteItems = Env("RENGA_MCP_MAX_DELETE", 50, 1, 1_000),
    };

    private static int Env(string name, int defaultValue, int min, int max)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max
            ? v
            : defaultValue;
    }
}
