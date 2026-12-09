using RengaMcp.Bridge.Com.Generated;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// The single place where units at the MCP boundary are defined.
///
/// Properties (IProperty) and quantities (IQuantity) are read and written with an explicit
/// unit argument, so Renga itself converts values; the bridge always asks for:
///   length / elevation  → millimetres  (LengthUnit_Millimeters)
///   area                → square metres (AreaUnit_Meters2)
///   volume              → cubic metres  (VolumeUnit_Meters3)
///   mass                → kilograms     (MassUnit_Kilograms)
///   angle               → degrees       (AngleUnit_Degrees)
///
/// Parameters (IParameter) have no unit argument in the API. Their raw values are returned
/// unchanged; only ParameterType_Length is documented (how-to-parameters example: WallHeight
/// "+1000" = 1 metre; style example PipeOutsideDiameter "+100") and reported as millimetres.
///
/// ILevel.Elevation and ILevelObject elevations are millimetres: the SDK sample ModelObjects prints
/// ILevel.Elevation and ILevelObject.ElevationAboveLevel with "mm", and the ILevelObject reference states
/// ElevationAboveLevel = placement elevation + vertical offset, so PlacementElevation and VerticalOffset
/// share that unit.
/// </summary>
public static class Units
{
    /// <summary>Note attached to ILevelObject values.</summary>
    public const string LevelObjectNote =
        "mm: the Renga SDK sample ModelObjects prints ILevelObject.ElevationAboveLevel in mm, and the ILevelObject reference defines it as PlacementElevation + VerticalOffset.";

    public const string Millimetre = "mm";
    public const string SquareMetre = "m2";
    public const string CubicMetre = "m3";
    public const string Kilogram = "kg";
    public const string Degree = "deg";

    public const int ApiLength = (int)LengthUnit.LengthUnit_Millimeters;
    public const int ApiArea = (int)AreaUnit.AreaUnit_Meters2;
    public const int ApiVolume = (int)VolumeUnit.VolumeUnit_Meters3;
    public const int ApiMass = (int)MassUnit.MassUnit_Kilograms;
    public const int ApiAngle = (int)AngleUnit.AngleUnit_Degrees;

    /// <summary>Unit of a property value at the MCP boundary (null for unit-less types).</summary>
    public static string? ForPropertyType(PropertyType type) => type switch
    {
        PropertyType.PropertyType_Length => Millimetre,
        PropertyType.PropertyType_Area => SquareMetre,
        PropertyType.PropertyType_Volume => CubicMetre,
        PropertyType.PropertyType_Mass => Kilogram,
        PropertyType.PropertyType_Angle => Degree,
        _ => null,
    };

    /// <summary>Unit of a quantity value at the MCP boundary (null for counts / unknown).</summary>
    public static string? ForQuantityType(QuantityType type) => type switch
    {
        QuantityType.QuantityType_Length or QuantityType.QuantityType_Elevation => Millimetre,
        QuantityType.QuantityType_Area => SquareMetre,
        QuantityType.QuantityType_Volume => CubicMetre,
        QuantityType.QuantityType_Mass => Kilogram,
        QuantityType.QuantityType_Angle => Degree,
        _ => null,
    };

    /// <summary>
    /// Unit of a raw parameter value. Returns (unit, confirmed, note).
    /// </summary>
    public static (string? Unit, bool Confirmed, string? Note) ForParameterType(ParameterType type) => type switch
    {
        ParameterType.ParameterType_Length => (Millimetre, true, "Documented by the official example (how-to-parameters: WallHeight + 1000 = 1 m)."),
        ParameterType.ParameterType_Angle or ParameterType.ParameterType_Elevation or ParameterType.ParameterType_Area
            or ParameterType.ParameterType_Volume or ParameterType.ParameterType_Mass or ParameterType.ParameterType_Temperature
            or ParameterType.ParameterType_Density or ParameterType.ParameterType_ThermalConductivity
            or ParameterType.ParameterType_Voltage or ParameterType.ParameterType_Pressure
            => (null, false, "Raw API value; the API does not document the unit for this parameter type."),
        _ => (null, true, null),
    };

    public static string ShortName(PropertyType t) => t.ToString().Replace("PropertyType_", string.Empty, StringComparison.Ordinal);

    public static string ShortName(ParameterType t) => t.ToString().Replace("ParameterType_", string.Empty, StringComparison.Ordinal);

    public static string ShortName(ParameterValueType t) => t.ToString().Replace("ParameterValueType_", string.Empty, StringComparison.Ordinal);

    public static string ShortName(QuantityType t) => t.ToString().Replace("QuantityType_", string.Empty, StringComparison.Ordinal);
}
