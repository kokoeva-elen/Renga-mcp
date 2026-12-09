using System.Text.Json;
using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;
using RengaMcp.Bridge.Protocol;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Styles (Renga's element types): choosing a style by name, assigning it to objects, reading and creating styles.
/// Styles live in IProject collections (IEntityCollection); objects reference them through parameters such as
/// DoorStyleId. Style id 0 means "no style": a door or window without a style is drawn as an empty opening.
/// New styles are created with IEntityCollection.CreateNewEntityArgs + Create (documented for the collections in
/// <see cref="Catalog.CreatableStyleCollections"/>); their settings are parameters of the IParameterContainer
/// obtained from the style entity (IEntity.GetInterfaceByName), edited inside an operation.
/// </summary>
public static class StyleService
{
    public sealed record StyleRef(int Id, string Name);

    /// <summary>Applying styles.create is disabled after Renga crashed in a live test (see Create). Tests switch it on.</summary>
    public static bool CreationEnabled { get; set; }

    /// <summary>Style parameters that identify the style itself and are never copied from another style.</summary>
    private static readonly HashSet<string> NotCopied = new(StringComparer.Ordinal) { "EntityName", "UniqueId" };

    public static IComObject Collection(RengaSession s, string key) =>
        s.Project.GetObject(Catalog.StyleCollection(key))
            ?? throw new BridgeException(ErrorCodes.NotSupported, $"The project has no style collection '{key}'.");

    public static List<StyleRef> List(RengaSession s, IComObject collection)
    {
        var list = new List<StyleRef>();
        foreach (var id in collection.GetIntArray(RengaApi.IEntityCollection.GetIds))
        {
            s.Check();
            var entity = collection.GetObject(RengaApi.IEntityCollection.GetById, id);
            if (entity is not null)
            {
                list.Add(new StyleRef(id, entity.GetString(RengaApi.IEntity.Name)));
            }
        }

        return list;
    }

    /// <summary>The style collection used by objects of a type (Door → DoorStyles), or null.</summary>
    public static string? CollectionForType(string? typeName) =>
        typeName is not null && Catalog.TypeStyles.TryGetValue(typeName, out var t) ? t.Collection : null;

    /// <summary>
    /// Resolves a style given as an id, as a name (exact, case-insensitive; otherwise a unique substring) or as
    /// "none" / 0 (no style). Ambiguous or unknown names are rejected with the list of candidates.
    /// </summary>
    public static StyleRef Resolve(RengaSession s, string collectionKey, JsonElement spec)
    {
        var collection = Collection(s, collectionKey);
        if (spec.ValueKind == JsonValueKind.Number)
        {
            if (!spec.TryGetInt32(out var id) || id < 0)
            {
                throw BridgeException.InvalidArgument("'style' must be a style name, a non-negative style id or \"none\".");
            }

            if (id == 0)
            {
                return new StyleRef(0, "(нет)");
            }

            var entity = collection.GetBool(RengaApi.IEntityCollection.Contains, id)
                ? collection.GetObject(RengaApi.IEntityCollection.GetById, id)
                : null;
            return entity is null
                ? throw BridgeException.NotFound($"Style id {id} is not in {collectionKey}.", new { collection = collectionKey, available = List(s, collection) })
                : new StyleRef(id, entity.GetString(RengaApi.IEntity.Name));
        }

        if (spec.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(spec.GetString()))
        {
            throw BridgeException.InvalidArgument("'style' must be a style name, a style id or \"none\".");
        }

        var name = spec.GetString()!.Trim();
        if (name.Equals("none", StringComparison.OrdinalIgnoreCase) || name == "(нет)")
        {
            return new StyleRef(0, "(нет)");
        }

        var all = List(s, collection);
        var exact = all.Where(x => string.Equals(x.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)).ToList();
        var matches = exact.Count > 0 ? exact : all.Where(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw BridgeException.NotFound($"No style named '{name}' in {collectionKey}.", new { collection = collectionKey, available = all }),
            _ => throw BridgeException.InvalidArgument($"The style name '{name}' is ambiguous in {collectionKey}; give the full name or the id.",
                new { collection = collectionKey, candidates = matches }),
        };
    }

    /// <summary>Resolves the 'style' / 'style_id' arguments of object creation. Returns null when neither is given.</summary>
    public static StyleRef? ResolveForCreation(RengaSession s, Params p, string typeName)
    {
        var spec = p.Element("style");
        var styleId = p.GetOptionalInt("style_id", 1);
        if (spec is not null && styleId is not null)
        {
            throw BridgeException.InvalidArgument("Pass either 'style' or 'style_id', not both.");
        }

        var collectionKey = CollectionForType(typeName);
        if (spec is null && styleId is null)
        {
            return null;
        }

        if (collectionKey is null)
        {
            // Types without a known style collection: an explicit id is passed through as before.
            return styleId is int raw
                ? new StyleRef(raw, "?")
                : throw BridgeException.InvalidArgument($"Objects of type {typeName} have no style collection known to this bridge; pass 'style_id'.");
        }

        return Resolve(s, collectionKey, spec ?? JsonSerializer.SerializeToElement(styleId!.Value));
    }

    /// <summary>Styles available for a type, for dry runs and error messages (null when the type has no style collection).</summary>
    public static object? AvailableFor(RengaSession s, string typeName)
    {
        var key = CollectionForType(typeName);
        if (key is null)
        {
            return null;
        }

        try
        {
            return new { collection = key, styles = List(s, Collection(s, key)) };
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.NotSupported or ErrorCodes.ComError)
        {
            return new { collection = key, styles = (List<StyleRef>?)null, error = ex.Message };
        }
    }

    /// <summary>bridge method <c>styles.parameters</c>: the parameters (settings) of one style.</summary>
    public static object Parameters(RequestContext ctx)
    {
        var s = ctx.Renga;
        var key = CanonicalKey(ctx.Params.GetString("collection", 64));
        var style = Resolve(s, key, ctx.Params.Element("style") ?? throw BridgeException.InvalidArgument("'style' is required."));
        if (style.Id == 0)
        {
            throw BridgeException.InvalidArgument("\"none\" is not a style.");
        }

        var entity = Collection(s, key).GetRequiredObject(RengaApi.IEntityCollection.GetById, style.Id);
        var container = entity.QueryInterfaceByName(RengaApi.IParameterContainer.InterfaceName);
        return new
        {
            collection = key,
            style = new { id = style.Id, name = style.Name, unique_id = entity.GetGuidString(RengaApi.IEntity.UniqueIdS) },
            parameters = container is null ? null : ParameterService.ReadContainer(container, s),
            notes = new[]
            {
                container is null ? "This style exposes no parameter container through the API." : "Writable parameters can be set with renga_create_style (new style).",
                "The shape of a door or window filling (number of leaves, glazing) is part of the style but is not exposed as API parameters: to get a particular filling, choose an existing style that has it.",
            },
        };
    }

    /// <summary>bridge method <c>styles.assign</c>: sets the style of objects (DoorStyleId, WindowStyleId...).</summary>
    public static object Assign(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var ids = p.GetIntArray("element_ids", 50, required: true).Distinct().ToList();
        var spec = p.Element("style") ?? throw BridgeException.InvalidArgument("'style' is required (name, id or \"none\").");
        var elements = ids.Select(id => new ElementReader(s, id, s.GetObjectOrThrow(id))).ToList();
        var keys = elements.Select(e => (Element: e, Key: CollectionForType(e.TypeName))).ToList();
        var unsupported = keys.Where(k => k.Key is null).Select(k => k.Element.Brief(withLevelName: false)).ToList();
        if (unsupported.Count > 0)
        {
            throw BridgeException.NotSupported("Some objects have no style that this bridge can assign.", new { elements = unsupported, supported_types = Catalog.TypeStyles.Keys.Order(StringComparer.Ordinal) });
        }

        var collections = keys.Select(k => k.Key!).Distinct(StringComparer.Ordinal).ToList();
        if (collections.Count > 1)
        {
            throw BridgeException.InvalidArgument("All objects must use the same style collection (e.g. only doors or only windows).", new { collections });
        }

        var key = collections[0];
        var style = Resolve(s, key, spec);
        var parameterName = Catalog.TypeStyles[elements[0].TypeName].Parameter;
        var parameterId = GuidArg.Braced(Catalog.ResolveParameter(parameterName));
        var styles = List(s, Collection(s, key)).ToDictionary(x => x.Id, x => x.Name);
        var plan = elements.Select(e =>
        {
            var handle = StyleParameter(e, parameterId, parameterName);
            var before = handle.GetInt(RengaApi.IParameter.GetIntValue);
            return new
            {
                element = e.Brief(withLevelName: false),
                Handle = handle,
                before = new { id = before, name = before == 0 ? "(нет)" : styles.GetValueOrDefault(before, "?") },
            };
        }).ToList();
        var warnings = new List<string>();
        if (style.Id == 0 && key is "DoorStyles" or "WindowStyles")
        {
            warnings.Add("Without a style a door or window is drawn as an empty opening.");
        }

        var preview = plan.Select(x => new { x.element, x.before, after = new { id = style.Id, name = style.Name } }).ToList();
        if (dryRun)
        {
            return new { dry_run = true, status = "valid", collection = key, parameter = parameterName, style = new { id = style.Id, name = style.Name }, items = preview, warnings };
        }

        // Renga 9.3 reports the new style id only after IOperation.Apply (inside the operation the parameter still
        // reads the old value), so the result is checked after the operation.
        OperationRunner.Run(s, () =>
        {
            foreach (var x in plan)
            {
                x.Handle.Call(RengaApi.IParameter.SetIntValue, style.Id);
            }
        });

        var notApplied = ids.Where(id =>
        {
            var e = new ElementReader(s, id, s.GetObjectOrThrow(id));
            var handle = StyleParameter(e, parameterId, parameterName);
            return handle.GetInt(RengaApi.IParameter.GetIntValue) != style.Id;
        }).ToList();
        if (notApplied.Count > 0)
        {
            warnings.Add($"Renga did not apply the style to objects {string.Join(", ", notApplied)}; check them in Renga (Ctrl+Z reverts the whole operation).");
        }

        var after = ids.Select(id => new ElementReader(s, id, s.GetObjectOrThrow(id)).Brief(withLevelName: false)).ToList();
        return new { dry_run = false, status = notApplied.Count == 0 ? "applied" : "partially_applied", collection = key, parameter = parameterName, style = new { id = style.Id, name = style.Name }, items = preview, elements_after = after, warnings };
    }

    /// <summary>
    /// bridge method <c>styles.create</c>: creates an empty style with a name only (IEntityCollection.Create with the
    /// style entity type in INewEntityArgs.TypeIdS, as in the open-source renga_ai). Settings are changed afterwards,
    /// step by step, with <c>styles.set_parameters</c>.
    /// History: on Renga 9.3 (2026-10-19) Renga crashed shortly after a door style was created and, in the same
    /// operation, its enumeration parameters (Casing, TransomConstruction) were set while the style had no casing or
    /// transom dimensions. Applying therefore requires 'experimental': true until creation is confirmed to be safe.
    /// </summary>
    public static object Create(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var key = CanonicalKey(p.GetString("collection", 64));
        if (!Catalog.CreatableStyleCollections.Contains(key))
        {
            throw BridgeException.NotSupported($"Styles cannot be created in {key} through the API.", new { creatable = Catalog.CreatableStyleCollections.Order(StringComparer.Ordinal) });
        }

        if (key is "DoorStyles" or "WindowStyles")
        {
            // Verified with the user on Renga 9.3 (2026-10-19): a door style created through the API has no leaf
            // (полотно) in its filling, and Renga crashed with such a style. The filling layout (leaves, transom,
            // glazing) is not available in the API, so a usable door or window style cannot be created from it.
            throw BridgeException.NotSupported(
                $"New {(key == "DoorStyles" ? "door" : "window")} styles cannot be created through the API: the filling (leaves, sashes, glazing) is not exposed, and a style without a leaf crashed Renga. Create the style in Renga (Стили → add, with at least one leaf), then change its parameters with renga_set_style_parameters and assign it with renga_set_element_style.");
        }

        if (key == "ElementStyles")
        {
            throw BridgeException.NotSupported("Element styles need a 3D model file (INewEntityArgs.FilePath), which this bridge does not set.");
        }

        if (p.Has("based_on") || p.Has("parameters"))
        {
            throw BridgeException.InvalidArgument("A style is created with a name only; set its parameters afterwards with styles.set_parameters (renga_set_style_parameters), one step at a time.");
        }

        var name = p.GetString("name", 256).Trim();
        if (name.Length == 0)
        {
            throw BridgeException.InvalidArgument("'name' must not be empty.");
        }

        var collection = Collection(s, key);
        var existing = List(s, collection);
        if (existing.Any(x => string.Equals(x.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            throw BridgeException.InvalidArgument($"A style named '{name}' already exists in {key}.");
        }

        Guid? styleType = RengaSdkConstants.EntityTypes.TryGetValue(key[..^1], out var st) ? st : null;
        var categoryId = p.GetOptionalInt("category_id", 1);
        var plan = new { collection = key, name, type_id = styleType?.ToString("D"), category_id = categoryId };
        var warnings = new List<string>
        {
            "Experimental: in an earlier test Renga crashed shortly after a style created through the API was edited. Use a test project and save your work first.",
        };
        if (dryRun)
        {
            return new { dry_run = true, status = "valid", plan, warnings };
        }

        if (!CreationEnabled && !p.GetBool("experimental", false))
        {
            throw BridgeException.NotSupported("Creating styles is experimental: pass 'experimental': true (use a test project; Renga crashed once after an API-created style was edited).", new { plan });
        }

        var createdId = 0;
        OperationRunner.Run(s, () =>
        {
            var args = collection.GetRequiredObject(RengaApi.IEntityCollection.CreateNewEntityArgs);
            if (styleType is Guid t)
            {
                args.Put(RengaApi.INewEntityArgs.Put_TypeIdS, GuidArg.Braced(t));
            }

            if (categoryId is int c)
            {
                args.Put(RengaApi.INewEntityArgs.Put_CategoryId, c);
            }

            var entity = collection.GetObject(RengaApi.IEntityCollection.Create, args)
                ?? throw new BridgeException(ErrorCodes.OperationFailed, "Renga did not create the style (IEntityCollection.Create returned null).", new { plan });
            createdId = entity.GetInt(RengaApi.IEntity.Id);
            var container = entity.QueryInterfaceByName(RengaApi.IParameterContainer.InterfaceName)
                ?? throw new BridgeException(ErrorCodes.NotSupported, "The new style exposes no parameters, so its name cannot be set; the creation was rolled back.");
            SetParameter(container, Catalog.ResolveParameter("EntityName"), "EntityName", JsonSerializer.SerializeToElement(name));
        });

        var fresh = Collection(s, key).GetRequiredObject(RengaApi.IEntityCollection.GetById, createdId);
        var actualName = fresh.GetString(RengaApi.IEntity.Name);
        if (!string.Equals(actualName.Trim(), name, StringComparison.Ordinal))
        {
            warnings.Add($"Renga created the style but its name is '{actualName}', not '{name}'.");
        }

        var container2 = fresh.QueryInterfaceByName(RengaApi.IParameterContainer.InterfaceName);
        return new
        {
            dry_run = false,
            status = "applied",
            style = new { id = createdId, name = actualName, unique_id = fresh.GetGuidString(RengaApi.IEntity.UniqueIdS), collection = key },
            parameters = container2 is null ? null : ParameterService.ReadContainer(container2, s),
            warnings,
            next = "Check the style in Renga, then set parameters one step at a time with renga_set_style_parameters.",
        };
    }

    /// <summary>
    /// bridge method <c>styles.set_parameters</c>: changes parameters of an existing style in one operation and
    /// reports, after Apply, the requested and actual values and the parameters that appeared or disappeared
    /// (switching on a feature such as the lining makes its dimensions available).
    /// Enumeration parameters accept only codes that Renga already uses for that parameter in some style of the
    /// collection (the codes do not follow the item order), so no unknown code is ever written.
    /// </summary>
    public static object SetParameters(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var key = CanonicalKey(p.GetString("collection", 64));
        var style = Resolve(s, key, p.Element("style") ?? throw BridgeException.InvalidArgument("'style' is required."));
        if (style.Id == 0)
        {
            throw BridgeException.InvalidArgument("\"none\" is not a style.");
        }

        var collection = Collection(s, key);
        var container = collection.GetRequiredObject(RengaApi.IEntityCollection.GetById, style.Id).QueryInterfaceByName(RengaApi.IParameterContainer.InterfaceName)
            ?? throw BridgeException.NotSupported("This style exposes no parameters.");
        var before = ParameterService.ReadContainer(container, s);
        var observedCodes = ObservedEnumCodes(s, collection);
        var changes = p.GetObjectArray("parameters", 30).Select(o =>
        {
            var label = o.GetString("parameter", 256);
            var id = Catalog.ResolveParameter(label);
            var value = o.Element("value") ?? throw BridgeException.InvalidArgument("Each entry of 'parameters' needs 'value'.");
            var current = before.FirstOrDefault(v => string.Equals(v.Id, id.ToString("D"), StringComparison.OrdinalIgnoreCase))
                ?? throw BridgeException.NotFound($"The style has no parameter '{label}' now (it may appear after switching on the feature it belongs to).",
                    new { parameter = label, available = before.Where(v => v.Writable).Select(v => v.SdkName ?? v.Name) });
            if (!current.Writable)
            {
                throw new BridgeException(ErrorCodes.ReadOnly, $"Style parameter '{label}' is read-only now (it may depend on another setting).");
            }

            if (NotCopied.Contains(current.SdkName ?? current.Name) && current.SdkName != "EntityName")
            {
                throw BridgeException.InvalidArgument($"'{label}' cannot be changed.");
            }

            if (current.ParameterType == "AppDefinedEnum" && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString()!.Trim();
                if (!VerifiedEnumCodes.TryGetValue(current.SdkName ?? string.Empty, out var table) || !table.TryGetValue(text, out var mapped))
                {
                    throw BridgeException.InvalidArgument($"'{label}': item '{text}' is not in the verified table; pass one of the listed items or a code used by an existing style.",
                        new { parameter = label, items = VerifiedEnumCodes.GetValueOrDefault(current.SdkName ?? string.Empty)?.Keys });
                }

                value = JsonSerializer.SerializeToElement(mapped);
            }

            if (current.ParameterType == "AppDefinedEnum")
            {
                var known = new SortedSet<int>(observedCodes.GetValueOrDefault(id) ?? new SortedSet<int>());
                known.UnionWith(VerifiedEnumCodes.GetValueOrDefault(current.SdkName ?? string.Empty)?.Values ?? Array.Empty<int>());
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var code) || !known.Contains(code))
                {
                    throw BridgeException.InvalidArgument($"'{label}' is a list whose codes do not follow the item order; only codes already used by styles of {key} are accepted.",
                        new { parameter = label, items = current.EnumItems, known_codes = known });
                }
            }

            if (current.ParameterType == "Length" && (value.ValueKind != JsonValueKind.Number || value.GetDouble() <= 0))
            {
                throw BridgeException.InvalidArgument($"'{label}' must be a positive length in mm.");
            }

            return (Label: current.SdkName ?? label, Id: id, Value: value, Before: current.Value);
        }).ToList();
        if (changes.Count == 0)
        {
            throw BridgeException.InvalidArgument("'parameters' must not be empty.");
        }

        var plan = changes.Select(c => new { parameter = c.Label, before = c.Before, value = c.Value }).ToList();
        if (dryRun)
        {
            return new { dry_run = true, status = "valid", style = new { id = style.Id, name = style.Name }, plan };
        }

        OperationRunner.Run(s, () =>
        {
            foreach (var c in changes)
            {
                SetParameter(container, c.Id, c.Label, c.Value);
            }
        });

        var freshContainer = Collection(s, key).GetRequiredObject(RengaApi.IEntityCollection.GetById, style.Id).QueryInterfaceByName(RengaApi.IParameterContainer.InterfaceName)!;
        var after = ParameterService.ReadContainer(freshContainer, s);
        var result = changes.Select(c =>
        {
            var now = after.FirstOrDefault(v => string.Equals(v.Id, c.Id.ToString("D"), StringComparison.OrdinalIgnoreCase));
            object requested = c.Value.ValueKind switch
            {
                JsonValueKind.Number => c.Value.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => c.Value.GetString() ?? string.Empty,
            };
            var applied = now is not null && Equals(Normalize(now.Value), Normalize(requested));
            return new { parameter = c.Label, before = c.Before, requested, actual = now?.Value, applied };
        }).ToList();
        string Key(ParameterValueDto v) => v.SdkName ?? v.Name;
        var beforeKeys = before.Where(v => v.Writable).Select(Key).ToHashSet();
        var afterKeys = after.Where(v => v.Writable).Select(Key).ToHashSet();
        return new
        {
            dry_run = false,
            status = result.All(r => r.applied) ? "applied" : "partially_applied",
            style = new { id = style.Id, name = style.Name },
            items = result,
            became_writable = after.Where(v => v.Writable && !beforeKeys.Contains(Key(v))).Select(v => new { parameter = Key(v), value = v.Value, unit = v.Unit }).ToList(),
            became_read_only = before.Where(v => v.Writable && !afterKeys.Contains(Key(v))).Select(Key).ToList(),
        };
    }

    private static object? Normalize(object? v) => v switch
    {
        int i => (double)i,
        long l => (double)l,
        float f => (double)f,
        _ => v,
    };

    /// <summary>
    /// Item → code tables verified on Renga 9.3 (2026-10-19): the user set each item in the Renga style editor and
    /// the codes were read through the API. Casing counts from 0, TransomConstruction from 1.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> VerifiedEnumCodes =
        new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal)
        {
            ["Casing"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Нет"] = 0, ["Снаружи"] = 1, ["Изнутри"] = 2, ["Изнутри и снаружи"] = 3 },
            ["TransomConstruction"] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Нет"] = 1, ["(нет)"] = 1, ["Глухая"] = 2, ["Остеклённая"] = 3, ["Остекленная"] = 3 },
        };

    /// <summary>Enumeration codes that styles of the collection already use, per parameter id.</summary>
    private static Dictionary<Guid, SortedSet<int>> ObservedEnumCodes(RengaSession s, IComObject collection)
    {
        var codes = new Dictionary<Guid, SortedSet<int>>();
        foreach (var st in List(s, collection))
        {
            var c = collection.GetObject(RengaApi.IEntityCollection.GetById, st.Id)?.QueryInterfaceByName(RengaApi.IParameterContainer.InterfaceName);
            if (c is null)
            {
                continue;
            }

            foreach (var v in ParameterService.ReadContainer(c, s).Where(v => v.ParameterType == "AppDefinedEnum" && v.HasValue && v.Value is int))
            {
                var id = Guid.Parse(v.Id);
                if (!codes.TryGetValue(id, out var set))
                {
                    codes[id] = set = new SortedSet<int>();
                }

                set.Add((int)v.Value!);
            }
        }

        return codes;
    }

    private static IComObject StyleParameter(ElementReader e, string parameterId, string parameterName)
    {
        var container = e.ComObject.GetObject(RengaApi.IModelObject.GetParameters)
            ?? throw BridgeException.NotSupported($"{e.Name} has no parameters.");
        if (!container.GetBool(RengaApi.IParameterContainer.ContainsS, parameterId))
        {
            throw BridgeException.NotSupported($"{e.Name} has no parameter {parameterName}.", new { element = e.Brief(withLevelName: false) });
        }

        var handle = container.GetRequiredObject(RengaApi.IParameterContainer.GetS, parameterId);
        if (handle.GetBool(RengaApi.IParameter.IsReadOnly))
        {
            throw new BridgeException(ErrorCodes.ReadOnly, $"The style of {e.Name} is read-only ({parameterName}).", new { element = e.Brief(withLevelName: false) });
        }

        return handle;
    }

    private static object? SetParameter(IComObject container, Guid id, string label, JsonElement value)
    {
        var key = GuidArg.Braced(id);
        if (!container.GetBool(RengaApi.IParameterContainer.ContainsS, key))
        {
            throw BridgeException.NotFound($"The style has no parameter '{label}'.", new { parameter = label });
        }

        var handle = container.GetRequiredObject(RengaApi.IParameterContainer.GetS, key);
        if (handle.GetBool(RengaApi.IParameter.IsReadOnly))
        {
            throw new BridgeException(ErrorCodes.ReadOnly, $"Style parameter '{label}' is read-only.");
        }

        var type = (ParameterValueType)handle.GetInt(RengaApi.IParameter.ValueType);
        var converted = PropertyValueConverter.ForParameter(type, value);
        handle.Call(converted.Setter, converted.Arguments);
        return ParameterReader.ReadValue(handle, type);
    }

    private static string CanonicalKey(string key) =>
        Catalog.StyleCollections.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)).Key
            ?? throw BridgeException.InvalidArgument($"Unknown style collection '{key}'.", new { allowed = Catalog.StyleCollections.Select(c => c.Key).ToArray() });
}
