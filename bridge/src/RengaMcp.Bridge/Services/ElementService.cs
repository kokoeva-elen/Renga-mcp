using System.Text.Json;
using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;
using RengaMcp.Bridge.Protocol;

namespace RengaMcp.Bridge.Services;

/// <summary>Read-only operations over model objects (IModel / IModelObjectCollection / IModelObject).</summary>
public static class ElementService
{
    /// <summary>Iterates objects matching the filter; the visitor returns false to stop.</summary>
    public static int Scan(RengaSession s, ElementFilter filter, Func<ElementReader, bool> visitor)
    {
        var ids = filter.Ids is not null ? filter.Ids.OrderBy(i => i).ToArray() : s.AllObjectIds();
        var scanned = 0;
        foreach (var id in ids)
        {
            s.Check();
            var obj = s.TryGetObject(id);
            if (obj is null)
            {
                continue;
            }

            scanned++;
            var reader = new ElementReader(s, id, obj);
            if (filter.Matches(reader) && !visitor(reader))
            {
                break;
            }
        }

        return scanned;
    }

    public static object List(RequestContext ctx)
    {
        var s = ctx.Renga;
        var filter = ElementFilter.FromParams(ctx.Params, ctx.Options.MaxIdsPerRequest * 10);
        var paging = Paging.FromParams(ctx.Params, 100, ctx.Options.MaxPageSize);
        var countTotal = ctx.Params.GetBool("count_total", true);
        var page = new List<ElementBrief>(Math.Min(paging.Limit, 256));
        var matched = 0;
        var scanned = Scan(s, filter, e =>
        {
            if (matched >= paging.Offset && page.Count < paging.Limit)
            {
                page.Add(e.Brief());
            }

            matched++;
            return countTotal || page.Count < paging.Limit;
        });

        return new
        {
            total_matched = countTotal ? matched : (int?)null,
            offset = paging.Offset,
            limit = paging.Limit,
            returned = page.Count,
            has_more = countTotal ? paging.Offset + page.Count < matched : page.Count == paging.Limit,
            scanned,
            elements = page,
        };
    }

    /// <summary>Resolves element_id or unique_id parameters to a model object.</summary>
    public static ElementReader ResolveOne(RengaSession s, Params p)
    {
        if (p.Has("element_id"))
        {
            var id = p.GetInt("element_id", null, 1);
            return new ElementReader(s, id, s.GetObjectOrThrow(id));
        }

        if (p.Has("unique_id"))
        {
            var uid = p.GetString("unique_id", 64);
            var id = s.TryResolveUniqueId(uid) ?? throw BridgeException.NotFound($"No model object with unique id {uid}.", new { unique_id = uid });
            return new ElementReader(s, id, s.GetObjectOrThrow(id));
        }

        throw BridgeException.InvalidArgument("Either 'element_id' or 'unique_id' is required.");
    }

    public static object Get(RequestContext ctx)
    {
        var s = ctx.Renga;
        var e = ResolveOne(s, ctx.Params);
        var include = ctx.Params.GetStringArray("include", 10).ToHashSet(StringComparer.Ordinal);
        var obj = e.ComObject;
        var level = e.LevelObject;
        var interfaces = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["level_object"] = level is not null,
            ["material"] = obj.QueryInterfaceByName(RengaApi.IObjectWithMaterial.InterfaceName) is not null,
            ["layered_material"] = obj.QueryInterfaceByName(RengaApi.IObjectWithLayeredMaterial.InterfaceName) is not null,
            ["mark"] = obj.QueryInterfaceByName(RengaApi.IObjectWithMark.InterfaceName) is not null,
            ["host_object"] = obj.QueryInterfaceByName(RengaApi.IHostObject.InterfaceName) is not null,
        };

