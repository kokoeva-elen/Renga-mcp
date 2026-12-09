using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Name ↔ GUID catalogs built from the official SDK constants (RengaSdkConstants)
/// and the list of style/entity collections exposed by IProject.
/// </summary>
public static class Catalog
{
    /// <summary>
    /// Entity types of Renga.NET8.PluginUtility 2.45 that SDK 2.50 no longer lists but Renga 9.3.32980 still
    /// returns: verified on a live model, where IParameterDefinition.ReferencedEntityTypeS of the wall parameter
    /// ReinforcementStyleId is {03A52558-573F-46C9-BEA5-4760EB7FA485}.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Guid> LegacyEntityTypes = new Dictionary<string, Guid>(StringComparer.Ordinal)
    {
        ["ReinforcementStyle"] = new Guid("03a52558-573f-46c9-bea5-4760eb7fa485"),
    };

    private static readonly Dictionary<Guid, string> EntityTypeNames =
        RengaSdkConstants.EntityTypes.Concat(LegacyEntityTypes).ToDictionary(kv => kv.Value, kv => kv.Key);

    private static readonly Dictionary<string, Guid> EntityTypesCi =
        new(RengaSdkConstants.EntityTypes.Concat(LegacyEntityTypes), StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<Guid, string> ParameterNames = BuildReverse(RengaSdkConstants.Parameters);

    private static readonly Dictionary<string, Guid> ParametersCi =
        new(RengaSdkConstants.Parameters, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Guid> QuantitiesCi =
        new(RengaSdkConstants.Quantities, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<Guid, string> QuantityNames = BuildReverse(RengaSdkConstants.Quantities);

    /// <summary>
    /// Style / definition collections of IProject that return IEntityCollection
    /// (all members verified in the type library of Renga 9.3).
    /// </summary>
    public static readonly IReadOnlyList<(string Key, ComMember Member)> StyleCollections = new[]
    {
        ("BeamStyles", RengaApi.IProject.BeamStyles),
        ("ColumnStyles", RengaApi.IProject.ColumnStyles),
        ("PlateStyles", RengaApi.IProject.PlateStyles),
        ("WindowStyles", RengaApi.IProject.WindowStyles),
        ("DoorStyles", RengaApi.IProject.DoorStyles),
        ("ElementStyles", RengaApi.IProject.ElementStyles),
        ("HoleStyles", RengaApi.IProject.HoleStyles),
        ("Assemblies", RengaApi.IProject.Assemblies),
        ("Profiles", RengaApi.IProject.Profiles),
        ("PipeStyles", RengaApi.IProject.PipeStyles),
        ("PipeFittingStyles", RengaApi.IProject.PipeFittingStyles),
        ("PipeAccessoryStyles", RengaApi.IProject.PipeAccessoryStyles),
        ("DuctStyles", RengaApi.IProject.DuctStyles),
        ("DuctFittingStyles", RengaApi.IProject.DuctFittingStyles),
        ("DuctAccessoryStyles", RengaApi.IProject.DuctAccessoryStyles),
        ("MechanicalEquipmentStyles", RengaApi.IProject.MechanicalEquipmentStyles),
        ("EquipmentStyles", RengaApi.IProject.EquipmentStyles),
        ("PlumbingFixtureStyles", RengaApi.IProject.PlumbingFixtureStyles),
        ("LightingFixtureStyles", RengaApi.IProject.LightingFixtureStyles),
        ("WiringAccessoryStyles", RengaApi.IProject.WiringAccessoryStyles),
        ("ElectricDistributionBoardStyles", RengaApi.IProject.ElectricDistributionBoardStyles),
        ("ElectricalConductorStyles", RengaApi.IProject.ElectricalConductorStyles),
        ("ElectricalCircuitLineStyles", RengaApi.IProject.ElectricalCircuitLineStyles),
        ("SystemStyles", RengaApi.IProject.SystemStyles),
        ("RebarStyles", RengaApi.IProject.RebarStyles),
        ("ReinforcementUnitStyles", RengaApi.IProject.ReinforcementUnitStyles),
    };

    /// <summary>
    /// Object type → its style collection and the object parameter that holds the style id (DoorStyleId...).
    /// A door or window without a style (style id 0) gets the category "Opening" in Renga: it is drawn as an empty
    /// opening (verified on Renga 9.3, 2026-10-19).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (string Collection, string Parameter)> TypeStyles =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["Door"] = ("DoorStyles", "DoorStyleId"),
            ["Window"] = ("WindowStyles", "WindowStyleId"),
            ["Column"] = ("ColumnStyles", "ColumnStyleId"),
            ["Beam"] = ("BeamStyles", "BeamStyleId"),
            ["Plate"] = ("PlateStyles", "PlateStyleId"),
            ["Element"] = ("ElementStyles", "ElementStyleId"),
            ["Hole"] = ("HoleStyles", "HoleStyleId"),
            ["Equipment"] = ("EquipmentStyles", "EquipmentStyleId"),
            ["MechanicalEquipment"] = ("MechanicalEquipmentStyles", "MechanicalEquipmentStyleId"),
            ["PlumbingFixture"] = ("PlumbingFixtureStyles", "PlumbingFixtureStyleId"),
            ["LightingFixture"] = ("LightingFixtureStyles", "LightingFixtureStyleId"),
            ["WiringAccessory"] = ("WiringAccessoryStyles", "WiringAccessoryStyleId"),
            ["ElectricDistributionBoard"] = ("ElectricDistributionBoardStyles", "DistributionBoardStyleId"),
            ["Pipe"] = ("PipeStyles", "PipeStyleId"),
            ["PipeFitting"] = ("PipeFittingStyles", "PipeFittingStyleId"),
            ["PipeAccessory"] = ("PipeAccessoryStyles", "PipeAccessoryStyleId"),
            ["Duct"] = ("DuctStyles", "DuctStyleId"),
            ["DuctFitting"] = ("DuctFittingStyles", "DuctFittingStyleId"),
            ["DuctAccessory"] = ("DuctAccessoryStyles", "DuctAccessoryStyleId"),
            ["ElectricalCircuitLine"] = ("ElectricalCircuitLineStyles", "ElectricalCircuitLineStyleId"),
        };

    /// <summary>Style collections in which IEntityCollection.Create can create a new style (Renga API documentation, IEntityCollection::Create).</summary>
    public static readonly IReadOnlySet<string> CreatableStyleCollections = new HashSet<string>(StringComparer.Ordinal)
    {
        "BeamStyles", "ColumnStyles", "DoorStyles", "DuctAccessoryStyles", "DuctFittingStyles", "DuctStyles",
        "ElectricalCircuitLineStyles", "ElectricalConductorStyles", "ElectricDistributionBoardStyles", "ElementStyles",
        "EquipmentStyles", "HoleStyles", "LightingFixtureStyles", "MechanicalEquipmentStyles", "PipeAccessoryStyles",
        "PipeFittingStyles", "PipeStyles", "PlateStyles", "PlumbingFixtureStyles", "RebarStyles", "WindowStyles",
        "WiringAccessoryStyles",
    };

    public static ComMember StyleCollection(string key) =>
        StyleCollections.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)) is { Member: { } m }
            ? m
            : throw BridgeException.InvalidArgument($"Unknown style collection '{key}'.", new { allowed = StyleCollections.Select(c => c.Key).ToArray() });

