using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>Comparison operators used by search and snapshot filters. Pure logic, no COM.</summary>
public static class ConditionEvaluator
{
    public static readonly IReadOnlySet<string> Operators = new HashSet<string>(StringComparer.Ordinal)
    {
        "equals", "not_equals", "contains", "not_contains", "starts_with", "ends_with",
        "gt", "gte", "lt", "lte", "exists", "not_exists", "empty", "not_empty", "in", "regex",
    };

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Evaluates a condition. <paramref name="exists"/> is false when the field is absent on the
    /// element (e.g. property not assigned); <paramref name="actual"/> is null when it has no value.
    /// </summary>
    public static bool Evaluate(string op, bool exists, object? actual, JsonElement? expected, bool caseSensitive = false)
    {
        switch (op)
        {
            case "exists":
                return exists;
            case "not_exists":
                return !exists;
            case "empty":
                return !exists || IsEmpty(actual);
            case "not_empty":
                return exists && !IsEmpty(actual);
        }

        if (expected is null)
        {
            throw BridgeException.InvalidArgument($"Operator '{op}' requires 'value'.");
        }

        if (!exists || actual is null)
        {
            // Missing values never satisfy positive comparisons; negative ones are satisfied.
            return op is "not_equals" or "not_contains";
        }

        var cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var exp = expected.Value;
        switch (op)
        {
            case "equals":
                return AreEqual(actual, exp, cmp);
            case "not_equals":
                return !AreEqual(actual, exp, cmp);
            case "in":
                if (exp.ValueKind != JsonValueKind.Array)
                {
                    throw BridgeException.InvalidArgument("Operator 'in' requires an array 'value'.");
                }

                return exp.EnumerateArray().Any(v => AreEqual(actual, v, cmp));
            case "contains":
                return AsString(actual).Contains(ExpectString(exp), cmp);
            case "not_contains":
                return !AsString(actual).Contains(ExpectString(exp), cmp);
            case "starts_with":
                return AsString(actual).StartsWith(ExpectString(exp), cmp);
            case "ends_with":
                return AsString(actual).EndsWith(ExpectString(exp), cmp);
            case "regex":
                try
                {
                    var options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                    return Regex.IsMatch(AsString(actual), ExpectString(exp), options, RegexTimeout);
                }
                catch (ArgumentException ex)
                {
                    throw BridgeException.InvalidArgument("Invalid regular expression: " + ex.Message);
                }
                catch (RegexMatchTimeoutException)
                {
                    throw BridgeException.InvalidArgument("Regular expression is too expensive (timed out).");
                }

            case "gt":
            case "gte":
            case "lt":
            case "lte":
                if (!TryNumber(actual, out var a))
                {
                    return false;
                }

                if (exp.ValueKind != JsonValueKind.Number)
                {
                    throw BridgeException.InvalidArgument($"Operator '{op}' requires a numeric 'value'.");
                }

                var b = exp.GetDouble();
                return op switch
                {
                    "gt" => a > b,
                    "gte" => a >= b,
                    "lt" => a < b,
                    _ => a <= b,
                };
            default:
                throw BridgeException.InvalidArgument($"Unknown operator '{op}'.", new { allowed = Operators.ToArray() });
        }
    }

    public static bool IsEmpty(object? value) => value switch
    {
        null => true,
        string s => string.IsNullOrWhiteSpace(s),
        _ => false,
    };

    public static bool AreEqual(object? actual, JsonElement expected, StringComparison cmp)
    {
        if (actual is null)
        {
            return expected.ValueKind == JsonValueKind.Null;
        }

        switch (expected.ValueKind)
        {
            case JsonValueKind.Number:
                return TryNumber(actual, out var a) && NearlyEqual(a, expected.GetDouble());
            case JsonValueKind.True:
            case JsonValueKind.False:
                return actual is bool b ? b == (expected.ValueKind == JsonValueKind.True)
                    : string.Equals(AsString(actual), expected.ValueKind == JsonValueKind.True ? "true" : "false", StringComparison.OrdinalIgnoreCase);
            case JsonValueKind.String:
                var s = expected.GetString()!;
                if (actual is double or int or float or long && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
                {
                    return TryNumber(actual, out var a2) && NearlyEqual(a2, n);
                }

                return string.Equals(AsString(actual), s, cmp);
            default:
                return false;
        }
    }

    public static bool NearlyEqual(double a, double b) =>
        Math.Abs(a - b) <= 1e-9 * Math.Max(1.0, Math.Max(Math.Abs(a), Math.Abs(b)));

    public static string AsString(object? value) => value switch
    {
        null => string.Empty,
        string s => s,
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    public static bool TryNumber(object? value, out double number)
    {
        switch (value)
        {
            case double d:
                number = d;
                return true;
            case int i:
                number = i;
                return true;
            case float f:
                number = f;
                return true;
            case long l:
                number = l;
                return true;
            case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                number = parsed;
                return true;
            default:
                number = 0;
                return false;
        }
    }

    private static string ExpectString(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString()!,
        JsonValueKind.Number => e.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => throw BridgeException.InvalidArgument("'value' must be a string or number for this operator."),
    };
}
