using System.Globalization;
using System.Text.Json;
using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>A validated value ready to be written through one IProperty/IParameter setter.</summary>
/// <param name="Setter">API setter (e.g. IProperty.SetLengthValue).</param>
/// <param name="Arguments">Arguments for the setter (value and, for dimensioned types, the unit enum).</param>
/// <param name="Display">Normalized value for reports (in MCP-boundary units).</param>
public sealed record ConvertedValue(ComMember Setter, object?[] Arguments, object? Display);

/// <summary>
/// Converts JSON input values to Renga setter calls. Input units are the MCP-boundary
/// units defined in <see cref="Units"/> (mm, m², m³, kg, degrees) and are passed to Renga
/// together with the matching unit enum, so Renga performs the conversion.
/// </summary>
public static class PropertyValueConverter
{
    public static readonly IReadOnlyDictionary<string, PropertyType> WritableTypes = new Dictionary<string, PropertyType>(StringComparer.OrdinalIgnoreCase)
    {
        ["Double"] = PropertyType.PropertyType_Double,
        ["String"] = PropertyType.PropertyType_String,
        ["Angle"] = PropertyType.PropertyType_Angle,
        ["Area"] = PropertyType.PropertyType_Area,
        ["Boolean"] = PropertyType.PropertyType_Boolean,
        ["Enumeration"] = PropertyType.PropertyType_Enumeration,
        ["Integer"] = PropertyType.PropertyType_Integer,
        ["Length"] = PropertyType.PropertyType_Length,
        ["Logical"] = PropertyType.PropertyType_Logical,
        ["Mass"] = PropertyType.PropertyType_Mass,
        ["Volume"] = PropertyType.PropertyType_Volume,
    };

    public const int MaxStringLength = 4000;

    public static ConvertedValue ForProperty(PropertyType type, JsonElement value, IReadOnlyList<string>? enumItems)
    {
        switch (type)
        {
            case PropertyType.PropertyType_String:
                return new ConvertedValue(RengaApi.IProperty.SetStringValue, new object?[] { RequireString(value) }, RequireString(value));
            case PropertyType.PropertyType_Double:
                var d = RequireNumber(value);
                return new ConvertedValue(RengaApi.IProperty.SetDoubleValue, new object?[] { d }, d);
            case PropertyType.PropertyType_Integer:
                var i = RequireInteger(value);
                return new ConvertedValue(RengaApi.IProperty.SetIntegerValue, new object?[] { i }, i);
            case PropertyType.PropertyType_Boolean:
                var b = RequireBool(value);
                return new ConvertedValue(RengaApi.IProperty.SetBooleanValue, new object?[] { b }, b);
            case PropertyType.PropertyType_Length:
                var len = RequireNumber(value);
                return new ConvertedValue(RengaApi.IProperty.SetLengthValue, new object?[] { len, Units.ApiLength }, len);
            case PropertyType.PropertyType_Area:
                var area = RequireNonNegative(RequireNumber(value), "Area");
                return new ConvertedValue(RengaApi.IProperty.SetAreaValue, new object?[] { area, Units.ApiArea }, area);
            case PropertyType.PropertyType_Volume:
                var vol = RequireNonNegative(RequireNumber(value), "Volume");
                return new ConvertedValue(RengaApi.IProperty.SetVolumeValue, new object?[] { vol, Units.ApiVolume }, vol);
            case PropertyType.PropertyType_Mass:
                var mass = RequireNonNegative(RequireNumber(value), "Mass");
                return new ConvertedValue(RengaApi.IProperty.SetMassValue, new object?[] { mass, Units.ApiMass }, mass);
            case PropertyType.PropertyType_Angle:
                var angle = RequireNumber(value);
                return new ConvertedValue(RengaApi.IProperty.SetAngleValue, new object?[] { angle, Units.ApiAngle }, angle);
            case PropertyType.PropertyType_Logical:
                var logical = RequireLogical(value);
                return new ConvertedValue(RengaApi.IProperty.SetLogicalValue, new object?[] { (int)logical }, PropertyReader.LogicalToString(logical));
            case PropertyType.PropertyType_Enumeration:
                var s = RequireString(value);
                if (enumItems is not null && enumItems.Count > 0 && !enumItems.Contains(s, StringComparer.Ordinal))
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument, $"'{s}' is not an allowed value of this enumeration property.",
                        new { allowed = enumItems });
                }

                return new ConvertedValue(RengaApi.IProperty.SetEnumerationValue, new object?[] { s }, s);
            default:
                throw BridgeException.NotSupported($"Properties of type {Units.ShortName(type)} cannot be written.");
        }
    }

    public static ConvertedValue ForParameter(ParameterValueType type, JsonElement value)
    {
        switch (type)
        {
            case ParameterValueType.ParameterValueType_Bool:
                var b = RequireBool(value);
                return new ConvertedValue(RengaApi.IParameter.SetBoolValue, new object?[] { b }, b);
            case ParameterValueType.ParameterValueType_Int:
                var i = RequireInteger(value);
                return new ConvertedValue(RengaApi.IParameter.SetIntValue, new object?[] { i }, i);
            case ParameterValueType.ParameterValueType_Double:
                var d = RequireNumber(value);
                return new ConvertedValue(RengaApi.IParameter.SetDoubleValue, new object?[] { d }, d);
            case ParameterValueType.ParameterValueType_String:
                var s = RequireString(value);
                return new ConvertedValue(RengaApi.IParameter.SetStringValue, new object?[] { s }, s);
            default:
                throw BridgeException.NotSupported($"Parameters with value type {Units.ShortName(type)} cannot be written.");
        }
    }

    private static string RequireString(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.String)
        {
            throw new BridgeException(ErrorCodes.TypeMismatch, "A string value is required.", new { got = v.ValueKind.ToString() });
        }

        var s = v.GetString()!;
        if (s.Length > MaxStringLength)
        {
            throw BridgeException.InvalidArgument($"String values are limited to {MaxStringLength} characters.");
        }

        return s;
    }

    private static double RequireNumber(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d))
        {
            return d;
        }

        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && double.IsFinite(d))
        {
            return d;
        }

        throw new BridgeException(ErrorCodes.TypeMismatch, "A finite number is required.", new { got = v.ValueKind.ToString() });
    }

    private static int RequireInteger(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i))
        {
            return i;
        }

        throw new BridgeException(ErrorCodes.TypeMismatch, "A 32-bit integer is required.", new { got = v.ValueKind.ToString() });
    }

    private static bool RequireBool(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new BridgeException(ErrorCodes.TypeMismatch, "A boolean value is required.", new { got = v.ValueKind.ToString() }),
    };

    private static Logical RequireLogical(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.True => Logical.Logical_True,
        JsonValueKind.False => Logical.Logical_False,
        JsonValueKind.String => v.GetString()!.Trim().ToLowerInvariant() switch
        {
            "true" => Logical.Logical_True,
            "false" => Logical.Logical_False,
            "indeterminate" or "unknown" => Logical.Logical_Indeterminate,
            _ => throw new BridgeException(ErrorCodes.TypeMismatch, "Logical values are true, false or \"indeterminate\"."),
        },
        _ => throw new BridgeException(ErrorCodes.TypeMismatch, "Logical values are true, false or \"indeterminate\"."),
    };

    private static double RequireNonNegative(double v, string what) =>
        v >= 0 ? v : throw BridgeException.InvalidArgument($"{what} must not be negative.");
}
