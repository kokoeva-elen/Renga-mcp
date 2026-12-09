using System.Text.Json;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Protocol;

/// <summary>
/// Typed, validating access to request parameters. The MCP server validates arguments
/// with zod first; the bridge validates again (defense in depth) and reports
/// INVALID_ARGUMENT with the offending field name.
/// </summary>
public sealed class Params
{
    private readonly JsonElement root;

    public Params(JsonElement root)
    {
        this.root = root.ValueKind == JsonValueKind.Object ? root : default;
    }

    public JsonElement Raw => root;

    public bool Has(string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null;

    public JsonElement? Element(string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null ? el : null;

    public int GetInt(string name, int? defaultValue = null, int min = int.MinValue, int max = int.MaxValue)
    {
        var el = Element(name);
        if (el is null)
        {
            return defaultValue ?? throw Missing(name);
        }

        if (el.Value.ValueKind != JsonValueKind.Number || !el.Value.TryGetInt32(out var v))
        {
            throw BridgeException.InvalidArgument($"'{name}' must be an integer.", new { field = name });
        }

        if (v < min || v > max)
        {
            throw BridgeException.InvalidArgument($"'{name}' must be between {min} and {max}.", new { field = name, min, max });
        }

        return v;
    }

    public double GetDouble(string name, double? defaultValue = null, double min = double.MinValue, double max = double.MaxValue)
    {
        var el = Element(name);
        if (el is null)
        {
            return defaultValue ?? throw Missing(name);
        }

        if (el.Value.ValueKind != JsonValueKind.Number || !el.Value.TryGetDouble(out var v) || !double.IsFinite(v))
        {
            throw BridgeException.InvalidArgument($"'{name}' must be a finite number.", new { field = name });
        }

        if (v < min || v > max)
        {
            throw BridgeException.InvalidArgument($"'{name}' must be between {min} and {max}.", new { field = name, min, max });
        }

        return v;
    }

    public int? GetOptionalInt(string name, int min = int.MinValue, int max = int.MaxValue) =>
        Has(name) ? GetInt(name, null, min, max) : null;

    public bool GetBool(string name, bool defaultValue)
    {
        var el = Element(name);
        if (el is null)
        {
            return defaultValue;
        }

        return el.Value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw BridgeException.InvalidArgument($"'{name}' must be a boolean.", new { field = name }),
        };
    }

    public string GetString(string name, int maxLength = 4096)
    {
        var s = GetOptionalString(name, maxLength);
        return s ?? throw Missing(name);
    }

    public string? GetOptionalString(string name, int maxLength = 4096)
    {
        var el = Element(name);
        if (el is null)
        {
            return null;
        }

        if (el.Value.ValueKind != JsonValueKind.String)
        {
            throw BridgeException.InvalidArgument($"'{name}' must be a string.", new { field = name });
        }

        var s = el.Value.GetString()!;
        if (s.Length > maxLength)
        {
            throw BridgeException.InvalidArgument($"'{name}' is longer than {maxLength} characters.", new { field = name });
        }

        return s;
    }

    public IReadOnlyList<int> GetIntArray(string name, int maxItems, bool required = false)
    {
        var el = Element(name);
        if (el is null)
        {
            return required ? throw Missing(name) : Array.Empty<int>();
        }

        if (el.Value.ValueKind != JsonValueKind.Array)
        {
            throw BridgeException.InvalidArgument($"'{name}' must be an array of integers.", new { field = name });
        }

        var len = el.Value.GetArrayLength();
        if (len > maxItems)
        {
            throw new BridgeException(ErrorCodes.LimitExceeded, $"'{name}' has {len} items; the limit is {maxItems}.", new { field = name, limit = maxItems });
        }

        var list = new List<int>(len);
        foreach (var item in el.Value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var v))
            {
                throw BridgeException.InvalidArgument($"'{name}' must contain only integers.", new { field = name });
            }

            list.Add(v);
        }

        return list;
    }

    public IReadOnlyList<string> GetStringArray(string name, int maxItems, int maxLength = 1024)
    {
        var el = Element(name);
        if (el is null)
        {
            return Array.Empty<string>();
        }

        if (el.Value.ValueKind != JsonValueKind.Array)
        {
            throw BridgeException.InvalidArgument($"'{name}' must be an array of strings.", new { field = name });
        }

        var len = el.Value.GetArrayLength();
        if (len > maxItems)
        {
            throw new BridgeException(ErrorCodes.LimitExceeded, $"'{name}' has {len} items; the limit is {maxItems}.", new { field = name, limit = maxItems });
        }

        var list = new List<string>(len);
        foreach (var item in el.Value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString()!.Length > maxLength)
            {
                throw BridgeException.InvalidArgument($"'{name}' must contain only strings (max {maxLength} chars).", new { field = name });
            }

            list.Add(item.GetString()!);
        }

        return list;
    }

    public IReadOnlyList<Params> GetObjectArray(string name, int maxItems, bool required = true)
    {
        var el = Element(name);
        if (el is null)
        {
            return required ? throw Missing(name) : Array.Empty<Params>();
        }

        if (el.Value.ValueKind != JsonValueKind.Array)
        {
            throw BridgeException.InvalidArgument($"'{name}' must be an array of objects.", new { field = name });
        }

        var len = el.Value.GetArrayLength();
        if (len > maxItems)
        {
            throw new BridgeException(ErrorCodes.LimitExceeded, $"'{name}' has {len} items; the limit is {maxItems}.", new { field = name, limit = maxItems });
        }

        var list = new List<Params>(len);
        foreach (var item in el.Value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw BridgeException.InvalidArgument($"'{name}' must contain only objects.", new { field = name });
            }

            list.Add(new Params(item));
        }

        return list;
    }

    public Params? GetObject(string name)
    {
        var el = Element(name);
        if (el is null)
        {
            return null;
        }

        if (el.Value.ValueKind != JsonValueKind.Object)
        {
            throw BridgeException.InvalidArgument($"'{name}' must be an object.", new { field = name });
        }

        return new Params(el.Value);
    }

    private static BridgeException Missing(string name) =>
        BridgeException.InvalidArgument($"Required parameter '{name}' is missing.", new { field = name });
}
