using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Protocol;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Sets coordinates of model objects through the whitelisted record calls (<see cref="RecordCalls"/>):
/// <list type="bullet">
/// <item>baseline of linear objects: IMath.CreateLineSegment2D(Point2D, Point2D) → IBaseline2DObject.SetBaseline
/// (the approach of the open-source renga_ai project);</item>
/// <item>insertion point of objects on a level: IMath.CreatePlacement3D(Point3D, Vector3D, Vector3D) →
/// ILevelObject.SetPlacement; moving: ILevelObject.GetPlacement → IPlacement3D.GetCopy → Move(Vector3D).</item>
/// </list>
/// Every change is read back after the operation and reported in <c>verification</c>. None of this has been
/// confirmed on a live Renga yet; results carry <c>status: "unverified"</c> until it has.
/// </summary>
public static class PlacementWriter
{
    /// <summary>Largest accepted coordinate or displacement, mm (10 km).</summary>
    public const double MaxCoordinateMm = 10_000_000;

    private const double ToleranceMm = 0.5;

    public sealed record BaselineSpec(Point2D Start, Point2D End);

    public sealed record PointSpec(Point3D Origin, double RotationDeg);

    /// <summary>Reads <c>baseline: {start: {x, y}, end: {x, y}}</c> (mm), or null when absent.</summary>
    public static BaselineSpec? ReadBaseline(Params p)
    {
        var b = p.GetObject("baseline");
        if (b is null)
        {
            return null;
        }

        var start = Point(b, "start");
        var end = Point(b, "end");
        if (Math.Abs(start.X - end.X) < 1 && Math.Abs(start.Y - end.Y) < 1)
        {
            throw BridgeException.InvalidArgument("'baseline.start' and 'baseline.end' must be at least 1 mm apart.");
        }

        return new BaselineSpec(start, end);
    }

    /// <summary>Reads <c>placement: {x, y, z?, rotation_deg?}</c> (mm, degrees counter-clockwise in plan), or null.</summary>
    public static PointSpec? ReadPlacement(Params p)
    {
        var o = p.GetObject("placement");
        if (o is null)
        {
            return null;
        }

        return new PointSpec(
            new Point3D(Coord(o, "x", null), Coord(o, "y", null), Coord(o, "z", 0)),
            o.GetDouble("rotation_deg", 0, -360, 360));
    }

    public static void SetBaseline(RengaSession s, IComObject obj, BaselineSpec b)
    {
        var target = obj.QueryInterfaceByName(RengaApi.IBaseline2DObject.InterfaceName)
            ?? throw BridgeException.NotSupported("This object has no plan baseline (IBaseline2DObject); 'baseline' applies to walls and other linear objects.");
        var math = s.Application.GetRequiredObject(RengaApi.IApplication.Math);
        var curve = math.InvokeRecord(RengaApi.IMath.CreateLineSegment2D, b.Start, b.End) as IComObject
            ?? throw new BridgeException(ErrorCodes.OperationFailed, "IMath.CreateLineSegment2D returned no curve.", new { last_error = s.LastError() });
        target.Call(RengaApi.IBaseline2DObject.SetBaseline, curve);
    }

    /// <summary>Plan polyline: open (walls, stairs, ramps...) or closed contour (floors, roofs, rooms, openings...).</summary>
    public sealed record PathSpec(IReadOnlyList<Point2D> Points, bool Closed)
    {
        public double Length => Segments().Sum(seg => Math.Sqrt(Math.Pow(seg.B.X - seg.A.X, 2) + Math.Pow(seg.B.Y - seg.A.Y, 2)));

        public IEnumerable<(Point2D A, Point2D B)> Segments()
        {
            for (var i = 0; i + 1 < Points.Count; i++)
            {
                yield return (Points[i], Points[i + 1]);
            }

            if (Closed)
            {
                yield return (Points[^1], Points[0]);
            }
        }
    }

    public sealed record Line3DSpec(Point3D Start, Point3D End);

    public const int MaxPathPoints = 200;

