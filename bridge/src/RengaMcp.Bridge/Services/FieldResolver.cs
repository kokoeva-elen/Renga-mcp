using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;

namespace RengaMcp.Bridge.Services;

/// <summary>Kinds of element fields addressable by search, snapshot and audit.</summary>
public enum FieldKind
{
    Name,
    Mark,
    Type,
    Level,
    Property,
    Parameter,
    Quantity,
}

/// <summary>A resolved field reference (e.g. property "Марка" → its GUID(s)).</summary>
public sealed record FieldRef(FieldKind Kind, string Key, IReadOnlyList<Guid> Ids)
{
    public static FieldKind ParseKind(string value) => value switch
    {
        "name" => FieldKind.Name,
        "mark" => FieldKind.Mark,
        "type" => FieldKind.Type,
        "level" => FieldKind.Level,
        "property" => FieldKind.Property,
        "parameter" => FieldKind.Parameter,
        "quantity" => FieldKind.Quantity,
        _ => throw BridgeException.InvalidArgument($"Unknown field '{value}'. Use name, mark, type, level, property, parameter or quantity."),
    };
}

/// <summary>Value of a field on one element.</summary>
public readonly record struct FieldValue(bool Exists, object? Value, string? Unit);

/// <summary>
/// Resolves field references once per request and reads their values for elements.
/// Property names are resolved through IPropertyManager (registered project properties).
/// </summary>
public sealed class FieldResolver
{
    private readonly RengaSession session;
    private Dictionary<string, List<Guid>>? propertyIdsByName;

    public FieldResolver(RengaSession session)
    {
        this.session = session;
    }

    public FieldRef Resolve(FieldKind kind, string? key)
    {
        switch (kind)
        {
            case FieldKind.Property:
                if (string.IsNullOrWhiteSpace(key))
                {
                    throw BridgeException.InvalidArgument("A property field requires 'key' (property GUID or name).");
                }

                if (Guid.TryParse(key, out var pg))
                {
                    return new FieldRef(kind, key, new[] { pg });
                }

                var ids = PropertyIdsByName.TryGetValue(key.Trim(), out var list) ? list : new List<Guid>();
                if (ids.Count == 0)
                {
                    throw BridgeException.NotFound($"Property '{key}' is not registered in the project.",
                        new { key, known_properties = PropertyIdsByName.Keys.OrderBy(k => k, StringComparer.CurrentCulture).Take(50).ToArray() });
                }

                return new FieldRef(kind, key, ids);
            case FieldKind.Parameter:
                if (string.IsNullOrWhiteSpace(key))
                {
                    throw BridgeException.InvalidArgument("A parameter field requires 'key' (SDK parameter name or GUID).");
                }

                return new FieldRef(kind, key, new[] { Catalog.ResolveParameter(key) });
            case FieldKind.Quantity:
                if (string.IsNullOrWhiteSpace(key))
                {
                    throw BridgeException.InvalidArgument("A quantity field requires 'key' (SDK quantity name, e.g. NetVolume).");
                }

                return new FieldRef(kind, key, new[] { Catalog.ResolveQuantity(key) });
            default:
                return new FieldRef(kind, kind.ToString().ToLowerInvariant(), Array.Empty<Guid>());
        }
    }

    /// <summary>Registered project properties: name → ids (names are not guaranteed unique).</summary>
    public Dictionary<string, List<Guid>> PropertyIdsByName
    {
        get
        {
            if (propertyIdsByName is not null)
            {
                return propertyIdsByName;
            }

            var map = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);
            var pm = session.PropertyManager;
            var count = pm.GetInt(RengaApi.IPropertyManager.PropertyCount);
            for (var i = 0; i < count; i++)
            {
                session.Check();
                var idS = pm.GetString(RengaApi.IPropertyManager.GetPropertyIdS, i);
                if (!Guid.TryParse(idS, out var g))
                {
                    continue;
                }

                var name = pm.GetString(RengaApi.IPropertyManager.GetPropertyNameS, GuidArg.Braced(g));
                if (!map.TryGetValue(name, out var list))
                {
                    map[name] = list = new List<Guid>();
                }

                list.Add(g);
            }

            return propertyIdsByName = map;
        }
    }

    public static FieldValue Read(ElementReader e, FieldRef field) => field.Kind switch
    {
        FieldKind.Name => new FieldValue(true, e.Name, null),
        FieldKind.Mark => e.Mark is { } m ? new FieldValue(true, m, null) : new FieldValue(false, null, null),
        FieldKind.Type => new FieldValue(true, e.TypeName, null),
        FieldKind.Level => e.LevelName is { } ln ? new FieldValue(true, ln, null) : new FieldValue(false, null, null),
        FieldKind.Property => ReadProperty(e, field),
        FieldKind.Parameter => ReadParameter(e, field),
        FieldKind.Quantity => ReadQuantity(e, field),
        _ => new FieldValue(false, null, null),
    };

    public static PropertyValueDto? ReadPropertyDto(IComObject container, IReadOnlyList<Guid> ids)
    {
        foreach (var id in ids)
        {
            if (!container.GetBool(RengaApi.IPropertyContainer.ContainsS, GuidArg.Braced(id)))
            {
                continue;
            }

            var p = container.GetObject(RengaApi.IPropertyContainer.GetS, GuidArg.Braced(id));
            if (p is not null)
            {
                return PropertyReader.Read(p);
            }
        }

        return null;
    }

    public static ParameterValueDto? ReadParameterDto(IComObject container, Guid id)
    {
        if (!container.GetBool(RengaApi.IParameterContainer.ContainsS, GuidArg.Braced(id)))
        {
            return null;
        }

        var p = container.GetObject(RengaApi.IParameterContainer.GetS, GuidArg.Braced(id));
        return p is null ? null : ParameterReader.Read(p);
    }

    private static FieldValue ReadProperty(ElementReader e, FieldRef field)
    {
        var container = e.ComObject.GetObject(RengaApi.IModelObject.GetProperties);
        if (container is null)
        {
            return new FieldValue(false, null, null);
        }

        var dto = ReadPropertyDto(container, field.Ids);
        return dto is null ? new FieldValue(false, null, null) : new FieldValue(true, dto.HasValue ? dto.Value : null, dto.Unit);
    }

    private static FieldValue ReadParameter(ElementReader e, FieldRef field)
    {
        var container = e.ComObject.GetObject(RengaApi.IModelObject.GetParameters);
        if (container is null)
        {
            return new FieldValue(false, null, null);
        }

        var dto = ReadParameterDto(container, field.Ids[0]);
        return dto is null ? new FieldValue(false, null, null) : new FieldValue(true, dto.HasValue ? dto.Value : null, dto.Unit);
    }

    private static FieldValue ReadQuantity(ElementReader e, FieldRef field)
    {
        var container = e.ComObject.GetObject(RengaApi.IModelObject.GetQuantities);
        if (container is null)
        {
            return new FieldValue(false, null, null);
        }

        var q = QuantityReader.Read(container, field.Ids[0]);
        return q is null ? new FieldValue(false, null, null) : new FieldValue(true, q.HasValue ? q.Value : null, q.Unit);
    }
}