    /// <summary>Category collections of IProject (MEP categories).</summary>
    public static readonly IReadOnlyList<(string Key, ComMember Member)> CategoryCollections = new[]
    {
        ("EquipmentCategories", RengaApi.IProject.EquipmentCategories),
        ("MechanicalEquipmentCategories", RengaApi.IProject.MechanicalEquipmentCategories),
        ("PlumbingFixtureCategories", RengaApi.IProject.PlumbingFixtureCategories),
        ("PipeFittingCategories", RengaApi.IProject.PipeFittingCategories),
        ("PipeAccessoryCategories", RengaApi.IProject.PipeAccessoryCategories),
        ("DuctFittingCategories", RengaApi.IProject.DuctFittingCategories),
        ("DuctAccessoryCategories", RengaApi.IProject.DuctAccessoryCategories),
        ("LightingFixtureCategories", RengaApi.IProject.LightingFixtureCategories),
        ("WiringAccessoryCategories", RengaApi.IProject.WiringAccessoryCategories),
        ("ElectricDistributionBoardCategories", RengaApi.IProject.ElectricDistributionBoardCategories),
    };

    public static Guid EntityType(string name) =>
        RengaSdkConstants.EntityTypes.TryGetValue(name, out var g) ? g : throw new InvalidOperationException("Unknown SDK entity type " + name);