    /// <summary>
    /// Reads <c>path: [{x, y}, ...]</c> (open polyline, ≥ 2 points) or <c>contour: [{x, y}, ...]</c> (closed, ≥ 3 points;
    /// the closing segment is added automatically), mm in plan. Returns null when neither is given.
    /// </summary>
    public static PathSpec? ReadPath(Params p)
    {
        if (p.Has("path") && p.Has("contour"))
        {
            throw BridgeException.InvalidArgument("Pass either 'path' (open polyline) or 'contour' (closed outline), not both.");
        }

        var closed = p.Has("contour");
        var name = closed ? "contour" : "path";
        if (!p.Has(name))
        {
            return null;
        }

        var points = p.GetObjectArray(name, MaxPathPoints).Select(o => new Point2D(Coord(o, "x", null), Coord(o, "y", null))).ToList();
        if (closed && points.Count > 3 && Near(points[0], points[^1]))
        {
            points.RemoveAt(points.Count - 1); // the closing point was repeated
        }

        if (points.Count < (closed ? 3 : 2))
        {
            throw BridgeException.InvalidArgument(closed ? "'contour' needs at least 3 points." : "'path' needs at least 2 points.");
        }

        var spec = new PathSpec(points, closed);
        foreach (var (a, b) in spec.Segments())
        {
            if (Math.Abs(a.X - b.X) < 1 && Math.Abs(a.Y - b.Y) < 1)
            {
                throw BridgeException.InvalidArgument($"Consecutive points of '{name}' must be at least 1 mm apart.", new { point = new { x = a.X, y = a.Y } });
            }
        }

        return spec;
    }

    /// <summary>Reads <c>baseline_3d: {start: {x, y, z}, end: {x, y, z}}</c> (beams and other 3D linear objects).</summary>
    public static Line3DSpec? ReadLine3D(Params p)
    {
        var b = p.GetObject("baseline_3d");
        if (b is null)
        {
            return null;
        }

        Point3D P(string n)
        {
            var o = b.GetObject(n) ?? throw BridgeException.InvalidArgument($"'baseline_3d.{n}' with x, y, z (mm) is required.");
            return new Point3D(Coord(o, "x", null), Coord(o, "y", null), Coord(o, "z", 0));
        }

        var start = P("start");
        var end = P("end");
        if (Math.Abs(start.X - end.X) < 1 && Math.Abs(start.Y - end.Y) < 1 && Math.Abs(start.Z - end.Z) < 1)
        {
            throw BridgeException.InvalidArgument("'baseline_3d.start' and 'baseline_3d.end' must be at least 1 mm apart.");
        }

        return new Line3DSpec(start, end);
    }

    /// <summary>Sets a polyline or contour: segments with IMath.CreateLineSegment2D, joined with CreateCompositeCurve2D.</summary>
    public static void SetPath(RengaSession s, IComObject obj, PathSpec path)
    {
        var target = obj.QueryInterfaceByName(RengaApi.IBaseline2DObject.InterfaceName)
            ?? throw BridgeException.NotSupported("This object has no plan baseline or contour (IBaseline2DObject).");
        var math = s.Application.GetRequiredObject(RengaApi.IApplication.Math);
        var segments = path.Segments()
            .Select(seg => math.InvokeRecord(RengaApi.IMath.CreateLineSegment2D, seg.A, seg.B) as IComObject
                ?? throw new BridgeException(ErrorCodes.OperationFailed, "IMath.CreateLineSegment2D returned no curve.", new { last_error = s.LastError() }))
            .ToArray();
        var curve = segments.Length == 1
            ? segments[0]
            : math.InvokeRecord(RengaApi.IMath.CreateCompositeCurve2D, (object)segments) as IComObject
                ?? throw new BridgeException(ErrorCodes.OperationFailed, "IMath.CreateCompositeCurve2D returned no curve.", new { last_error = s.LastError() });
        target.Call(RengaApi.IBaseline2DObject.SetBaseline, curve);
    }

    public static void SetLine3D(RengaSession s, IComObject obj, Line3DSpec line)
    {
        var target = obj.QueryInterfaceByName(RengaApi.IBaseline3DObject.InterfaceName)
            ?? throw BridgeException.NotSupported("This object has no 3D baseline (IBaseline3DObject); 'baseline_3d' applies to beams and similar objects.");
        var math = s.Application.GetRequiredObject(RengaApi.IApplication.Math);
        var curve = math.InvokeRecord(RengaApi.IMath.CreateLineSegment3D, line.Start, line.End) as IComObject
            ?? throw new BridgeException(ErrorCodes.OperationFailed, "IMath.CreateLineSegment3D returned no curve.", new { last_error = s.LastError() });
        target.Call(RengaApi.IBaseline3DObject.SetBaseline, curve);
    }

    /// <summary>Reads the polyline or contour back: start point, length and closedness.</summary>
    public static object VerifyPath(IComObject obj, PathSpec path)
    {
        var curve = obj.QueryInterfaceByName(RengaApi.IBaseline2DObject.InterfaceName)?.GetObject(RengaApi.IBaseline2DObject.GetBaseline);
        if (curve is null)
        {
            return new { status = "not_readable" };
        }

