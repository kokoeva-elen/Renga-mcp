using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Diagnostics used by <c>--smoke</c> against a live Renga for points the SDK does not document
/// precisely. Read-only; the results are written to the smoke report.
/// </summary>
public static class SmokeProbes
{
    /// <summary>
    /// Which GUID string forms IQuantityContainer.GetS accepts. The bridge sends the SDK form (braced, upper case);
    /// the older RengaSoftware/SampleScripts used the plain form.
    /// </summary>
    public static object GuidFormats(RequestContext ctx, int elementId)
    {
        var s = ctx.Renga;
        var obj = s.GetObjectOrThrow(elementId);
        var e = new ElementReader(s, elementId, obj);
        var container = obj.GetObject(RengaApi.IModelObject.GetQuantities);
        if (container is null)
        {
            return new { skipped = true, reason = "The element has no quantity container." };
        }

        var type = Guid.TryParse(e.TypeId, out var t) ? t : (Guid?)null;
        Guid? quantity = null;
        foreach (var id in QuantityReader.CandidateIds(type, probeAll: false))
        {
            if (container.GetObject(RengaApi.IQuantityContainer.GetS, GuidArg.Braced(id)) is not null)
            {
                quantity = id;
                break;
            }
        }

        if (quantity is not Guid q)
        {
            return new { skipped = true, reason = "No supported quantity found for this element." };
        }

        object Probe(string form)
        {
            try
            {
                return container.GetObject(RengaApi.IQuantityContainer.GetS, form) is not null ? "found" : "null";
            }
            catch (BridgeException ex)
            {
                return "error " + ex.Code;
            }
        }

        return new
        {
            element_type = e.TypeName,
            quantity = Catalog.QuantityName(q),
            sdk_braced_upper = Probe(GuidArg.Braced(q)),
            braced_lower = Probe(q.ToString("B")),
            plain = Probe(q.ToString("D")),
        };
    }

    /// <summary>Compares quantities found through the SDK entity-type table with a probe of all SDK quantities.</summary>
    public static object QuantityTable(RequestContext ctx, int elementId)
    {
        var s = ctx.Renga;
        var obj = s.GetObjectOrThrow(elementId);
        var e = new ElementReader(s, elementId, obj);
        var container = obj.GetObject(RengaApi.IModelObject.GetQuantities);
        if (container is null)
        {
            return new { skipped = true, reason = "The element has no quantity container." };
        }

        var type = Guid.TryParse(e.TypeId, out var t) ? t : (Guid?)null;
        var byTable = QuantityReader.ReadAll(container, s, type).Select(q => q.Id).ToHashSet(StringComparer.Ordinal);
        var all = QuantityReader.ReadAll(container, s, type, probeAll: true).Select(q => q.Id).ToList();
        return new
        {
            element_type = e.TypeName,
            type_in_sdk_table = type is Guid g && RengaSdkConstants.QuantitiesByEntityType.ContainsKey(g),
            found_by_table = byTable.Count,
            found_by_probing_all = all.Count,
            missing_from_sdk_table = all.Where(id => !byTable.Contains(id)).ToList(),
        };
    }

    /// <summary>
    /// Record calls through the vtable (Com/RecordCalls.cs): the baseline of the first wall, the placement origin
    /// (IPlacement3D.Origin vs the verified matrix) and the mesh bounding box of the first door/window/column,
    /// and the model bounding box. The cross-checks show whether the unverified readings are consistent.
    /// </summary>
    public static object Records(RequestContext ctx)
    {
        var s = ctx.Renga;
        int? wall = null;
        int? point = null;
        foreach (var id in s.AllObjectIds())
        {
            s.Check();
            var obj = s.TryGetObject(id);
            if (obj is null)
            {
                continue;
            }

            var type = new ElementReader(s, id, obj).TypeName;
            if (wall is null && type == "Wall")
            {
                wall = id;
            }
            else if (point is null && type is "Door" or "Window" or "Column" or "Equipment")
            {
                point = id;
            }

            if (wall is not null && point is not null)
            {
                break;
            }
        }

        System.Text.Json.JsonElement Geometry(int id, bool box)
        {
            var e = new ElementReader(s, id, s.GetObjectOrThrow(id));
            var g = ElementService.GeometryOf(s, e, box, 20_000);
            return System.Text.Json.JsonDocument.Parse(Protocol.Json.Serialize(new { element = e.Brief(), geometry = g })).RootElement.Clone();
        }

        object? wallResult = wall is int w ? Geometry(w, box: false) : null;
        object? pointResult = null;
        object? checks = null;
        if (point is int pid)
        {
            var g = Geometry(pid, box: true);
            pointResult = g;
            var geometry = g.GetProperty("geometry");
            double? Num(System.Text.Json.JsonElement el, params string[] path)
            {
                foreach (var name in path)
                {
                    if (el.ValueKind != System.Text.Json.JsonValueKind.Object || !el.TryGetProperty(name, out el))
                    {
                        return null;
                    }
                }

                return el.ValueKind == System.Text.Json.JsonValueKind.Number ? el.GetDouble() : null;
            }

            var bottom = Num(geometry, "vertical_extent", "bottom_elevation_mm");
            var top = Num(geometry, "vertical_extent", "top_elevation_mm");
            var boxMin = Num(geometry, "bounding_box", "min", "z");
            var boxMax = Num(geometry, "bounding_box", "max", "z");
            checks = new
            {
                mesh_min_z_equals_vertical_extent_bottom = bottom is double b && boxMin is double bm ? Math.Abs(b - bm) < 5 : (bool?)null,
                mesh_max_z_equals_vertical_extent_top = top is double t && boxMax is double tm ? Math.Abs(t - tm) < 5 : (bool?)null,
                note = "If both are true, the mesh coordinates are mm from the project zero; doors and windows may include frames that extend beyond the opening.",
            };
        }

        return new
        {
            wall = wallResult ?? new { skipped = true, reason = "No wall in the model." },
            point_object = pointResult ?? new { skipped = true, reason = "No door, window, column or equipment in the model." },
            checks,
            model_bounding_box = ShapeReader.ModelBoundingBox(s),
        };
    }
}