    /// <summary>Name of an entity type GUID, or "Unknown".</summary>
    public static string TypeName(string guidString) =>
        Guid.TryParse(guidString, out var g) && EntityTypeNames.TryGetValue(g, out var n) ? n : "Unknown";

    public static string TypeName(Guid g) => EntityTypeNames.TryGetValue(g, out var n) ? n : "Unknown";

    /// <summary>Resolves an entity type given as SDK name (case-insensitive) or GUID.</summary>
    public static Guid ResolveEntityType(string nameOrGuid)
    {
        if (Guid.TryParse(nameOrGuid, out var g))
        {
            return g;
        }

        if (EntityTypesCi.TryGetValue(nameOrGuid.Trim(), out g))
        {
            return g;
        }

        throw BridgeException.InvalidArgument($"Unknown object type '{nameOrGuid}'. Use an SDK name (e.g. Wall, Door, Room) or a type GUID.",
            new { value = nameOrGuid, suggestions = Suggest(nameOrGuid, RengaSdkConstants.EntityTypes.Keys) });
    }

    public static Guid ResolveQuantity(string nameOrGuid)
    {
        if (Guid.TryParse(nameOrGuid, out var g))
        {
            return g;
        }

        if (QuantitiesCi.TryGetValue(nameOrGuid.Trim(), out g))
        {
            return g;
        }

        throw BridgeException.InvalidArgument($"Unknown quantity '{nameOrGuid}'.",
            new { value = nameOrGuid, suggestions = Suggest(nameOrGuid, RengaSdkConstants.Quantities.Keys) });
    }

    public static string QuantityName(Guid g) => QuantityNames.TryGetValue(g, out var n) ? n : g.ToString("D");

    public static Guid ResolveParameter(string nameOrGuid)
    {
        if (Guid.TryParse(nameOrGuid, out var g))
        {
            return g;
        }

        if (ParametersCi.TryGetValue(nameOrGuid.Trim(), out g))
        {
            return g;
        }

        throw BridgeException.InvalidArgument($"Unknown parameter '{nameOrGuid}'. Use an SDK parameter name (e.g. WallHeight) or a GUID.",
            new { value = nameOrGuid, suggestions = Suggest(nameOrGuid, RengaSdkConstants.Parameters.Keys) });
    }

    public static string? ParameterSdkName(string guidString) =>
        Guid.TryParse(guidString, out var g) && ParameterNames.TryGetValue(g, out var n) ? n : null;

    public static bool SameGuid(string a, Guid b) => Guid.TryParse(a, out var g) && g == b;

    private static Dictionary<Guid, string> BuildReverse(IReadOnlyDictionary<string, Guid> source)
    {
        // Several SDK names may share one GUID; keep the first in alphabetical order for stability.
        var result = new Dictionary<Guid, string>();
        foreach (var kv in source.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            result.TryAdd(kv.Value, kv.Key);
        }

        return result;
    }

    private static string[] Suggest(string value, IEnumerable<string> names)
    {
        var v = value.Trim();
        return names.Where(n => n.Contains(v, StringComparison.OrdinalIgnoreCase) || v.Contains(n, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.Length).Take(8).ToArray();
    }
}
