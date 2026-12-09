using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;

namespace RengaMcp.Bridge.Services;

/// <summary>Reads IProperty values with explicit units (see <see cref="Units"/>).</summary>
public static class PropertyReader
{
    public static PropertyValueDto Read(IComObject property, PropertyContext? ctx = null)
    {
        var id = property.GetGuidString(RengaApi.IProperty.IdS);
        var name = property.GetString(RengaApi.IProperty.Name);
        var type = (PropertyType)property.GetInt(RengaApi.IProperty.Type);
        var hasValue = property.GetBool(RengaApi.IProperty.HasValue);
        object? value = null;
        string? note = null;
        if (hasValue)
        {
            value = ReadValue(property, type);
            if (type == PropertyType.PropertyType_Undefined)
            {
                note = "Property type is undefined; value not read.";
            }
        }

        string? expression = null;
        IReadOnlyList<string>? enumItems = null;
        bool? writable = null;
        if (ctx is not null)
        {
            if (type == PropertyType.PropertyType_Enumeration)
            {
                enumItems = ctx.EnumItems(id);
            }

            if (ctx.IncludeExpressions && ctx.ObjectTypeId is not null)
            {
                expression = ctx.Expression(id, ctx.ObjectTypeId.Value);
                writable = string.IsNullOrEmpty(expression);
            }
        }

        return new PropertyValueDto(id, name, Units.ShortName(type), ValueKind(type), hasValue, value,
            Units.ForPropertyType(type), "property", writable, expression, enumItems, note);
    }

    public static object? ReadValue(IComObject p, PropertyType type) => type switch
    {
        PropertyType.PropertyType_Double => p.GetDouble(RengaApi.IProperty.GetDoubleValue),
        PropertyType.PropertyType_String => p.GetString(RengaApi.IProperty.GetStringValue),
        PropertyType.PropertyType_Angle => p.GetDouble(RengaApi.IProperty.GetAngleValue, Units.ApiAngle),
        PropertyType.PropertyType_Area => p.GetDouble(RengaApi.IProperty.GetAreaValue, Units.ApiArea),
        PropertyType.PropertyType_Boolean => p.GetBool(RengaApi.IProperty.GetBooleanValue),
        PropertyType.PropertyType_Enumeration => p.GetString(RengaApi.IProperty.GetEnumerationValue),
        PropertyType.PropertyType_Integer => p.GetInt(RengaApi.IProperty.GetIntegerValue),
        PropertyType.PropertyType_Length => p.GetDouble(RengaApi.IProperty.GetLengthValue, Units.ApiLength),
        PropertyType.PropertyType_Logical => LogicalToString((Logical)p.GetInt(RengaApi.IProperty.GetLogicalValue)),
        PropertyType.PropertyType_Mass => p.GetDouble(RengaApi.IProperty.GetMassValue, Units.ApiMass),
        PropertyType.PropertyType_Volume => p.GetDouble(RengaApi.IProperty.GetVolumeValue, Units.ApiVolume),
        _ => null,
    };

    public static string ValueKind(PropertyType type) => type switch
    {
        PropertyType.PropertyType_String => "string",
        PropertyType.PropertyType_Enumeration => "enum",
        PropertyType.PropertyType_Boolean => "boolean",
        PropertyType.PropertyType_Logical => "logical",
        PropertyType.PropertyType_Integer => "integer",
        PropertyType.PropertyType_Undefined => "unknown",
        _ => "number",
    };

    public static string LogicalToString(Logical value) => value switch
    {
        Logical.Logical_True => "true",
        Logical.Logical_False => "false",
        _ => "indeterminate",
    };
}

