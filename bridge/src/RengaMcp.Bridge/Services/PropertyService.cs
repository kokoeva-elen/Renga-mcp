using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;

namespace RengaMcp.Bridge.Services;

/// <summary>Properties (IPropertyContainer / IProperty / IPropertyManager).</summary>
public static class PropertyService
{
    public static IReadOnlyList<PropertyValueDto> ReadAll(RengaSession s, ElementReader e, bool includeExpressions)
    {
        var container = e.ComObject.GetObject(RengaApi.IModelObject.GetProperties);
        if (container is null)
        {
            return Array.Empty<PropertyValueDto>();
        }

        var ctx = new PropertyContext(s.PropertyManager, includeExpressions) { ObjectTypeId = e.TypeGuid };
        return ReadContainer(s, container, ctx);
    }

    public static List<PropertyValueDto> ReadContainer(RengaSession s, IComObject container, PropertyContext? ctx)
    {
        var result = new List<PropertyValueDto>();
        var ids = container.GetRequiredObject(RengaApi.IPropertyContainer.GetIds);
        var count = ids.GetInt(RengaApi.IGuidCollection.Count);
        for (var i = 0; i < count; i++)
        {
            s.Check();
            var idS = ids.GetString(RengaApi.IGuidCollection.GetS, i);
            if (!Guid.TryParse(idS, out var g))
            {
                continue;
            }

            var p = container.GetObject(RengaApi.IPropertyContainer.GetS, GuidArg.Braced(g));
            if (p is not null)
            {
                result.Add(PropertyReader.Read(p, ctx));
            }
        }

        return result;
    }

    /// <summary>bridge method <c>elements.properties</c>.</summary>
    public static object Get(RequestContext ctx)
    {
        var s = ctx.Renga;
        var ids = ctx.Params.GetIntArray("element_ids", ctx.Options.MaxIdsPerRequest, required: true);
        var includeExpressions = ctx.Params.GetBool("include_expressions", false);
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
            items.Add(new { element = e.Brief(withLevelName: false), properties = ReadAll(s, e, includeExpressions) });
        }

