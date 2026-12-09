using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Geometry that needs COM records (<see cref="RecordCalls"/>): the baseline of linear objects (walls,
/// beams, pipes...), the bounding box computed from the exported 3D mesh of an object and the bounding box
/// of the whole model. Verified on Renga 9.3.32980 (Cottage.rnp, 2026-10-19): the 2D baseline of a wall and the
/// mesh box of the door it hosts are in project plan coordinates (mm) and agree with each other, with the
/// door's insertion point and with the elevation quantities. The 3D baseline and the model box are not yet
/// cross-checked and stay "unverified".
/// </summary>
public static class ShapeReader
{
    public const int DefaultMaxVertices = 50_000;
    private const string Unverified = "unverified";
    private const string Verified = "verified";

    /// <summary>
    /// Baseline of an object implementing IBaseline2DObject (plan curve) or IBaseline3DObject (3D curve).
    /// Returns null when the object has no baseline.
    /// </summary>
    public static object? Baseline(ElementReader e)
    {
        var b2 = e.ComObject.QueryInterfaceByName(RengaApi.IBaseline2DObject.InterfaceName);
        if (b2 is not null)
        {
            return Guarded(() =>
            {
                var curve = b2.GetObject(RengaApi.IBaseline2DObject.GetBaseline);
                if (curve is null)
                {
                    return null;
                }

                var begin = curve.GetRecord<Point2D>(RengaApi.ICurve2D.GetBeginPoint);
                var end = curve.GetRecord<Point2D>(RengaApi.ICurve2D.GetEndPoint);
                return new
                {
                    status = Verified,
                    source = "IBaseline2DObject.GetBaseline → ICurve2D.GetBeginPoint/GetEndPoint (vtable record call)",
                    dimension = "2d",
                    curve_type = CurveType2D(curve.GetInt(RengaApi.ICurve2D.Curve2DType)),
                    begin = new { x = begin.X, y = begin.Y },
                    end = new { x = end.X, y = end.Y },
                    length_mm = curve.GetDouble(RengaApi.ICurve2D.GetLength),
                    note = "Plan coordinates in mm from the project origin (verified on Renga 9.3: a wall baseline agreed with the insertion point and mesh of the door it hosts). The baseline is the wall's reference line; where the wall body lies relative to it is the parameter WallPositionRelativeToBaseline.",
                };
            });
        }

        var b3 = e.ComObject.QueryInterfaceByName(RengaApi.IBaseline3DObject.InterfaceName);
        if (b3 is not null)
        {
            return Guarded(() =>
            {
                var curve = b3.GetObject(RengaApi.IBaseline3DObject.GetBaseline);
                if (curve is null)
                {
                    return null;
                }

                var begin = curve.GetRecord<Point3D>(RengaApi.ICurve3D.GetBeginPoint);
                var end = curve.GetRecord<Point3D>(RengaApi.ICurve3D.GetEndPoint);
                return new
                {
                    status = Unverified,
                    source = "IBaseline3DObject.GetBaseline → ICurve3D.GetBeginPoint/GetEndPoint (vtable record call)",
                    dimension = "3d",
                    curve_type = curve.GetInt(RengaApi.ICurve3D.Curve3DType),
                    begin = new { x = begin.X, y = begin.Y, z = begin.Z },
                    end = new { x = end.X, y = end.Y, z = end.Z },
                    length_mm = curve.GetDouble(RengaApi.ICurve3D.GetLength),
                    note = "Coordinates in mm; the frame (level or global) is not yet confirmed on a live Renga.",
                };
            });
        }

        return null;
    }

    /// <summary>
    /// Axis-aligned bounding box of the exported 3D geometry of objects (IProject.DataExporter.GetObjects3D →
    /// IMesh → IGrid.GetVertexComponents). One cross-process call per vertex, hence the vertex limit.
    /// </summary>
    public static Dictionary<int, object> MeshBoundingBoxes(RengaSession s, IReadOnlySet<int> ids, int maxVertices)
    {
        var result = new Dictionary<int, object>();
        var exporter = s.Project.GetRequiredObject(RengaApi.IProject.DataExporter);
        var objects = exporter.GetRequiredObject(RengaApi.IDataExporter.GetObjects3D);
        var count = objects.GetInt(RengaApi.IExportedObject3DCollection.Count);
        var budget = maxVertices;
        for (var i = 0; i < count && result.Count < ids.Count; i++)
        {
            s.Check();
            var exported = objects.GetObject(RengaApi.IExportedObject3DCollection.Get, i);
            if (exported is null)
            {
                continue;
            }

            var id = exported.GetInt(RengaApi.IExportedObject3D.ModelObjectId);
            if (!ids.Contains(id))
            {
                continue;
            }

            result[id] = BoxOf(s, exported, ref budget, maxVertices);
        }

        foreach (var id in ids.Where(id => !result.ContainsKey(id)))
        {
            result[id] = new { status = "no_geometry", note = "The object has no exported 3D geometry (IDataExporter.GetObjects3D)." };
        }

        return result;
    }

    private static object BoxOf(RengaSession s, IComObject exported, ref int budget, int maxVertices)
    {
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        var vertices = 0;
        var truncated = false;
        var meshes = exported.GetInt(RengaApi.IExportedObject3D.MeshCount);
        for (var m = 0; m < meshes && !truncated; m++)
        {
            var mesh = exported.GetRequiredObject(RengaApi.IExportedObject3D.GetMesh, m);
            var grids = mesh.GetInt(RengaApi.IMesh.GridCount);
            for (var g = 0; g < grids && !truncated; g++)
            {
                var grid = mesh.GetRequiredObject(RengaApi.IMesh.GetGrid, g);
                var n = grid.GetInt(RengaApi.IGrid.VertexCount);
                for (var v = 0; v < n; v++)
                {
                    if (budget <= 0)
                    {
                        truncated = true;
                        break;
                    }

                    if ((v & 255) == 0)
                    {
                        s.Check();
                    }

                    var xyz = (float[])grid.InvokeRecord(RengaApi.IGrid.GetVertexComponents, v)!;
                    budget--;
                    vertices++;
                    minX = Math.Min(minX, xyz[0]);
                    minY = Math.Min(minY, xyz[1]);
                    minZ = Math.Min(minZ, xyz[2]);
                    maxX = Math.Max(maxX, xyz[0]);
                    maxY = Math.Max(maxY, xyz[1]);
                    maxZ = Math.Max(maxZ, xyz[2]);
                }
            }
        }

        if (vertices == 0)
        {
            return new { status = "no_geometry", meshes };
        }

        return new
        {
            status = truncated ? "truncated" : Verified,
            source = "IProject.DataExporter.GetObjects3D → IMesh → IGrid.GetVertexComponents (vtable call, float precision)",
            min = new { x = Round(minX), y = Round(minY), z = Round(minZ) },
            max = new { x = Round(maxX), y = Round(maxY), z = Round(maxZ) },
            size = new { x = Round(maxX - minX), y = Round(maxY - minY), z = Round(maxZ - minZ) },
            vertices_read = vertices,
            meshes,
            note = truncated
                ? $"Stopped after {maxVertices} vertices (max_vertices); the box covers only part of the object."
                : "mm in project coordinates, z from ±0.000 (verified on Renga 9.3: a door's mesh box matched its insertion point, width and vertical_extent). Doors and windows may include frames beyond the opening.",
        };
    }

    /// <summary>IModel.GetBoundingBox of the whole model, or an explanation when it cannot be read.</summary>
    public static object ModelBoundingBox(RengaSession s) => Guarded(() =>
    {
        var cube = s.Project.GetRequiredObject(RengaApi.IProject.Model).GetRecord<Cube>(RengaApi.IModel.GetBoundingBox);
        return new
        {
            status = Unverified,
            source = "IModel.GetBoundingBox (vtable record call)",
            min = new { x = cube.Min.X, y = cube.Min.Y, z = cube.Min.Z },
            max = new { x = cube.Max.X, y = cube.Max.Y, z = cube.Max.Z },
            note = "Expected: mm in project coordinates; not yet confirmed on a live Renga.",
        };
    })!;

    private static object? Guarded(Func<object?> read)
    {
        try
        {
            return read();
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.ApiMismatch or ErrorCodes.NotSupported)
        {
            return new { status = "unavailable", reason = ex.Message, code = ex.Code };
        }
    }

    private static string CurveType2D(int t) => t switch
    {
        (int)Curve2DType.Curve2DType_LineSegment => "line_segment",
        (int)Curve2DType.Curve2DType_Arc => "arc",
        (int)Curve2DType.Curve2DType_PolyCurve => "poly_curve",
        _ => "undefined",
    };

    private static double Round(double v) => Math.Round(v, 1);
}