        var begin = curve.GetRecord<Point2D>(RengaApi.ICurve2D.GetBeginPoint);
        var length = curve.GetDouble(RengaApi.ICurve2D.GetLength);
        var closed = curve.GetBool(RengaApi.ICurve2D.IsClosed);
        var startsAtAPoint = path.Points.Any(pt => Near(pt, begin));
        var matches = Math.Abs(length - path.Length) < 1 && closed == path.Closed && startsAtAPoint;
        return new
        {
            status = matches ? "matches_request" : "differs_from_request",
            actual = new { begin = new { x = begin.X, y = begin.Y }, length_mm = length, closed },
            expected = new { length_mm = path.Length, closed = path.Closed },
        };
    }

    public static object VerifyLine3D(IComObject obj, Line3DSpec line)
    {
        var curve = obj.QueryInterfaceByName(RengaApi.IBaseline3DObject.InterfaceName)?.GetObject(RengaApi.IBaseline3DObject.GetBaseline);
        if (curve is null)
        {
            return new { status = "not_readable" };
        }

        var b = curve.GetRecord<Point3D>(RengaApi.ICurve3D.GetBeginPoint);
        var e = curve.GetRecord<Point3D>(RengaApi.ICurve3D.GetEndPoint);
        static bool Same(Point3D a, Point3D c) => Math.Abs(a.X - c.X) < ToleranceMm && Math.Abs(a.Y - c.Y) < ToleranceMm && Math.Abs(a.Z - c.Z) < ToleranceMm;
        return new
        {
            status = Same(b, line.Start) && Same(e, line.End) ? "matches_request" : "differs_from_request",
            actual = new { start = Xyz(b), end = Xyz(e) },
        };
    }

    /// <summary>True when a verification report says the geometry matches the request.</summary>
    public static bool Matches(object report) =>
        string.Equals(report.GetType().GetProperty("status")?.GetValue(report) as string, "matches_request", StringComparison.Ordinal);

    /// <summary>
    /// Placement3D for INewEntityArgs: x, y in plan from the project origin, z relative to the object's level.
    /// The SDK reference calls it "the global 3D placement", but on Renga 9.3 (2026-10-19) a column created on the
    /// +3600 level with z = 3600 got placement elevation 3600 above that level, i.e. z is level-relative.
    /// </summary>
    public static Placement3D ToCreationPlacement(PointSpec pt)
    {
        var rad = pt.RotationDeg * Math.PI / 180.0;
        return new Placement3D(
            new Point3D(pt.Origin.X, pt.Origin.Y, pt.Origin.Z),
            new Vector3D(Math.Cos(rad), Math.Sin(rad), 0),
            new Vector3D(0, 0, 1));
    }

    public static void SetPoint(RengaSession s, IComObject obj, PointSpec pt)
    {
        var lo = obj.QueryInterfaceByName(RengaApi.ILevelObject.InterfaceName)
            ?? throw BridgeException.NotSupported("This object is not placed on a level (ILevelObject); 'placement' cannot be set.");
        var math = s.Application.GetRequiredObject(RengaApi.IApplication.Math);
        var rad = pt.RotationDeg * Math.PI / 180.0;
        var placement = math.InvokeRecord(
                RengaApi.IMath.CreatePlacement3D,
                pt.Origin,
                new Vector3D(Math.Cos(rad), Math.Sin(rad), 0),
                new Vector3D(0, 0, 1)) as IComObject
            ?? throw new BridgeException(ErrorCodes.OperationFailed, "IMath.CreatePlacement3D returned no placement.", new { last_error = s.LastError() });
        lo.Call(RengaApi.ILevelObject.SetPlacement, placement);
    }

    /// <summary>Reads the baseline back and compares it with the requested one.</summary>
    public static object VerifyBaseline(IComObject obj, BaselineSpec b)
    {
        var line = LineOf(obj);
        if (line is null)
        {
            return new { status = "not_readable" };
        }

        var (begin, end) = line.Value;
        var matches = Near(begin, b.Start) && Near(end, b.End);
        return new
        {
            status = matches ? "matches_request" : "differs_from_request",
            actual = new { start = new { x = begin.X, y = begin.Y }, end = new { x = end.X, y = end.Y } },
        };
    }

    /// <summary>Reads the insertion point back (placement matrix, verified convention) and compares it.</summary>
    public static object VerifyPoint(IComObject obj, Point3D expected)
    {
        var origin = OriginOf(obj);
        if (origin is null)
        {
            return new { status = "not_readable" };
        }

