using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace RengaMcp.Bridge.Protocol;

/// <summary>
/// Bridge protocol (version 1): one JSON object per line on stdin/stdout.
///
/// Request : {"v":1,"id":"7","method":"elements.list","params":{...},"timeout_ms":60000}
/// Response: {"v":1,"id":"7","ok":true,"result":{...},"meta":{"duration_ms":12}}
///           {"v":1,"id":"7","ok":false,"error":{"code":"NOT_FOUND","message":"...","details":{...}}}
/// Event   : {"v":1,"event":"ready","bridge_version":"0.2.0",...}   (sent once at startup)
/// </summary>
public static class ProtocolInfo
{
    public const int Version = 1;
}

public sealed class BridgeRequest
{
    public int V { get; init; }

    public string Id { get; init; } = string.Empty;

    public string Method { get; init; } = string.Empty;

    public JsonElement Params { get; init; }

    public int? TimeoutMs { get; init; }
}

public sealed class BridgeError
{
    public string Code { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Details { get; init; }
}

public sealed class BridgeResponse
{
    public int V { get; init; } = ProtocolInfo.Version;

    public string? Id { get; init; }

    public bool Ok { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Result { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BridgeError? Error { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Meta { get; init; }

    public static BridgeResponse Success(string id, object? result, long durationMs) => new()
    {
        Id = id,
        Ok = true,
        Result = result ?? new { },
        Meta = new { duration_ms = durationMs },
    };

    public static BridgeResponse Failure(string? id, string code, string message, object? details = null) => new()
    {
        Id = id,
        Ok = false,
        Error = new BridgeError { Code = code, Message = message, Details = details },
    };
}

/// <summary>Shared JSON settings: snake_case names, no indentation, invariant numbers.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        MaxDepth = 64,

        // Keep Cyrillic and other non-ASCII text unescaped (smaller messages, readable logs);
        // HTML-sensitive characters are still escaped by the default encoder rules.
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    public static string Serialize(object? value) => JsonSerializer.Serialize(value, Options);
}