        return new
        {
            element = e.Brief(),
            mark = e.Mark,
            pinned = obj.GetBool(RengaApi.IModelObject.Pinned),
            supported_interfaces = interfaces,
            properties = include.Contains("properties") ? PropertyService.ReadAll(s, e, includeExpressions: true) : null,
            parameters = include.Contains("parameters") ? ParameterService.ReadAll(e) : null,
            quantities = include.Contains("quantities") ? QuantitiesOf(s, e) : null,
            materials = include.Contains("materials") ? MaterialService.ForElement(s, e) : null,
            geometry = include.Contains("geometry") ? GeometryOf(s, e) : null,
        };
    }

    public static IReadOnlyList<QuantityValueDto> QuantitiesOf(RengaSession s, ElementReader e)
    {
        var container = e.ComObject.GetObject(RengaApi.IModelObject.GetQuantities);
        return container is null ? Array.Empty<QuantityValueDto>() : QuantityReader.ReadAll(container, s, ParseType(e.TypeId));
    }

    private static Guid? ParseType(string typeId) => Guid.TryParse(typeId, out var g) ? g : null;

    public static object Quantities(RequestContext ctx)
    {
        var s = ctx.Renga;
        var ids = ctx.Params.GetIntArray("element_ids", ctx.Options.MaxIdsPerRequest, required: true);
        var names = ctx.Params.GetStringArray("quantities", 100);
        var probeAll = ctx.Params.GetBool("probe_all", false);
        var wanted = names.Select(Catalog.ResolveQuantity).ToList();
        var items = new List<object>();
        foreach (var id in ids)
        {
            s.Check();
            var obj = s.TryGetObject(id);
            if (obj is null)
            {
                items.Add(new { element_id = id, error = new { code = ErrorCodes.NotFound, message = "Element not found." } });
                continue;
            }

            var e = new ElementReader(s, id, obj);
            var container = obj.GetObject(RengaApi.IModelObject.GetQuantities);
            IReadOnlyList<QuantityValueDto> values;
            if (container is null)
            {
                values = Array.Empty<QuantityValueDto>();
            }
            else if (wanted.Count == 0)
            {
                values = QuantityReader.ReadAll(container, s, ParseType(e.TypeId), probeAll);
            }
            else
            {
                values = wanted.Select(q => QuantityReader.Read(container, q)).Where(v => v is not null).Select(v => v!).ToList();
            }

            items.Add(new { element = e.Brief(withLevelName: false), quantities = values });
        }

        return new
        {
            units = UnitsLegend,
            quantity_source = wanted.Count > 0 ? "requested" : probeAll ? "all_sdk_quantities" : "sdk_entity_type_table",
            items,
        };
    }

    public static object GeometryOf(RengaSession s, ElementReader e, bool withBoundingBox = false, int maxVertices = ShapeReader.DefaultMaxVertices)
    {
        var container = e.ComObject.GetObject(RengaApi.IModelObject.GetQuantities);
        var dims = new List<QuantityValueDto>();
        if (container is not null)
        {
            foreach (var name in GeometryQuantities)
            {
                s.Check();
                var q = QuantityReader.Read(container, RengaSdkConstants.Quantities[name]);
                if (q is not null)
                {
                    dims.Add(q);
                }
            }
        }

        var lo = e.LevelObject;
        object? placement = null;
        object? verticalExtent = null;
        if (lo is not null)
        {
            var levelElevation = e.LevelId is int l && s.Levels.TryGetValue(l, out var li) ? li.ElevationMm : null;
            var verticalOffset = lo.GetDouble(RengaApi.ILevelObject.VerticalOffset);
            var placementElevation = lo.GetDouble(RengaApi.ILevelObject.PlacementElevation);
            var elevationAboveLevel = lo.GetDouble(RengaApi.ILevelObject.ElevationAboveLevel);
            placement = new
            {
                level_id = e.LevelId,
                level_name = e.LevelName,
                level_elevation_mm = levelElevation,
                vertical_offset_mm = verticalOffset,
                placement_elevation_mm = placementElevation,
                elevation_above_level_mm = elevationAboveLevel,
                units_note = Units.LevelObjectNote,
                check = new { elevation_above_level_equals_placement_elevation_plus_vertical_offset = Math.Abs(placementElevation + verticalOffset - elevationAboveLevel) < 0.5 },
                placement_3d = PlacementReader.Read(lo, placementElevation, levelElevation),
            };
            verticalExtent = VerticalExtent(levelElevation, elevationAboveLevel, dims);
        }

        int[]? dependents = null;
        var host = e.ComObject.QueryInterfaceByName(RengaApi.IHostObject.InterfaceName);
        if (host is not null)
        {
            dependents = host.GetIntArray(RengaApi.IHostObject.GetDependentObjectIds);
        }

        var baseline = ShapeReader.Baseline(e);
        var roofSlopes = RoofService.Slopes(e.ComObject);
        object? box = null;
        if (withBoundingBox)
        {
            box = ShapeReader.MeshBoundingBoxes(s, new HashSet<int> { e.Id }, maxVertices)[e.Id];
        }

        return new
        {
            placement,
            vertical_extent = verticalExtent,
            baseline,
            roof_slopes = roofSlopes,
            bounding_box = box,
            dimensions = dims,
            dependent_object_ids = dependents,
            limitations = new[]
            {
                "Records (Point2D, Point3D, Cube) are read through the interface vtable for a small whitelist of members (baseline, bounding_box; verified on Renga 9.3 for 2D baselines and mesh boxes). Meshes themselves are not returned.",
            },
        };
    }

    /// <summary>
    /// Bottom and top of the object from the project zero. Verified on Renga 9.3.32980: the origin z of
    /// placement_3d does not include ILevelObject.VerticalOffset (a window with offset 300 mm has origin z = 0),
    /// while the quantity RelativeObjectBottomElevation equals level elevation + ElevationAboveLevel
    /// (= PlacementElevation + VerticalOffset), and RelativeObjectTopElevation = bottom + OverallHeight
    /// (for walls, which have no OverallHeight: + NominalHeight, e.g. −2400 + 2200 = −200).
    /// </summary>
    internal static object VerticalExtent(double? levelElevationMm, double elevationAboveLevelMm, IReadOnlyList<QuantityValueDto> dims)
    {
        double? Q(string name) => dims.FirstOrDefault(d => d.Id == name && d.HasValue)?.Value as double?;
        // Walls have no OverallHeight quantity in Renga 9.3 (Cottage.rnp): their height is NominalHeight.
        var heightSource = Q("OverallHeight") is not null ? "OverallHeight" : Q("NominalHeight") is not null ? "NominalHeight" : null;
        var height = heightSource is null ? null : Q(heightSource);

        // Reference elevation: level + vertical offset (+ placement elevation). Walls, columns, doors and windows
        // start there and go up; floors and beams hang below it (Renga 9.3: a 300 mm basement floor has its top at
        // the level, −2400, and its bottom at −2700; a beam with offset 3400 spans 3100…3400).
        var reference = levelElevationMm is double le ? le + elevationAboveLevelMm : (double?)null;
        var qBottom = Q("RelativeObjectBottomElevation");
        var qTop = Q("RelativeObjectTopElevation");
        var computedTop = reference is double r && height is double h ? r + h : (double?)null;
        var fromQuantities = qBottom is not null || qTop is not null;
        return new
        {
            bottom_elevation_mm = qBottom ?? reference,
            top_elevation_mm = qTop ?? computedTop,
            source = fromQuantities ? "Renga quantities RelativeObjectBottomElevation / RelativeObjectTopElevation" : "computed: reference elevation + height",
            reference_elevation_mm = reference,
            height_mm = height,
            height_source = heightSource,
            check = new
            {
                bottom_equals_reference_elevation = qBottom is double b && reference is double rb ? Math.Abs(b - rb) < 0.5 : (bool?)null,
                top_equals_reference_plus_height = qTop is double t && computedTop is double ct ? Math.Abs(t - ct) < 0.5 : (bool?)null,
            },
            note = "Elevations from the project zero (±0.000), mm. reference_elevation_mm = level elevation + vertical offset (Смещение по вертикали) + placement elevation. Bottom and top come from Renga's own quantities when available: walls, columns, doors and windows start at the reference and go up, floors and beams hang below it. placement_3d.origin.z does not include the vertical offset.",
        };
    }

    public static object Summary(RequestContext ctx)
    {
        var s = ctx.Renga;
        var countByLevel = ctx.Params.GetBool("count_by_level", true);
        var byType = new Dictionary<string, int>(StringComparer.Ordinal);
        var levelCounts = new Dictionary<int, int>();
        var withoutLevel = 0;
        var total = 0;

        // Single pass over the model: the level is read only when per-level counts are requested.
        Scan(s, new ElementFilter(), e =>
        {
            total++;
            byType[e.TypeName] = byType.GetValueOrDefault(e.TypeName) + 1;
            if (countByLevel)
            {
                if (e.LevelId is int l)
                {
                    levelCounts[l] = levelCounts.GetValueOrDefault(l) + 1;
                }
                else
                {
                    withoutLevel++;
                }
            }

            return true;
        });

        var levels = s.Levels.Values.OrderBy(l => l.ElevationMm ?? double.MaxValue).ToList();
        return new
        {
            total_objects = total,
            object_types = byType.OrderByDescending(kv => kv.Value).Select(kv => new { type_name = kv.Key, count = kv.Value }).ToList(),
            levels = levels.Select(l => new { id = l.Id, name = l.Name, elevation_mm = l.ElevationMm, object_count = countByLevel ? levelCounts.GetValueOrDefault(l.Id) : (int?)null }).ToList(),
            objects_without_level = countByLevel ? withoutLevel : (int?)null,
            model_bounding_box = ShapeReader.ModelBoundingBox(s),
        };
    }

    /// <summary>
    /// Interfaces an object supports, found with IModelObject.GetInterfaceByName for every interface of the
    /// type library (no other member is called). A diagnostic aid for finding what the API offers for an object.
    /// </summary>
    public static object Interfaces(RequestContext ctx)
    {
        var s = ctx.Renga;
        var e = ResolveOne(s, ctx.Params);
        var supported = new List<string>();
        foreach (var name in RengaApi.InterfaceIds.Keys.Where(n => n is not ("IDispatch" or "IModelObject")).OrderBy(n => n, StringComparer.Ordinal))
        {
            s.Check();
            if (e.ComObject.QueryInterfaceByName(name) is not null)
            {
                supported.Add(name);
            }
        }

        return new
        {
            element = e.Brief(),
            primary_interface = RengaApi.IModelObject.InterfaceName,
            supported_interfaces = supported,
            checked_count = RengaApi.InterfaceIds.Count - 2,
            note = "Found with IModelObject.GetInterfaceByName; no other member of the object was called. Interface reference: docs/reference/renga-typelib-9.3.32980.txt.",
        };
    }

    public static object Statistics(RequestContext ctx)
    {
        var s = ctx.Renga;
        var filter = ElementFilter.FromParams(ctx.Params, ctx.Options.MaxIdsPerRequest * 10);
        var groupBy = ctx.Params.GetStringArray("group_by", 3);
        foreach (var g in groupBy)
        {
            if (g is not ("type" or "level"))
            {
                throw BridgeException.InvalidArgument("group_by accepts 'type' and/or 'level'.");
            }
        }

        var quantityNames = ctx.Params.GetStringArray("sum_quantities", 10);
        var quantities = quantityNames.Select(n => (Name: n, Id: Catalog.ResolveQuantity(n))).ToList();
        var groups = new Dictionary<string, GroupAccumulator>(StringComparer.Ordinal);
        var scanned = Scan(s, filter, e =>
        {
            var keyParts = new List<string>();
            string? typeName = null;
            int? levelId = null;
            if (groupBy.Contains("type"))
            {
                typeName = e.TypeName;
                keyParts.Add(typeName);
            }

            if (groupBy.Contains("level"))
            {
                levelId = e.LevelId;
                keyParts.Add(levelId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-");
            }

            var key = string.Join("|", keyParts);
            if (!groups.TryGetValue(key, out var acc))
            {
                groups[key] = acc = new GroupAccumulator(typeName, levelId, levelId is int l ? e.LevelName : null);
            }

            acc.Count++;
            if (quantities.Count > 0)
            {
                var container = e.ComObject.GetObject(RengaApi.IModelObject.GetQuantities);
                foreach (var (name, id) in quantities)
                {
                    var q = container is null ? null : QuantityReader.Read(container, id);
                    acc.Add(name, q);
                }
            }

            return true;
        });

        return new
        {
            scanned,
            group_by = groupBy,
            groups = groups.Values.OrderByDescending(g => g.Count).Select(g => g.ToResult()).ToList(),
            units = UnitsLegend,
        };
    }

    public static object Search(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var filter = ElementFilter.FromParams(p, ctx.Options.MaxIdsPerRequest * 10);
        var paging = Paging.FromParams(p, 100, ctx.Options.MaxPageSize);
        var matchAll = (p.GetOptionalString("match", 8) ?? "all") switch
        {
            "all" => true,
            "any" => false,
            _ => throw BridgeException.InvalidArgument("'match' must be 'all' or 'any'."),
        };
        var caseSensitive = p.GetBool("case_sensitive", false);
        var resolver = new FieldResolver(s);
        var conditions = p.GetObjectArray("conditions", 20, required: false).Select(c =>
        {
            var op = c.GetString("op", 32);
            if (!ConditionEvaluator.Operators.Contains(op))
            {
                throw BridgeException.InvalidArgument($"Unknown operator '{op}'.", new { allowed = ConditionEvaluator.Operators.ToArray() });
            }

            var field = resolver.Resolve(FieldRef.ParseKind(c.GetString("field", 32)), c.GetOptionalString("key", 256));
            return (Field: field, Op: op, Value: c.Element("value"));
        }).ToList();

        var results = new List<object>();
        var matched = 0;
        var scanned = Scan(s, filter, e =>
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            var ok = conditions.Count == 0 || matchAll;
            foreach (var c in conditions)
            {
                var v = FieldResolver.Read(e, c.Field);
                values[c.Field.Kind.ToString().ToLowerInvariant() + (c.Field.Kind is FieldKind.Property or FieldKind.Parameter or FieldKind.Quantity ? ":" + c.Field.Key : string.Empty)] = v.Value;
                var r = ConditionEvaluator.Evaluate(c.Op, v.Exists, v.Value, c.Value, caseSensitive);
                if (matchAll && !r)
                {
                    ok = false;
                    break;
                }

                if (!matchAll && r)
                {
                    ok = true;
                }
            }

            if (ok)
            {
                if (matched >= paging.Offset && results.Count < paging.Limit)
                {
                    results.Add(new { element = e.Brief(), matched_values = values });
                }

                matched++;
            }

            return true;
        });

        return new { total_matched = matched, offset = paging.Offset, limit = paging.Limit, returned = results.Count, scanned, results };
    }

    public static object Snapshot(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var filter = ElementFilter.FromParams(p, ctx.Options.MaxIdsPerRequest * 10);
        var paging = Paging.FromParams(p, 500, ctx.Options.MaxSnapshotPage);
        var resolver = new FieldResolver(s);
        var properties = p.GetStringArray("properties", 50, 256).Select(k => resolver.Resolve(FieldKind.Property, k)).ToList();
        var parameters = p.GetStringArray("parameters", 50, 256).Select(k => resolver.Resolve(FieldKind.Parameter, k)).ToList();
        var quantities = p.GetStringArray("quantities", 20, 128).Select(k => resolver.Resolve(FieldKind.Quantity, k)).ToList();
        var includeMaterials = p.GetBool("include_materials", false);
        var includeMark = p.GetBool("include_mark", true);
        var allProperties = p.GetBool("all_properties", false);

        var rows = new List<object>();
        var matched = 0;
        var scanned = Scan(s, filter, e =>
        {
            if (matched >= paging.Offset && rows.Count < paging.Limit)
            {
                rows.Add(SnapshotRow(s, e, properties, parameters, quantities, includeMaterials, includeMark, allProperties));
            }

            matched++;
            return true;
        });

        return new
        {
            total_matched = matched,
            offset = paging.Offset,
            limit = paging.Limit,
            returned = rows.Count,
            has_more = paging.Offset + rows.Count < matched,
            scanned,
            units = UnitsLegend,
            elements = rows,
        };
    }

    public static object Selection(RequestContext ctx)
    {
        var s = ctx.Renga;
        var selection = s.Application.GetRequiredObject(RengaApi.IApplication.Selection);
        var ids = selection.GetIntArray(RengaApi.ISelection.GetSelectedObjects);
        var limit = ctx.Params.GetInt("limit", 200, 1, ctx.Options.MaxPageSize);
        var elements = new List<ElementBrief>();
        if (ids.Length > 0)
        {
            _ = s.Project; // selection only meaningful with an open project
        }

        foreach (var id in ids.Take(limit))
        {
            s.Check();
            var obj = s.TryGetObject(id);
            if (obj is not null)
            {
                elements.Add(new ElementReader(s, id, obj).Brief());
            }
        }

        return new { selected_count = ids.Length, returned = elements.Count, element_ids = ids, elements };
    }

    public static readonly object UnitsLegend = new
    {
        length = Units.Millimetre,
        elevation = Units.Millimetre,
        area = Units.SquareMetre,
        volume = Units.CubicMetre,
        mass = Units.Kilogram,
        angle = Units.Degree,
        parameters = "raw API values; see 'unit' / 'unit_confirmed' on each parameter",
    };

    private static readonly string[] GeometryQuantities =
    {
        "OverallLength", "OverallWidth", "OverallHeight", "OverallDepth", "NominalLength", "NominalWidth",
        "NominalHeight", "NominalThickness", "Perimeter", "NetFootprintArea", "NetVolume", "GrossVolume",
        "RelativeObjectBottomElevation", "RelativeObjectTopElevation",
    };

    private static Dictionary<string, object?> SnapshotRow(
        RengaSession s, ElementReader e, List<FieldRef> properties, List<FieldRef> parameters, List<FieldRef> quantities,
        bool includeMaterials, bool includeMark, bool allProperties)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = e.Id,
            ["unique_id"] = e.UniqueId,
            ["type_id"] = e.TypeId,
            ["type_name"] = e.TypeName,
            ["name"] = e.Name,
            ["level_id"] = e.LevelId,
            ["level_name"] = e.LevelName,
        };
        if (includeMark)
        {
            row["mark"] = e.Mark;
        }

        if (properties.Count > 0 || allProperties)
        {
            var container = e.ComObject.GetObject(RengaApi.IModelObject.GetProperties);
            var props = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (container is not null)
            {
                if (allProperties)
                {
                    foreach (var v in PropertyService.ReadContainer(s, container, null))
                    {
                        props[v.Name] = new { id = v.Id, type = v.Type, has_value = v.HasValue, value = v.Value, unit = v.Unit };
                    }
                }

                foreach (var f in properties)
                {
                    var dto = FieldResolver.ReadPropertyDto(container, f.Ids);
                    props[f.Key] = dto is null ? new { exists = false } : new { exists = true, id = dto.Id, type = dto.Type, has_value = dto.HasValue, value = dto.Value, unit = dto.Unit };
                }
            }

            row["properties"] = props;
        }

        if (parameters.Count > 0)
        {
            var container = e.ComObject.GetObject(RengaApi.IModelObject.GetParameters);
            var pars = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var f in parameters)
            {
                var dto = container is null ? null : FieldResolver.ReadParameterDto(container, f.Ids[0]);
                pars[f.Key] = dto is null ? new { exists = false } : new { exists = true, value_type = dto.ValueType, has_value = dto.HasValue, value = dto.Value, unit = dto.Unit };
            }

            row["parameters"] = pars;
        }

        if (quantities.Count > 0)
        {
            var container = e.ComObject.GetObject(RengaApi.IModelObject.GetQuantities);
            var qs = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var f in quantities)
            {
                var q = container is null ? null : QuantityReader.Read(container, f.Ids[0]);
                qs[f.Key] = q is null ? new { exists = false } : new { exists = true, has_value = q.HasValue, value = q.Value, unit = q.Unit };
            }

            row["quantities"] = qs;
        }

        if (includeMaterials)
        {
            row["material"] = MaterialService.SummaryForElement(s, e);
        }

        return row;
    }

    private sealed class GroupAccumulator
    {
        private readonly Dictionary<string, (double Sum, int WithValue, int Missing, string? Unit)> sums = new(StringComparer.Ordinal);

        public GroupAccumulator(string? typeName, int? levelId, string? levelName)
        {
            TypeName = typeName;
            LevelId = levelId;
            LevelName = levelName;
        }

        public string? TypeName { get; }

        public int? LevelId { get; }

        public string? LevelName { get; }

        public int Count { get; set; }

        public void Add(string name, QuantityValueDto? q)
        {
            var current = sums.TryGetValue(name, out var c) ? c : (0d, 0, 0, null);
            if (q is { HasValue: true } && ConditionEvaluator.TryNumber(q.Value, out var v))
            {
                current = (current.Item1 + v, current.Item2 + 1, current.Item3, q.Unit);
            }
            else
            {
                current = (current.Item1, current.Item2, current.Item3 + 1, current.Item4);
            }

            sums[name] = current;
        }

        public object ToResult() => new
        {
            type_name = TypeName,
            level_id = LevelId,
            level_name = LevelName,
            count = Count,
            sums = sums.ToDictionary(kv => kv.Key, kv => (object)new { sum = Math.Round(kv.Value.Sum, 6), unit = kv.Value.Unit, with_value = kv.Value.WithValue, without_value = kv.Value.Missing }),
        };
    }

    /// <summary>Helper for JSON-typed parameters in tests.</summary>
    internal static JsonElement ToElement(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