        var o = origin.Value;
        var matches = Math.Abs(o.X - expected.X) < ToleranceMm && Math.Abs(o.Y - expected.Y) < ToleranceMm && Math.Abs(o.Z - expected.Z) < ToleranceMm;
        return new { status = matches ? "matches_request" : "differs_from_request", actual = new { x = o.X, y = o.Y, z = o.Z } };
    }

    /// <summary>bridge method <c>elements.move</c>: moves objects by (dx, dy, dz) mm in one operation.</summary>
    public static object Move(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var ids = p.GetIntArray("element_ids", ctx.Options.MaxDeleteItems, required: true).Distinct().ToList();
        var delta = new Vector3D(Coord(p, "dx", 0), Coord(p, "dy", 0), Coord(p, "dz", 0));
        if (ids.Count == 0)
        {
            throw BridgeException.InvalidArgument("'element_ids' must not be empty.");
        }

        if (delta == new Vector3D(0, 0, 0))
        {
            throw BridgeException.InvalidArgument("Nothing to do: dx, dy and dz are all 0.");
        }

        var plans = new List<MovePlan>();
        foreach (var id in ids)
        {
            s.Check();
            var obj = s.GetObjectOrThrow(id);
            var e = new ElementReader(s, id, obj);
            if (obj.GetBool(RengaApi.IModelObject.Pinned))
            {
                throw BridgeException.InvalidArgument($"Object {id} ({e.Name}) is pinned in Renga; nothing was moved.", new { element = e.Brief() });
            }

            if (obj.QueryInterfaceByName(RengaApi.IDoorParams.InterfaceName) is not null || obj.QueryInterfaceByName(RengaApi.IWindowParams.InterfaceName) is not null)
            {
                // Renga 9.3 ignores ILevelObject.SetPlacement for doors and windows (verified 2026-10-19); their
                // position is set only at creation (INewEntityArgs.Placement3D).
                throw BridgeException.NotSupported(
                    $"Object {id} ({e.Name}) is a door or window: Renga does not move dependent objects through the API. Delete it and create it again at the new point (renga_create_element with 'placement' and the host wall). Nothing was moved.",
                    new { element = e.Brief() });
            }

            var line = LineOf(obj);
            if (line is not null)
            {
                if (delta.Z != 0)
                {
                    throw BridgeException.NotSupported(
                        $"Object {id} ({e.Name}) is placed by a plan baseline; move it vertically by changing its vertical offset (parameter 'Смещение по вертикали') instead of dz. Nothing was moved.",
                        new { element = e.Brief() });
                }

                var (b0, b1) = line.Value;
                plans.Add(new MovePlan(e, "baseline", new BaselineSpec(b0, b1),
                    new BaselineSpec(new Point2D(b0.X + delta.X, b0.Y + delta.Y), new Point2D(b1.X + delta.X, b1.Y + delta.Y)), null, null));
                continue;
            }

            if (obj.QueryInterfaceByName(RengaApi.IBaseline2DObject.InterfaceName) is not null)
            {
                throw BridgeException.NotSupported($"Object {id} ({e.Name}) has a curved or composite baseline; only straight baselines can be moved. Nothing was moved.", new { element = e.Brief() });
            }

            var origin = OriginOf(obj)
                ?? throw BridgeException.NotSupported($"Object {id} ({e.Name}) has no readable placement (ILevelObject.GetPlacement); it cannot be moved. Nothing was moved.", new { element = e.Brief() });
            plans.Add(new MovePlan(e, "placement", null, null, origin, new Point3D(origin.X + delta.X, origin.Y + delta.Y, origin.Z + delta.Z)));
        }

        var planned = plans.Select(Describe).ToList();
        var warnings = new List<string>();
        if (dryRun)
        {
            return new { dry_run = true, status = "valid", delta = new { dx = delta.X, dy = delta.Y, dz = delta.Z }, planned, warnings };
        }

        OperationRunner.Run(s, () =>
        {
            foreach (var plan in plans)
            {
                var obj = s.GetObjectOrThrow(plan.Element.Id);
                object report;
                if (plan.NewBaseline is not null)
                {
                    SetBaseline(s, obj, plan.NewBaseline);
                    report = VerifyBaseline(obj, plan.NewBaseline);
                }
                else
                {
                    var lo = obj.QueryInterfaceByName(RengaApi.ILevelObject.InterfaceName)!;
                    var copy = lo.GetRequiredObject(RengaApi.ILevelObject.GetPlacement).GetRequiredObject(RengaApi.IPlacement3D.GetCopy);
                    copy.InvokeRecord(RengaApi.IPlacement3D.Move, delta);
                    lo.Call(RengaApi.ILevelObject.SetPlacement, copy);
                    report = VerifyPoint(obj, plan.NewOrigin!.Value);
                }

                if (!Matches(report))
                {
                    throw new BridgeException(ErrorCodes.OperationFailed,
                        $"Renga did not move object {plan.Element.Id} ({plan.Element.Name}); nothing was moved (the operation was rolled back).",
                        new { element = plan.Element.Brief(), verification = report });
                }
            }
        });

        var verification = plans.Select(plan =>
        {
            var obj = s.GetObjectOrThrow(plan.Element.Id);
            var check = plan.NewBaseline is not null ? VerifyBaseline(obj, plan.NewBaseline) : VerifyPoint(obj, plan.NewOrigin!.Value);
            return new { element_id = plan.Element.Id, check };
        }).ToList();

        return new
        {
            dry_run = false,
            status = "applied",
            delta = new { dx = delta.X, dy = delta.Y, dz = delta.Z },
            planned,
            verification,
            warnings,
        };
    }