/// <summary>Per-request cache for property metadata (enum items, expressions).</summary>
public sealed class PropertyContext
{
    private readonly IComObject propertyManager;
    private readonly Dictionary<string, IReadOnlyList<string>?> enumCache = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, Guid), string?> expressionCache = new();

    public PropertyContext(IComObject propertyManager, bool includeExpressions)
    {
        this.propertyManager = propertyManager;
        IncludeExpressions = includeExpressions;
    }

    public bool IncludeExpressions { get; }

    /// <summary>Object type of the element whose properties are read (for expressions).</summary>
    public Guid? ObjectTypeId { get; set; }

    public IReadOnlyList<string>? EnumItems(string propertyId)
    {
        if (enumCache.TryGetValue(propertyId, out var cached))
        {
            return cached;
        }

        IReadOnlyList<string>? items = null;
        if (Guid.TryParse(propertyId, out var g))
        {
            try
            {
                var desc = propertyManager.GetObject(RengaApi.IPropertyManager.GetPropertyDescription2S, GuidArg.Braced(g));
                items = desc?.GetStringArray(RengaApi.IPropertyDescription.GetEnumerationItems);
            }
            catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.InvalidArgument or ErrorCodes.NotSupported)
            {
                items = null; // built-in properties may have no registered description
            }
        }

        enumCache[propertyId] = items;
        return items;
    }

    public string? Expression(string propertyId, Guid objectType)
    {
        if (!Guid.TryParse(propertyId, out var g))
        {
            return null;
        }

        var key = (propertyId, objectType);
        if (expressionCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        string? expr;
        try
        {
            expr = propertyManager.GetString(RengaApi.IPropertyManager.GetExpressionS, GuidArg.Braced(g), GuidArg.Braced(objectType));
            if (string.IsNullOrWhiteSpace(expr))
            {
                expr = null;
            }
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.InvalidArgument or ErrorCodes.NotSupported)
        {
            expr = null;
        }

        expressionCache[key] = expr;
        return expr;
    }
}

/// <summary>Reads IParameter values (raw API values; units per <see cref="Units.ForParameterType"/>).</summary>
public static class ParameterReader
{
    public static ParameterValueDto Read(IComObject parameter)
    {
        var id = parameter.GetGuidString(RengaApi.IParameter.IdS);
        var definition = parameter.GetObject(RengaApi.IParameter.Definition);
        var name = definition?.GetString(RengaApi.IParameterDefinition.Name) ?? string.Empty;
        var text = definition?.GetString(RengaApi.IParameterDefinition.Text) ?? name;
        string? group = definition is null ? null : NullIfEmpty(definition.GetString(RengaApi.IParameterDefinition.GroupText));
        var parameterType = definition is null
            ? ParameterType.ParameterType_Undefined
            : (ParameterType)definition.GetInt(RengaApi.IParameterDefinition.ParameterType);
        var valueType = (ParameterValueType)parameter.GetInt(RengaApi.IParameter.ValueType);
        var hasValue = parameter.GetBool(RengaApi.IParameter.HasValue);
        var readOnly = parameter.GetBool(RengaApi.IParameter.IsReadOnly);
        var value = hasValue ? ReadValue(parameter, valueType) : null;

        IReadOnlyList<string>? enumItems = null;
        string? referenced = null;
        if (definition is not null)
        {
            if (parameterType is ParameterType.ParameterType_AppDefinedEnum or ParameterType.ParameterType_UserDefinedEnum)
            {
                enumItems = TryRead(() => definition.GetStringArray(RengaApi.IParameterDefinition.EnumerationItemTexts));
            }

            if (parameterType == ParameterType.ParameterType_IntID)
            {
                var r = TryRead(() => definition.GetGuidString(RengaApi.IParameterDefinition.ReferencedEntityTypeS));
                referenced = r is null ? null : Catalog.TypeName(r) is var n && n != "Unknown" ? n : r;
            }
        }

        var (unit, confirmed, note) = Units.ForParameterType(parameterType);
        return new ParameterValueDto(id, Catalog.ParameterSdkName(id), name, text, group, Units.ShortName(parameterType),
            Units.ShortName(valueType), hasValue, value, unit, confirmed, note, !readOnly, referenced, enumItems, "parameter");
    }

