using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>A 3D vector or point.</summary>
public sealed record Vec3(double X, double Y, double Z);

/// <summary>Interpretation of a placement transform matrix.</summary>
/// <param name="Matrix">Rows of the 4x4 matrix, element [r][c] = ITransform3D.GetElement(r, c).</param>
/// <param name="Convention">translation_in_last_column, translation_in_last_row, zero_translation or not_affine.</param>
/// <param name="Origin">Origin of the local coordinate system, or null when it cannot be determined.</param>
/// <param name="AxisX">X axis, or null when the axis orientation is ambiguous.</param>
/// <param name="AxisY">Y axis, or null when ambiguous.</param>
/// <param name="AxisZ">Z axis, or null when ambiguous.</param>
public sealed record PlacementInterpretation(double[][] Matrix, string Convention, Vec3? Origin, Vec3? AxisX, Vec3? AxisY, Vec3? AxisZ);

/// <summary>
/// Reads the placement of a level object without COM structures. <c>IPlacement3D.Origin/AxisX</c> return
/// Point3D/Vector3D structures (not usable through late binding), but the placement also exposes
/// <c>GetTransformFrom()</c> → <c>ITransform3D</c> ("transform from the current coordinate system to the global
/// (in relation to the current) coordinate system", a 4x4 matrix) whose elements are read with
/// <c>GetElement(int row, int column)</c> → double. The SDK does not document whether the matrix uses
/// column or row vectors, so the convention is detected from where the translation sits (row vectors were
/// verified on Renga 9.3) and cross-checked against <c>ILevelObject.PlacementElevation</c>.
/// </summary>
public static class PlacementReader
{
    private const double Epsilon = 1e-9;

    /// <summary>Reads <c>ILevelObject.GetPlacement()</c>; returns null when the object has no 3D placement.</summary>
    public static object? Read(IComObject levelObject, double? placementElevationMm, double? levelElevationMm)
    {
        IComObject? placement;
        IComObject? transform;
        bool? orthogonal = null;
        try
        {
            placement = levelObject.GetObject(RengaApi.ILevelObject.GetPlacement);
            if (placement is null)
            {
                return null;
            }

            orthogonal = placement.GetBool(RengaApi.IPlacement3D.IsOrthogonal);
            transform = placement.GetObject(RengaApi.IPlacement3D.GetTransformFrom);
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.NotSupported or ErrorCodes.ApiMismatch)
        {
            return new { status = "unavailable", reason = ex.Message };
        }

        if (transform is null)
        {
            return new { status = "unavailable", reason = "IPlacement3D.GetTransformFrom returned null." };
        }

        var m = new double[4][];
        for (var r = 0; r < 4; r++)
        {
            m[r] = new double[4];
            for (var c = 0; c < 4; c++)
            {
                m[r][c] = transform.GetDouble(RengaApi.ITransform3D.GetElement, r, c);
            }
        }

