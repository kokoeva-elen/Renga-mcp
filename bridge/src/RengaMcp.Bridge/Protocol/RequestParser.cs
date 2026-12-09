using System.Text.Json;
using System.Text.RegularExpressions;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Protocol;

/// <summary>Validates and parses one request line. Never throws for bad input.</summary>
public static partial class RequestParser
{
    public const int MaxIdLength = 64;
    public const int MaxMethodLength = 64;

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-zA-Z0-9_]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex MethodPattern();

    public static (BridgeRequest? Request, BridgeResponse? Error) Parse(string line)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException ex)
        {
            return (null, BridgeResponse.Failure(null, ErrorCodes.ProtocolError, "Malformed JSON: " + ex.Message));
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, BridgeResponse.Failure(null, ErrorCodes.ProtocolError, "Request must be a JSON object."));
            }

            string? id = null;
            if (root.TryGetProperty("id", out var idEl))
            {
                id = idEl.ValueKind switch
                {
                    JsonValueKind.String => idEl.GetString(),
                    JsonValueKind.Number => idEl.GetRawText(),
                    _ => null,
                };
            }

            if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength)
            {
                return (null, BridgeResponse.Failure(null, ErrorCodes.ProtocolError, "Field 'id' must be a non-empty string or number (max 64 chars)."));
            }

            if (!root.TryGetProperty("v", out var vEl) || vEl.ValueKind != JsonValueKind.Number || !vEl.TryGetInt32(out var v) || v != ProtocolInfo.Version)
            {
                return (null, BridgeResponse.Failure(id, ErrorCodes.ProtocolError, $"Unsupported protocol version (expected v={ProtocolInfo.Version})."));
            }

            if (!root.TryGetProperty("method", out var mEl) || mEl.ValueKind != JsonValueKind.String)
            {
                return (null, BridgeResponse.Failure(id, ErrorCodes.ProtocolError, "Field 'method' must be a string."));
            }

            var method = mEl.GetString()!;
            if (method.Length > MaxMethodLength || !MethodPattern().IsMatch(method))
            {
                return (null, BridgeResponse.Failure(id, ErrorCodes.ProtocolError, "Field 'method' has an invalid format."));
            }

            JsonElement parameters;
            if (root.TryGetProperty("params", out var pEl) && pEl.ValueKind != JsonValueKind.Null)
            {
                if (pEl.ValueKind != JsonValueKind.Object)
                {
                    return (null, BridgeResponse.Failure(id, ErrorCodes.ProtocolError, "Field 'params' must be an object."));
                }

                parameters = pEl.Clone();
            }
            else
            {
                using var empty = JsonDocument.Parse("{}");
                parameters = empty.RootElement.Clone();
            }

            int? timeout = null;
            if (root.TryGetProperty("timeout_ms", out var tEl) && tEl.ValueKind != JsonValueKind.Null)
            {
                if (tEl.ValueKind != JsonValueKind.Number || !tEl.TryGetInt32(out var t) || t < 100 || t > 3_600_000)
                {
                    return (null, BridgeResponse.Failure(id, ErrorCodes.ProtocolError, "Field 'timeout_ms' must be an integer between 100 and 3600000."));
                }

                timeout = t;
            }

            return (new BridgeRequest { V = v, Id = id, Method = method, Params = parameters, TimeoutMs = timeout }, null);
        }
    }
}
