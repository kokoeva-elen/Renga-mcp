using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;

namespace RengaMcp.Bridge.Services;

/// <summary>Creating and deleting model objects (documented in "How to create and delete object").</summary>
public static class EditService
{
    /// <summary>
    /// Types the official Renga SDK 2.50 sample ObjectCreation creates through IModel.CreateObject, minus the
    /// drawing-view objects (Drawing*, Embedded*: they live in a drawing model) and the linked objects that
    /// need INewEntityArgs.FilePath (IfcModel, Image, Model3D, ReferenceDrawing), which this bridge does not set.
    /// </summary>
    public static readonly IReadOnlySet<string> CreatableTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "AssemblyInstance", "Beam", "Column", "Door", "Duct", "DuctAccessory", "DuctFitting", "ElectricalCircuitLine",
        "ElectricDistributionBoard", "Element", "Equipment", "Floor", "Hatch", "Hole", "IsolatedFoundation", "Level",
        "Line3D", "LightingFixture", "MechanicalEquipment", "ModelText", "Opening", "Pipe", "PipeAccessory", "PipeFitting",
        "Plate", "PlumbingFixture", "Railing", "Ramp", "Roof", "Room", "RoutePoint", "Stair", "Wall", "WallFoundation",
        "Window", "WiringAccessory",
    };

    /// <summary>Types that need a host object (INewEntityArgs.HostObjectId), per the SDK sample ObjectCreation.</summary>
    public static readonly IReadOnlySet<string> HostRequiredTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "Door", "Window", "Opening", "Hole", "ElectricDistributionBoard", "LightingFixture", "WiringAccessory", "Duct", "Pipe",
        "ElectricalCircuitLine", "DuctAccessory", "DuctFitting", "PipeAccessory", "PipeFitting",
    };

    /// <summary>Types for which a style must be specified before creation ("How to create and delete object").</summary>
    public static readonly IReadOnlySet<string> StyleRequiredTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equipment", "MechanicalEquipment", "PlumbingFixture",
    };

    /// <summary>Types whose baseline is a single straight segment (a polyline becomes a chain of objects).</summary>
    public static readonly IReadOnlySet<string> SingleSegmentTypes = new HashSet<string>(StringComparer.Ordinal) { "Wall", "WallFoundation" };

    /// <summary>Types that Renga creates without a style (style id 0), which draws them as an empty opening.</summary>
    public static readonly IReadOnlySet<string> StyleChoiceTypes = new HashSet<string>(StringComparer.Ordinal) { "Door", "Window" };

    private static readonly HashSet<string> LinkedFileTypes = new(StringComparer.Ordinal) { "IfcModel", "Image", "Model3D", "ReferenceDrawing" };

    /// <summary>
    /// A level is not an ILevelObject: its height is ILevel.Elevation (read-only parameter LevelElevation), which
    /// Renga takes from INewEntityArgs.Placement3D at creation. Only the elevation (z) is compared.
    /// </summary>
    private static object VerifyLevel(IComObject obj, double z)
    {
        var level = obj.QueryInterfaceByName(RengaApi.ILevel.InterfaceName);
        if (level is null)
        {
            return new { status = "not_readable" };
        }

        var elevation = level.GetDouble(RengaApi.ILevel.Elevation);
        return new { status = Math.Abs(elevation - z) < 0.5 ? "matches_request" : "differs_from_request", actual = new { elevation_mm = elevation } };
    }

    /// <summary>bridge method <c>elements.create</c>: IModel.CreateNewEntityArgs + CreateObject.</summary>
    public static object Create(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var typeId = Catalog.ResolveEntityType(p.GetString("type", 64));
        var typeName = Catalog.TypeName(typeId);
        var hostId = p.GetOptionalInt("host_object_id", 1);
        var baseline = PlacementWriter.ReadBaseline(p);
        var path = PlacementWriter.ReadPath(p);
        var line3d = PlacementWriter.ReadLine3D(p);
        var point = PlacementWriter.ReadPlacement(p);
        var given = new[] { baseline is not null, path is not null, line3d is not null, point is not null }.Count(x => x);
        if (given > 1)
        {
            throw BridgeException.InvalidArgument("Pass only one of 'baseline', 'path', 'contour', 'baseline_3d' or 'placement'.");
        }

        var warnings = new List<string>();
        if (given == 0)
        {
            warnings.Add("No coordinates given: the object is created with Renga's default geometry.");
        }
        else if (path is not null || line3d is not null || point is not null)
        {
            warnings.Add("This kind of geometry (contour, polyline, 3D baseline or insertion point) is not yet verified on a live Renga for every object type; check 'verification' and the object in Renga.");
        }

        if (typeName is null || !CreatableTypes.Contains(typeName))
        {
            var reason = typeName is not null && LinkedFileTypes.Contains(typeName)
                ? "it is a linked object that needs a source file (INewEntityArgs.FilePath), which this bridge does not set"
                : typeName is not null && (typeName.StartsWith("Drawing", StringComparison.Ordinal) || typeName.StartsWith("Embedded", StringComparison.Ordinal))
                    ? "drawing objects are created in a drawing model, not in the building model"
                    : "it is not among the types the Renga SDK sample ObjectCreation creates in a building model";
            throw new BridgeException(ErrorCodes.NotSupported, $"Creating objects of type '{typeName ?? typeId.ToString("D")}' is not supported: {reason}.",
                new { type = typeName, supported_types = CreatableTypes.Order(StringComparer.Ordinal) });
        }

        ElementBrief? host = null;
        if (hostId is int h)
        {
            host = new ElementReader(s, h, s.GetObjectOrThrow(h)).Brief(withLevelName: false);
        }
        else if (HostRequiredTypes.Contains(typeName))
        {
            throw BridgeException.InvalidArgument($"Objects of type {typeName} need a host object: pass 'host_object_id' (e.g. the wall for a door or window). Per the Renga SDK sample ObjectCreation.",
                new { type = typeName });
        }
        else
        {
            warnings.Add("No host_object_id given. Per the documentation, objects placed on a level (e.g. columns) need the level id as host.");
        }

        var style = StyleService.ResolveForCreation(s, p, typeName);
        if (style is null && (StyleRequiredTypes.Contains(typeName) || StyleChoiceTypes.Contains(typeName)))
        {
            var reason = StyleRequiredTypes.Contains(typeName)
                ? "Renga requires a style before creating this type (documented requirement)"
                : "without a style Renga draws a door or window as an empty opening";
            throw BridgeException.InvalidArgument($"Choose a style for {typeName}: pass 'style' (name or id){(StyleChoiceTypes.Contains(typeName) ? ", or \"none\" for an empty opening" : string.Empty)}; {reason}.",
                StyleService.AvailableFor(s, typeName));
        }

        if (style is { Id: 0 } && StyleRequiredTypes.Contains(typeName))
        {
            throw BridgeException.InvalidArgument($"Objects of type {typeName} require a style.");
        }

        var styleId = style is { Id: > 0 } ? style.Id : (int?)null;
        if (style is { Id: 0 })
        {
            warnings.Add($"Created without a style: Renga draws the {typeName.ToLowerInvariant()} as an empty opening.");
        }

        var plan = new
        {
            type = typeName,
            type_id = typeId.ToString("D"),
            host,
            style = style is null ? null : new { id = style.Id, name = style.Name },
            baseline = baseline is null ? null : new { start = new { x = baseline.Start.X, y = baseline.Start.Y }, end = new { x = baseline.End.X, y = baseline.End.Y } },
            placement = point is null ? null : new { x = point.Origin.X, y = point.Origin.Y, z = point.Origin.Z, rotation_deg = point.RotationDeg },
            path = path is null ? null : new { closed = path.Closed, points = path.Points.Select(pt => new { x = pt.X, y = pt.Y }).ToList(), length_mm = path.Length },
            baseline_3d = line3d is null ? null : new
            {
                start = new { x = line3d.Start.X, y = line3d.Start.Y, z = line3d.Start.Z },
                end = new { x = line3d.End.X, y = line3d.End.Y, z = line3d.End.Z },
            },
        };
        if (dryRun)
        {
            return new { dry_run = true, status = "valid", plan, available_styles = StyleService.AvailableFor(s, typeName), warnings };
        }

        // Walls and wall foundations take one straight segment: Renga 9.3 ignored a composite baseline for a wall
        // (the wall stayed at its default position). An open path for them becomes a chain of objects.
        var pieces = path is not null && !path.Closed && SingleSegmentTypes.Contains(typeName)
            ? path.Segments().Select(seg => new PlacementWriter.BaselineSpec(seg.A, seg.B)).ToList()
            : baseline is not null ? new List<PlacementWriter.BaselineSpec> { baseline } : null;
        var placement3D = point is null ? (Placement3D?)null : PlacementWriter.ToCreationPlacement(point);

        var createdAll = new List<ElementBrief>();
        var verifications = new List<object>();
        OperationRunner.Run(s, () =>
        {
            for (var n = 0; n < (pieces?.Count ?? 1); n++)
            {
                var args = s.Model.GetRequiredObject(RengaApi.IModel.CreateNewEntityArgs);
                args.Put(RengaApi.INewEntityArgs.Put_TypeIdS, GuidArg.Braced(typeId));
                if (hostId is int hid)
                {
                    args.Put(RengaApi.INewEntityArgs.Put_HostObjectId, hid);
                }

                if (styleId is int sid)
                {
                    args.Put(RengaApi.INewEntityArgs.Put_StyleId, sid);
                }

                if (placement3D is Placement3D pl)
                {
                    // SDK sample ObjectCreation: the position is given in the creation arguments (z relative to the level).
                    args.InvokeRecord(RengaApi.INewEntityArgs.Put_Placement3D, pl);
                }

                var obj = s.Model.GetObject(RengaApi.IModel.CreateObject, args)
                    ?? throw new BridgeException(ErrorCodes.OperationFailed, "Renga did not create the object (IModel.CreateObject returned null).",
                        new { plan, last_error = s.LastError() });
                object? report = null;
                if (pieces is not null)
                {
                    PlacementWriter.SetBaseline(s, obj, pieces[n]);
                    report = PlacementWriter.VerifyBaseline(obj, pieces[n]);
                }
                else if (path is not null)
                {
                    PlacementWriter.SetPath(s, obj, path);
                    report = PlacementWriter.VerifyPath(obj, path);
                }
                else if (line3d is not null)
                {
                    PlacementWriter.SetLine3D(s, obj, line3d);
                    report = PlacementWriter.VerifyLine3D(obj, line3d);
                }

                // Point objects are checked after Apply: inside the operation Renga 9.3 still reports (0, 0) for a
                // new door or window (2026-10-19).

                if (report is not null && !PlacementWriter.Matches(report))
                {
                    // Never leave an object where Renga put it by default: roll the whole operation back.
                    throw new BridgeException(ErrorCodes.OperationFailed,
                        $"Renga did not apply the requested geometry to the {typeName}; nothing was created (the operation was rolled back).",
                        new { plan, verification = report, last_error = s.LastError() });
                }

                var id = obj.GetInt(RengaApi.IModelObject.Id);
                createdAll.Add(new ElementReader(s, id, obj).Brief(withLevelName: false));
                if (report is not null)
                {
                    verifications.Add(report);
                }
            }
        });

        if (point is not null)
        {
            var obj = s.GetObjectOrThrow(createdAll[0].Id);
            var report = typeName == "Level" ? VerifyLevel(obj, point.Origin.Z) : PlacementWriter.VerifyPoint(obj, point.Origin);
            if (!PlacementWriter.Matches(report))
            {
                // Renga put the object elsewhere: remove it again (a second undo step) and report the facts.
                var lastError = s.LastError();
                OperationRunner.Run(s, () => s.Model.Call(RengaApi.IModel.DeleteObjectById, createdAll[0].Id));
                throw new BridgeException(ErrorCodes.OperationFailed,
                    $"Renga did not place the {typeName} at the requested point; the object was created and then deleted again, so the model is unchanged (two undo steps).",
                    new { plan, verification = report, last_error = lastError });
            }

            verifications.Add(report);
        }

        if (pieces is { Count: > 1 })
        {
            warnings.Add($"The path was created as a chain of {pieces.Count} {typeName} objects, one per segment ({typeName} takes a single straight baseline).");
        }

        return new
        {
            dry_run = false,
            status = "applied",
            created = createdAll[0],
            created_all = createdAll.Count > 1 ? createdAll : null,
            plan,
            verification = verifications.Count switch { 0 => null, 1 => verifications[0], _ => (object)verifications },
            warnings,
        };
    }

    /// <summary>bridge method <c>elements.delete</c>: IModel.DeleteObjectById inside one operation.</summary>
    public static object Delete(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var ids = p.GetIntArray("element_ids", ctx.Options.MaxDeleteItems, required: true).Distinct().ToList();
        if (ids.Count == 0)
        {
            throw BridgeException.InvalidArgument("'element_ids' must not be empty.");
        }

        var targets = new List<object>();
        var missing = new List<int>();
        var dependents = new SortedSet<int>();
        foreach (var id in ids)
        {
            s.Check();
            var obj = s.TryGetObject(id);
            if (obj is null)
            {
                missing.Add(id);
                continue;
            }

            var e = new ElementReader(s, id, obj);
            var host = obj.QueryInterfaceByName(RengaApi.IHostObject.InterfaceName);
            var deps = host?.GetIntArray(RengaApi.IHostObject.GetDependentObjectIds) ?? Array.Empty<int>();
            foreach (var d in deps.Where(d => !ids.Contains(d)))
            {
                dependents.Add(d);
            }

            targets.Add(new { element = e.Brief(), pinned = obj.GetBool(RengaApi.IModelObject.Pinned), dependent_object_ids = deps });
        }

        if (missing.Count > 0)
        {
            throw BridgeException.NotFound("Some elements do not exist; nothing was deleted.", new { missing_ids = missing });
        }

        var warnings = new List<string>();
        if (dependents.Count > 0)
        {
            warnings.Add($"{dependents.Count} dependent object(s) will be deleted together with the requested objects (documented Renga behaviour).");
        }

        if (dryRun)
        {
            return new { dry_run = true, status = "valid", targets, additional_dependent_ids = dependents, warnings };
        }

        OperationRunner.Run(s, () =>
        {
            foreach (var id in ids)
            {
                s.Model.Call(RengaApi.IModel.DeleteObjectById, id);
            }
        });

        var stillPresent = ids.Where(id => s.TryGetObject(id) is not null).ToList();
        if (stillPresent.Count > 0 && s.LastError() is string lastError)
        {
            warnings.Add("Renga reported: " + lastError);
        }

        return new
        {
            dry_run = false,
            status = stillPresent.Count == 0 ? "applied" : "partial",
            deleted_ids = ids.Except(stillPresent).ToList(),
            still_present_ids = stillPresent,
            additional_dependent_ids = dependents,
            warnings,
        };
    }
}