        var p = Interpret(m);
        var direct = DirectOrigin(placement);
        bool? directMatches = p.Origin is not null && direct is Point3D d
            ? Math.Abs(d.X - p.Origin.X) < 0.5 && Math.Abs(d.Y - p.Origin.Y) < 0.5 && Math.Abs(d.Z - p.Origin.Z) < 0.5
            : null;
        bool? Near(double? expected) => p.Origin is not null && expected is double v ? Math.Abs(p.Origin.Z - v) < 0.5 : null;
        var levelFrame = Near(placementElevationMm);
        var globalFrame = Near(placementElevationMm + levelElevationMm);
        var frame = levelFrame == true && globalFrame != true ? "level"
            : globalFrame == true && levelFrame != true ? "global"
            : levelFrame == true && globalFrame == true ? "level_or_global (level elevation is 0)"
            : "unknown";
        return new
        {
            // Verified on Renga 9.3.32980 (2026-10-17): a door in Cottage.rnp returned translation (0, 4850, 0)
            // in the last row, matching its position measured in Renga from the project origin.
            status = p.Convention == "translation_in_last_row" || p.Convention == "zero_translation" ? "verified" : "unverified",
            source = "ILevelObject.GetPlacement → IPlacement3D.GetTransformFrom → ITransform3D.GetElement(row, column)",
            matrix_from_local = p.Matrix,
            convention = p.Convention,
            origin = p.Origin,
            axis_x = p.AxisX,
            axis_y = p.AxisY,
            axis_z = p.AxisZ,
            is_orthogonal = orthogonal,
            units = "mm (verified on Renga 9.3)",
            frame,
            check = new
            {
                origin_z_equals_placement_elevation = levelFrame,
                origin_z_equals_level_plus_placement_elevation = globalFrame,
                // IPlacement3D.Origin read directly (Point3D record through the vtable); null when unavailable.
                origin_equals_direct_origin = directMatches,
            },
            note = "Plan coordinates (x, y) are millimetres from the project origin; z is relative to the object's level and does NOT include the vertical offset (Смещение по вертикали) — use vertical_extent for the bottom and top of the object. Verified on Renga 9.3: ITransform3D stores the translation in the last row (row vectors). Other conventions are reported as 'unverified'.",
        };
    }

    private static Point3D? DirectOrigin(IComObject placement)
    {
        try
        {
            return placement.GetRecord<Point3D>(RengaApi.IPlacement3D.Origin);
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.NotSupported or ErrorCodes.ApiMismatch or ErrorCodes.TypeMismatch)
        {
            return null;
        }
    }

    /// <summary>
    /// Interprets an affine 4x4 matrix. With column vectors the translation is in the last column and the
    /// last row is (0, 0, 0, 1); with row vectors it is the other way round. When the translation is zero both
    /// readings coincide for the origin, and the axes are reported only if the rotation block is symmetric
    /// (then both readings give the same axes).
    /// </summary>
    public static PlacementInterpretation Interpret(double[][] m)
    {
        ArgumentNullException.ThrowIfNull(m);
        if (m.Length != 4 || m.Any(r => r.Length != 4))
        {
            throw new ArgumentException("A 4x4 matrix is expected.", nameof(m));
        }

        bool Zero(double v) => Math.Abs(v) < Epsilon * Math.Max(1.0, Scale(m));
        var unitCorner = Math.Abs(m[3][3] - 1.0) < 1e-9;
        var lastRowAffine = unitCorner && Zero(m[3][0]) && Zero(m[3][1]) && Zero(m[3][2]);
        var lastColAffine = unitCorner && Zero(m[0][3]) && Zero(m[1][3]) && Zero(m[2][3]);
        Vec3 Column(int c) => new(m[0][c], m[1][c], m[2][c]);
        Vec3 Row(int r) => new(m[r][0], m[r][1], m[r][2]);

        if (lastRowAffine && !lastColAffine)
        {
            return new PlacementInterpretation(m, "translation_in_last_column", Column(3), Column(0), Column(1), Column(2));
        }

        if (lastColAffine && !lastRowAffine)
        {
            return new PlacementInterpretation(m, "translation_in_last_row", Row(3), Row(0), Row(1), Row(2));
        }

        if (lastRowAffine && lastColAffine)
        {
            var symmetric = Zero(m[0][1] - m[1][0]) && Zero(m[0][2] - m[2][0]) && Zero(m[1][2] - m[2][1]);
            return symmetric
                ? new PlacementInterpretation(m, "zero_translation", new Vec3(0, 0, 0), Column(0), Column(1), Column(2))
                : new PlacementInterpretation(m, "zero_translation", new Vec3(0, 0, 0), null, null, null);
        }

        return new PlacementInterpretation(m, "not_affine", null, null, null, null);
    }

    private static double Scale(double[][] m) => m.SelectMany(r => r).Select(Math.Abs).Max();
}