    public static object? ReadValue(IComObject p, ParameterValueType type) => type switch
    {
        ParameterValueType.ParameterValueType_Bool => p.GetBool(RengaApi.IParameter.GetBoolValue),
        ParameterValueType.ParameterValueType_Int => p.GetInt(RengaApi.IParameter.GetIntValue),
        ParameterValueType.ParameterValueType_Double => p.GetDouble(RengaApi.IParameter.GetDoubleValue),
        ParameterValueType.ParameterValueType_String => p.GetString(RengaApi.IParameter.GetStringValue),
        _ => null,
    };

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static T? TryRead<T>(Func<T> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.NotSupported or ErrorCodes.InvalidArgument or ErrorCodes.TypeMismatch)
        {
            return null;
        }
    }
}

/// <summary>Reads IQuantity values; Renga converts to the requested unit.</summary>
public static class QuantityReader
{
    /// <summary>Reads one quantity; returns null when the object does not support it (GetS returned null).</summary>
    public static QuantityValueDto? Read(IComObject container, Guid quantityId)
    {
        var q = container.GetObject(RengaApi.IQuantityContainer.GetS, GuidArg.Braced(quantityId));
        if (q is null)
        {
            return null;
        }

        var type = (QuantityType)q.GetInt(RengaApi.IQuantity.Type);
        var hasValue = q.GetBool(RengaApi.IQuantity.HasValue);
        object? value = null;
        if (hasValue)
        {
            value = type switch
            {
                QuantityType.QuantityType_Count => q.GetInt(RengaApi.IQuantity.AsCount),
                QuantityType.QuantityType_Length => q.GetDouble(RengaApi.IQuantity.AsLength, Units.ApiLength),
                QuantityType.QuantityType_Area => q.GetDouble(RengaApi.IQuantity.AsArea, Units.ApiArea),
                QuantityType.QuantityType_Volume => q.GetDouble(RengaApi.IQuantity.AsVolume, Units.ApiVolume),
                QuantityType.QuantityType_Mass => q.GetDouble(RengaApi.IQuantity.AsMass, Units.ApiMass),
                QuantityType.QuantityType_Angle => q.GetDouble(RengaApi.IQuantity.AsAngle, Units.ApiAngle),
                QuantityType.QuantityType_Elevation => q.GetDouble(RengaApi.IQuantity.AsElevation, Units.ApiLength),
                _ => null,
            };
        }

        string? name;
        try
        {
            name = q.GetString(RengaApi.IQuantity.Name);
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.NotSupported)
        {
            name = null;
        }

        return new QuantityValueDto(Catalog.QuantityName(quantityId), quantityId.ToString("D"), string.IsNullOrEmpty(name) ? null : name,
            Units.ShortName(type), hasValue && value is not null, value, Units.ForQuantityType(type), "quantity");
    }

    /// <summary>
    /// Quantity ids to ask for. IQuantityContainer has no enumeration of its ids, so for entity types listed
    /// in the SDK table "Entity types and their quantities" only the documented quantities are requested
    /// (at most 20 calls instead of 57); other containers (e.g. unknown types) are probed with all SDK quantities.
    /// </summary>
    public static IEnumerable<Guid> CandidateIds(Guid? entityType, bool probeAll)
    {
        if (!probeAll && entityType is Guid t && RengaSdkConstants.QuantitiesByEntityType.TryGetValue(t, out var names))
        {
            return names.Select(n => RengaSdkConstants.Quantities[n]);
        }

        return RengaSdkConstants.Quantities.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Value);
    }

    /// <summary>Reads the quantities supported by the container (see <see cref="CandidateIds"/>).</summary>
    public static List<QuantityValueDto> ReadAll(IComObject container, RengaSession session, Guid? entityType = null, bool probeAll = false)
    {
        var list = new List<QuantityValueDto>();
        foreach (var id in CandidateIds(entityType, probeAll))
        {
            session.Check();
            var q = Read(container, id);
            if (q is not null)
            {
                list.Add(q);
            }
        }

        return list;
    }
}