    private sealed record MovePlan(ElementReader Element, string Method, BaselineSpec? OldBaseline, BaselineSpec? NewBaseline, Point3D? OldOrigin, Point3D? NewOrigin);

    private static object Describe(MovePlan m) => m.Method == "baseline"
        ? new
        {
            element = m.Element.Brief(),
            method = "baseline (IBaseline2DObject.SetBaseline)",
            from = (object)new { start = Xy(m.OldBaseline!.Start), end = Xy(m.OldBaseline.End) },
            to = (object)new { start = Xy(m.NewBaseline!.Start), end = Xy(m.NewBaseline.End) },
        }
        : new
        {
            element = m.Element.Brief(),
            method = "placement (IPlacement3D.Move + ILevelObject.SetPlacement)",
            from = (object)Xyz(m.OldOrigin!.Value),
            to = (object)Xyz(m.NewOrigin!.Value),
        };

    private static object Xy(Point2D p) => new { x = p.X, y = p.Y };

    private static object Xyz(Point3D p) => new { x = p.X, y = p.Y, z = p.Z };

    /// <summary>Begin and end of a straight 2D baseline, or null when the object has none (or it is not a line segment).</summary>
    private static (Point2D Begin, Point2D End)? LineOf(IComObject obj)
    {
        var b2 = obj.QueryInterfaceByName(RengaApi.IBaseline2DObject.InterfaceName);
        var curve = b2?.GetObject(RengaApi.IBaseline2DObject.GetBaseline);
        if (curve is null || curve.GetInt(RengaApi.ICurve2D.Curve2DType) != (int)Curve2DType.Curve2DType_LineSegment)
        {
            return null;
        }

        return (curve.GetRecord<Point2D>(RengaApi.ICurve2D.GetBeginPoint), curve.GetRecord<Point2D>(RengaApi.ICurve2D.GetEndPoint));
    }

    /// <summary>Origin of the object placement from ITransform3D (row-vector convention, verified on Renga 9.3).</summary>
    private static Point3D? OriginOf(IComObject obj)
    {
        var lo = obj.QueryInterfaceByName(RengaApi.ILevelObject.InterfaceName);
        var transform = lo?.GetObject(RengaApi.ILevelObject.GetPlacement)?.GetObject(RengaApi.IPlacement3D.GetTransformFrom);
        if (transform is null)
        {
            return null;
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

        var p = PlacementReader.Interpret(m);
        return p.Convention is "translation_in_last_row" or "zero_translation" && p.Origin is not null
            ? new Point3D(p.Origin.X, p.Origin.Y, p.Origin.Z)
            : null;
    }

    private static bool Near(Point2D a, Point2D b) => Math.Abs(a.X - b.X) < ToleranceMm && Math.Abs(a.Y - b.Y) < ToleranceMm;

    private static Point2D Point(Params parent, string name)
    {
        var o = parent.GetObject(name) ?? throw BridgeException.InvalidArgument($"'{name}' with x and y (mm) is required.", new { field = name });
        return new Point2D(Coord(o, "x", null), Coord(o, "y", null));
    }

    private static double Coord(Params p, string name, double? defaultValue) => p.GetDouble(name, defaultValue, -MaxCoordinateMm, MaxCoordinateMm);
}
