using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;

namespace RengaMcp.Bridge.Services;

/// <summary>Building structure: levels, rooms, object types, styles and categories.</summary>
public static class StructureService
{
    private static readonly string[] RoomQuantities =
    {
        "NetFloorArea", "GrossFloorArea", "NetArea", "Area", "NetVolume", "GrossVolume", "NetPerimeter", "Perimeter", "NominalHeight",
    };

    /// <summary>bridge method <c>levels.list</c>.</summary>
    public static object Levels(RequestContext ctx)
    {
        var s = ctx.Renga;
        var countObjects = ctx.Params.GetBool("count_objects", true);
        var counts = new Dictionary<int, int>();
        if (countObjects)
        {
            ElementService.Scan(s, new ElementFilter(), e =>
            {
                if (e.LevelId is int l)
                {
                    counts[l] = counts.TryGetValue(l, out var c) ? c + 1 : 1;
                }

                return true;
            });
        }

        var levels = s.Levels.Values.OrderBy(l => l.ElevationMm ?? double.MaxValue).Select(l => new
        {
            id = l.Id,
            unique_id = l.UniqueId,
            name = l.Name,
            elevation_mm = l.ElevationMm,
            object_count = countObjects ? counts.GetValueOrDefault(l.Id) : (int?)null,
        }).ToList();
        return new
        {
            count = levels.Count,
            levels,
            notes = new[] { "Levels are model objects of type Level (ILevel). Elevation is relative to the XOY plane of the project coordinate system, in millimetres (ILevel.Elevation)." },
        };
    }

    /// <summary>bridge method <c>rooms.list</c>.</summary>
    public static object Rooms(RequestContext ctx)
    {
        var s = ctx.Renga;
        var paging = Paging.FromParams(ctx.Params, 200, ctx.Options.MaxPageSize);
        var levelIds = ctx.Params.GetIntArray("level_ids", 1000);
        var filter = new ElementFilter
        {
            Types = new HashSet<Guid> { Catalog.EntityType("Room") },
            LevelIds = levelIds.Count > 0 ? levelIds.ToHashSet() : null,
        };
        var includeQuantities = ctx.Params.GetBool("include_quantities", true);
        var rooms = new List<object>();
        var matched = 0;
        ElementService.Scan(s, filter, e =>
        {
            if (matched >= paging.Offset && rooms.Count < paging.Limit)
            {
                var room = e.ComObject.QueryInterfaceByName(RengaApi.IRoom.InterfaceName);
                List<QuantityValueDto>? qs = null;
                if (includeQuantities)
                {
                    var qc = e.ComObject.GetObject(RengaApi.IModelObject.GetQuantities);
                    qs = qc is null
                        ? new List<QuantityValueDto>()
                        : RoomQuantities.Select(n => QuantityReader.Read(qc, RengaSdkConstants.Quantities[n])).Where(q => q is not null).Select(q => q!).ToList();
                }

                rooms.Add(new
                {
                    element = e.Brief(),
                    room_name = room?.GetString(RengaApi.IRoom.RoomName),
                    room_number = room?.GetString(RengaApi.IRoom.RoomNumber),
                    automatic = room?.GetBool(RengaApi.IRoom.Automatic),
                    quantities = qs,
                });
            }

            matched++;
            return true;
        });

        return new { total_matched = matched, offset = paging.Offset, limit = paging.Limit, returned = rooms.Count, rooms, units = ElementService.UnitsLegend };
    }

    /// <summary>bridge method <c>types.categories</c>: object types present in the model and the SDK catalog.</summary>
    public static object Categories(RequestContext ctx)
    {
        var s = ctx.Renga;
        var includeCatalog = ctx.Params.GetBool("include_catalog", false);
        var includeMepCategories = ctx.Params.GetBool("include_mep_categories", true);
        var present = new Dictionary<string, int>(StringComparer.Ordinal);
        var typeIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in s.AllObjectIds())
        {
            s.Check();
            var obj = s.TryGetObject(id);
            if (obj is null)
            {
                continue;
            }

            var typeId = obj.GetGuidString(RengaApi.IModelObject.ObjectTypeS);
            var name = Catalog.TypeName(typeId);
            present[name] = present.GetValueOrDefault(name) + 1;
            typeIds[name] = typeId;
        }

        object? mep = null;
        if (includeMepCategories)
        {
            var project = s.Project;
            mep = Catalog.CategoryCollections.Select(c => new { collection = c.Key, items = EntityNames(s, project.GetObject(c.Member), 500) }).ToList();
        }

        return new
        {
            object_types_in_model = present.OrderByDescending(kv => kv.Value)
                .Select(kv => new { type_name = kv.Key, type_id = typeIds[kv.Key], count = kv.Value }).ToList(),
            mep_categories = mep,
            sdk_entity_types = includeCatalog
                ? RengaSdkConstants.EntityTypes.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new { name = kv.Key, id = kv.Value.ToString("D") }).ToList()
                : null,
            notes = new[]
            {
                "Renga has no Revit-like 'categories' for building elements: an object's category is its object type (IModelObject.ObjectType, SDK EntityTypes). MEP equipment additionally has category entities (IProject.*Categories).",
            },
        };
    }

    /// <summary>bridge method <c>styles.list</c>: styles (Renga's equivalent of element types).</summary>
    public static object Styles(RequestContext ctx)
    {
        var s = ctx.Renga;
        var wanted = ctx.Params.GetStringArray("collections", 40).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var limit = ctx.Params.GetInt("limit_per_collection", 200, 1, ctx.Options.MaxPageSize);
        foreach (var w in wanted)
        {
            if (!Catalog.StyleCollections.Any(c => string.Equals(c.Key, w, StringComparison.OrdinalIgnoreCase)))
            {
                throw BridgeException.InvalidArgument($"Unknown style collection '{w}'.", new { allowed = Catalog.StyleCollections.Select(c => c.Key).ToArray() });
            }
        }

        var project = s.Project;
        var result = new List<object>();
        foreach (var (key, member) in Catalog.StyleCollections)
        {
            if (wanted.Count > 0 && !wanted.Contains(key))
            {
                continue;
            }

            s.Check();
            IComObject? collection;
            try
            {
                collection = project.GetObject(member);
            }
            catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.NotSupported or ErrorCodes.ApiMismatch)
            {
                result.Add(new { collection = key, error = new { code = ex.Code, message = ex.Message } });
                continue;
            }

            var items = EntityNames(s, collection, limit);
            result.Add(new { collection = key, count = collection?.GetInt(RengaApi.IEntityCollection.Count) ?? 0, items });
        }

        return new
        {
            collections = result,
            notes = new[] { "In Renga, 'styles' play the role of Revit element types (e.g. a door style). Objects reference styles by integer id through parameters such as DoorStyleId." },
        };
    }

    private static List<object> EntityNames(RengaSession s, IComObject? collection, int limit)
    {
        var list = new List<object>();
        if (collection is null)
        {
            return list;
        }

        foreach (var id in collection.GetIntArray(RengaApi.IEntityCollection.GetIds).Take(limit))
        {
            s.Check();
            var entity = collection.GetObject(RengaApi.IEntityCollection.GetById, id);
            if (entity is null)
            {
                continue;
            }

            list.Add(new
            {
                id,
                name = entity.GetString(RengaApi.IEntity.Name),
                unique_id = entity.GetGuidString(RengaApi.IEntity.UniqueIdS),
                type_name = Catalog.TypeName(entity.GetGuidString(RengaApi.IEntity.TypeIdS)),
            });
        }

        return list;
    }
}
