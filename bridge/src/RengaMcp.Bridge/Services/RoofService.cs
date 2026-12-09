using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Roof slopes (IRoofSlopes): one entry per contour edge — edge shape (single slope or gable), slope angle,
/// slope level and overhang. Units follow the guidance of the open-source rnpmcp project (angles in degrees,
/// levels and overhangs in mm); they are reported as unverified until confirmed against the Renga UI.
/// </summary>
public static class RoofService
{
    public static object? Slopes(IComObject modelObject)
    {
        var slopes = modelObject.QueryInterfaceByName(RengaApi.IRoofSlopes.InterfaceName);
        if (slopes is null)
        {
            return null;
        }

        var count = slopes.GetInt(RengaApi.IRoofSlopes.Count);
        return new
        {
            units = new { angle = "degrees (unverified)", level = "mm (unverified)", overhang = "mm (unverified)" },
            note = "Index i is the i-th edge of the roof contour (its baseline), counted from the contour start point.",
            edges = Enumerable.Range(0, count).Select(i =>
            {
                var shape = slopes.GetInt(RengaApi.IRoofSlopes.GetRoofEdgeShape, i);
                return new
                {
                    index = i,
                    shape = shape == (int)RoofEdgeShape.RoofEdgeShape_Gable ? "gable" : "single_slope",
                    slope_angle = shape == (int)RoofEdgeShape.RoofEdgeShape_Gable ? (double?)null : slopes.GetDouble(RengaApi.IRoofSlopes.GetSlopeAngle, i),
                    slope_level = shape == (int)RoofEdgeShape.RoofEdgeShape_Gable ? (double?)null : slopes.GetDouble(RengaApi.IRoofSlopes.GetSlopeLevel, i),
                    overhang = slopes.GetDouble(RengaApi.IRoofSlopes.GetOverhang, i),
                };
            }).ToList(),
        };
    }

    /// <summary>bridge method <c>roof.set_slopes</c>: changes edges of one roof in one operation.</summary>
    public static object SetSlopes(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var e = ElementService.ResolveOne(s, p);
        var slopes = e.ComObject.QueryInterfaceByName(RengaApi.IRoofSlopes.InterfaceName)
            ?? throw BridgeException.NotSupported($"{e.Name} ({e.TypeName}) has no roof slopes (IRoofSlopes).", new { element = e.Brief() });
        var count = slopes.GetInt(RengaApi.IRoofSlopes.Count);
        var edits = p.GetObjectArray("edges", 200).Select(o =>
        {
            var index = o.GetInt("index", null, 0, count - 1);
            var shape = o.GetOptionalString("shape", 16);
            if (shape is not null and not ("gable" or "single_slope"))
            {
                throw BridgeException.InvalidArgument("'shape' must be 'gable' or 'single_slope'.");
            }

            return new
            {
                index,
                shape,
                angle = o.Has("slope_angle") ? o.GetDouble("slope_angle", null, 0, 89) : (double?)null,
                level = o.Has("slope_level") ? o.GetDouble("slope_level", null, -100_000, 100_000) : (double?)null,
                overhang = o.Has("overhang") ? o.GetDouble("overhang", null, 0, 10_000) : (double?)null,
            };
        }).ToList();
        if (edits.Count == 0)
        {
            throw BridgeException.InvalidArgument("'edges' must not be empty.");
        }

        if (edits.Any(x => x.shape == "gable" && (x.angle is not null || x.level is not null)))
        {
            throw BridgeException.InvalidArgument("A gable edge has no slope angle or slope level.");
        }

        var before = Slopes(e.ComObject);
        if (dryRun)
        {
            return new { dry_run = true, status = "valid", element = e.Brief(), before, edits };
        }

        OperationRunner.Run(s, () =>
        {
            foreach (var x in edits)
            {
                if (x.shape is not null)
                {
                    slopes.Call(RengaApi.IRoofSlopes.SetRoofEdgeShape, x.index,
                        x.shape == "gable" ? (int)RoofEdgeShape.RoofEdgeShape_Gable : (int)RoofEdgeShape.RoofEdgeShape_SingleSlope);
                }

                if (x.angle is double a)
                {
                    slopes.Call(RengaApi.IRoofSlopes.SetSlopeAngle, x.index, a);
                }

                if (x.level is double l)
                {
                    slopes.Call(RengaApi.IRoofSlopes.SetSlopeLevel, x.index, l);
                }

                if (x.overhang is double h)
                {
                    slopes.Call(RengaApi.IRoofSlopes.SetOverhang, x.index, h);
                }
            }
        });

        var obj = s.GetObjectOrThrow(e.Id);
        return new { dry_run = false, status = "applied", element = e.Brief(), before, after = Slopes(obj), edits };
    }
}