        return new
        {
            items,
            notes = includeExpressions
                ? new[] { "writable=false means the property value is computed by an expression (IPropertyManager.GetExpressionS); the API exposes no other read-only flag for properties." }
                : new[] { "Pass include_expressions=true to detect computed (expression-based) properties." },
        };
    }

    /// <summary>bridge method <c>project.properties</c>: registered properties and project-level values.</summary>
    public static object ProjectProperties(RequestContext ctx)
    {
        var s = ctx.Renga;
        var pm = s.PropertyManager;
        var includeAssignments = ctx.Params.GetBool("include_assignments", true);
        var assignmentTypes = new List<Guid>();
        if (includeAssignments)
        {
            // Check assignments against the object types that are present in the model.
            var present = new HashSet<Guid>();
            foreach (var id in s.AllObjectIds())
            {
                s.Check();
                var obj = s.TryGetObject(id);
                if (obj is not null && Guid.TryParse(obj.GetString(RengaApi.IModelObject.ObjectTypeS), out var t))
                {
                    present.Add(t);
                }
            }

            assignmentTypes.AddRange(present);
        }

        var registered = new List<object>();
        var count = pm.GetInt(RengaApi.IPropertyManager.PropertyCount);
        var propCtx = new PropertyContext(pm, false);
        for (var i = 0; i < count; i++)
        {
            s.Check();
            var idS = pm.GetString(RengaApi.IPropertyManager.GetPropertyIdS, i);
            if (!Guid.TryParse(idS, out var g))
            {
                continue;
            }

            var type = (PropertyType)pm.GetInt(RengaApi.IPropertyManager.GetPropertyTypeS, GuidArg.Braced(g));
            var assigned = includeAssignments
                ? assignmentTypes.Where(t => pm.GetBool(RengaApi.IPropertyManager.IsPropertyAssignedToTypeS, GuidArg.Braced(g), GuidArg.Braced(t)))
                    .Select(Catalog.TypeName).OrderBy(n => n, StringComparer.Ordinal).ToList()
                : null;
            registered.Add(new
            {
                id = g.ToString("D"),
                name = pm.GetString(RengaApi.IPropertyManager.GetPropertyNameS, GuidArg.Braced(g)),
                type = Units.ShortName(type),
                unit = Units.ForPropertyType(type),
                enum_items = type == PropertyType.PropertyType_Enumeration ? propCtx.EnumItems(g.ToString("D")) : null,
                assigned_to_types_present_in_model = assigned,
            });
        }

        var project = s.Project;
        return new
        {
            registered_properties = registered,
            project_info = ReadInfoProperties(s, project.GetObject(RengaApi.IProject.ProjectInfo), RengaApi.IProjectInfo.GetProperties),
            building_info = ReadInfoProperties(s, project.GetObject(RengaApi.IProject.BuildingInfo), RengaApi.IBuildingInfo.GetProperties),
            site_info = ReadInfoProperties(s, project.GetObject(RengaApi.IProject.SiteInfo), RengaApi.ISiteInfo.GetProperties),
            notes = new[] { "In Renga, properties are registered in the project and assigned to object TYPES (not to individual objects)." },
        };
    }

    private static List<PropertyValueDto>? ReadInfoProperties(RengaSession s, IComObject? info, ComMember getProperties)
    {
        var container = info?.GetObject(getProperties);
        return container is null ? null : ReadContainer(s, container, null);
    }

    /// <summary>bridge method <c>properties.set</c> (batch).</summary>
    public static object Set(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var mode = p.GetOptionalString("mode", 16) ?? "atomic";
        var items = p.GetObjectArray("items", ctx.Options.MaxBatchItems);
        var resolver = new FieldResolver(s);
        var plan = new List<PlannedChange>(items.Count);
        var seen = new HashSet<(int, string)>();
        for (var index = 0; index < items.Count; index++)
        {
            s.Check();
            var item = items[index];
            int? elementId = null;
            string? key = null;
            try
            {
                elementId = item.GetInt("element_id", null, 1);
                key = item.GetString("property", 256);
                var reset = item.GetBool("reset", false);
                if (!reset && !item.Has("value"))
                {
                    throw BridgeException.InvalidArgument("'value' is required unless reset=true.");
                }

                var e = new ElementReader(s, elementId.Value, s.GetObjectOrThrow(elementId.Value));
                var container = e.ComObject.GetObject(RengaApi.IModelObject.GetProperties)
                    ?? throw BridgeException.NotSupported("This object does not support properties.");
                var field = resolver.Resolve(FieldKind.Property, key);
                var propId = field.Ids.FirstOrDefault(g => container.GetBool(RengaApi.IPropertyContainer.ContainsS, GuidArg.Braced(g)));
                if (propId == Guid.Empty)
                {
                    throw BridgeException.NotFound($"Property '{key}' is not assigned to objects of type {e.TypeName}. Assign it to the type first (renga_assign_property).",
                        new { element_id = elementId, type = e.TypeName });
                }

                if (!seen.Add((elementId.Value, propId.ToString("D"))))
                {
                    throw BridgeException.InvalidArgument("The same property of the same element appears twice in the batch.");
                }

                var handle = container.GetRequiredObject(RengaApi.IPropertyContainer.GetS, GuidArg.Braced(propId));
                var before = PropertyReader.Read(handle);
                var propCtx = new PropertyContext(s.PropertyManager, true);
                var expression = propCtx.Expression(propId.ToString("D"), e.TypeGuid);
                if (expression is not null)
                {
                    throw new BridgeException(ErrorCodes.ReadOnly, "The property value is computed by an expression and cannot be set directly.",
                        new { expression });
                }

                var type = (PropertyType)handle.GetInt(RengaApi.IProperty.Type);
                var converted = reset ? null : PropertyValueConverter.ForProperty(type, item.Element("value")!.Value, propCtx.EnumItems(propId.ToString("D")));
                plan.Add(new PlannedChange
                {
                    Index = index,
                    ElementId = elementId,
                    Target = $"property:{before.Name} ({propId:D})",
                    Before = new { has_value = before.HasValue, value = before.Value, unit = before.Unit, type = before.Type },
                    Value = converted,
                    Reset = reset,
                    Handle = handle,
                });
            }
            catch (BridgeException ex) when (ex.Code is not (ErrorCodes.RengaDisconnected or ErrorCodes.NoProject or ErrorCodes.RengaBusy))
            {
                plan.Add(PlannedChange.Rejected(index, elementId, key is null ? null : "property:" + key, ex));
            }
        }

        return BatchWriter.Execute(s, plan, dryRun, mode, change =>
        {
            var after = PropertyReader.Read(change.Handle!);
            return new { has_value = after.HasValue, value = after.Value, unit = after.Unit };
        });
    }

    /// <summary>bridge method <c>properties.register</c>: creates a project property (IPropertyManager.RegisterPropertyS2).</summary>
    public static object Register(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var name = p.GetString("name", 256).Trim();
        if (name.Length == 0)
        {
            throw BridgeException.InvalidArgument("'name' must not be empty.");
        }

        var typeName = p.GetString("type", 32);
        if (!PropertyValueConverter.WritableTypes.TryGetValue(typeName, out var type))
        {
            throw BridgeException.InvalidArgument($"Unknown property type '{typeName}'.", new { allowed = PropertyValueConverter.WritableTypes.Keys.ToArray() });
        }

        var idText = p.GetOptionalString("id", 64);
        Guid id;
        if (idText is null)
        {
            id = Guid.NewGuid();
        }
        else if (!Guid.TryParse(idText, out id))
        {
            throw BridgeException.InvalidArgument("'id' must be a GUID.");
        }

        var enumItems = p.GetStringArray("enum_items", 500, 256);
        if (type == PropertyType.PropertyType_Enumeration && enumItems.Count == 0)
        {
            throw BridgeException.InvalidArgument("Enumeration properties require 'enum_items'.");
        }

        if (enumItems.Distinct(StringComparer.Ordinal).Count() != enumItems.Count)
        {
            throw BridgeException.InvalidArgument("'enum_items' must be unique.");
        }

        var types = p.GetStringArray("assign_to_types", 100).Select(Catalog.ResolveEntityType).Distinct().ToList();
        var pm = s.PropertyManager;
        if (pm.GetBool(RengaApi.IPropertyManager.IsPropertyRegisteredS, GuidArg.Braced(id)))
        {
            throw new BridgeException(ErrorCodes.InvalidArgument, $"A property with id {id:D} is already registered.", new { id = id.ToString("D") });
        }

        var resolver = new FieldResolver(s);
        var warnings = new List<string>();
        if (resolver.PropertyIdsByName.TryGetValue(name, out var sameName) && sameName.Count > 0)
        {
            warnings.Add($"Another property with the name '{name}' already exists ({string.Join(", ", sameName.Select(g => g.ToString("D")))}). Names are not unique keys in Renga.");
        }

        var plan = new
        {
            id = id.ToString("D"),
            name,
            type = Units.ShortName(type),
            unit = Units.ForPropertyType(type),
            enum_items = type == PropertyType.PropertyType_Enumeration ? enumItems : null,
            assign_to_types = types.Select(Catalog.TypeName).ToList(),
        };

        if (dryRun)
        {
            return new { dry_run = true, status = "valid", plan, warnings };
        }

        OperationRunner.Run(s, () =>
        {
            var description = pm.GetRequiredObject(RengaApi.IPropertyManager.CreatePropertyDescription, name, (int)type);
            if (type == PropertyType.PropertyType_Enumeration)
            {
                // Cast to object: a bare string[] would be expanded by the params array (array covariance).
                description.Call(RengaApi.IPropertyDescription.SetEnumerationItems, (object)enumItems.ToArray());
            }

            pm.Call(RengaApi.IPropertyManager.RegisterPropertyS2, GuidArg.Braced(id), description);
            foreach (var t in types)
            {
                pm.Call(RengaApi.IPropertyManager.AssignPropertyToTypeS, GuidArg.Braced(id), GuidArg.Braced(t));
            }
        });

        var registeredNow = pm.GetBool(RengaApi.IPropertyManager.IsPropertyRegisteredS, GuidArg.Braced(id));
        return new { dry_run = false, status = registeredNow ? "applied" : "unverified", plan, warnings };
    }

    /// <summary>bridge method <c>properties.assign</c>: AssignPropertyToTypeS for object types.</summary>
    public static object Assign(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var resolver = new FieldResolver(s);
        var field = resolver.Resolve(FieldKind.Property, p.GetString("property", 256));
        if (field.Ids.Count > 1)
        {
            throw BridgeException.InvalidArgument("Several properties share this name; pass the property GUID instead.",
                new { ids = field.Ids.Select(g => g.ToString("D")).ToArray() });
        }

        var id = field.Ids[0];
        var pm = s.PropertyManager;
        if (!pm.GetBool(RengaApi.IPropertyManager.IsPropertyRegisteredS, GuidArg.Braced(id)))
        {
            throw BridgeException.NotFound($"Property {id:D} is not registered in the project.");
        }

        var types = p.GetStringArray("types", 100).Select(Catalog.ResolveEntityType).Distinct().ToList();
        if (types.Count == 0)
        {
            throw BridgeException.InvalidArgument("'types' must contain at least one object type.");
        }

        var items = types.Select(t => new
        {
            type = Catalog.TypeName(t),
            type_id = t.ToString("D"),
            already_assigned = pm.GetBool(RengaApi.IPropertyManager.IsPropertyAssignedToTypeS, GuidArg.Braced(id), GuidArg.Braced(t)),
        }).ToList();
        var toAssign = items.Where(i => !i.already_assigned).ToList();
        if (dryRun || toAssign.Count == 0)
        {
            return new { dry_run = dryRun, status = toAssign.Count == 0 ? "nothing_to_do" : "valid", property_id = id.ToString("D"), items };
        }

        OperationRunner.Run(s, () =>
        {
            foreach (var i in toAssign)
            {
                pm.Call(RengaApi.IPropertyManager.AssignPropertyToTypeS, GuidArg.Braced(id), GuidArg.Braced(Guid.Parse(i.type_id)));
            }
        });

        var verified = types.Select(t => new
        {
            type = Catalog.TypeName(t),
            assigned = pm.GetBool(RengaApi.IPropertyManager.IsPropertyAssignedToTypeS, GuidArg.Braced(id), GuidArg.Braced(t)),
        }).ToList();
        return new { dry_run = false, status = verified.All(v => v.assigned) ? "applied" : "partial", property_id = id.ToString("D"), items = verified };
    }
}
