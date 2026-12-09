using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;

namespace RengaMcp.Bridge.Services;

/// <summary>Parameters (IParameterContainer / IParameter / IParameterDefinition).</summary>
public static class ParameterService
{
    public static IReadOnlyList<ParameterValueDto> ReadAll(ElementReader e)
    {
        var container = e.ComObject.GetObject(RengaApi.IModelObject.GetParameters);
        return container is null ? Array.Empty<ParameterValueDto>() : ReadContainer(container, null);
    }

    public static List<ParameterValueDto> ReadContainer(IComObject container, RengaSession? s)
    {
        var result = new List<ParameterValueDto>();
        var ids = container.GetRequiredObject(RengaApi.IParameterContainer.GetIds);
        var count = ids.GetInt(RengaApi.IGuidCollection.Count);
        for (var i = 0; i < count; i++)
        {
            s?.Check();
            var idS = ids.GetString(RengaApi.IGuidCollection.GetS, i);
            if (!Guid.TryParse(idS, out var g))
            {
                continue;
            }

            var p = container.GetObject(RengaApi.IParameterContainer.GetS, GuidArg.Braced(g));
            if (p is not null)
            {
                result.Add(ParameterReader.Read(p));
            }
        }

        return result;
    }

    /// <summary>bridge method <c>elements.parameters</c>.</summary>
    public static object Get(RequestContext ctx)
    {
        var s = ctx.Renga;
        var ids = ctx.Params.GetIntArray("element_ids", ctx.Options.MaxIdsPerRequest, required: true);
        var onlyWithValue = ctx.Params.GetBool("only_with_value", false);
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
            var container = obj.GetObject(RengaApi.IModelObject.GetParameters);
            var values = container is null ? new List<ParameterValueDto>() : ReadContainer(container, s);
            if (onlyWithValue)
            {
                values = values.Where(v => v.HasValue).ToList();
            }

            items.Add(new { element = e.Brief(withLevelName: false), parameters = values });
        }

        return new
        {
            items,
            notes = new[]
            {
                "Parameters are the built-in, type-specific settings of Renga objects (IParameter). Their values are raw API values: only ParameterType 'Length' is documented (millimetres).",
            },
        };
    }

    /// <summary>bridge method <c>parameters.set</c> (batch).</summary>
    public static object Set(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var mode = p.GetOptionalString("mode", 16) ?? "atomic";
        var items = p.GetObjectArray("items", ctx.Options.MaxBatchItems);
        var plan = new List<PlannedChange>(items.Count);
        var seen = new HashSet<(int, Guid)>();
        for (var index = 0; index < items.Count; index++)
        {
            s.Check();
            var item = items[index];
            int? elementId = null;
            string? key = null;
            try
            {
                elementId = item.GetInt("element_id", null, 1);
                key = item.GetString("parameter", 256);
                if (!item.Has("value"))
                {
                    throw BridgeException.InvalidArgument("'value' is required.");
                }

                var paramId = Catalog.ResolveParameter(key);
                var obj = s.GetObjectOrThrow(elementId.Value);
                var container = obj.GetObject(RengaApi.IModelObject.GetParameters)
                    ?? throw BridgeException.NotSupported("This object has no parameters.");
                if (!container.GetBool(RengaApi.IParameterContainer.ContainsS, GuidArg.Braced(paramId)))
                {
                    throw BridgeException.NotFound($"The object has no parameter '{key}'.", new { element_id = elementId, parameter = key });
                }

                if (!seen.Add((elementId.Value, paramId)))
                {
                    throw BridgeException.InvalidArgument("The same parameter of the same element appears twice in the batch.");
                }

                var handle = container.GetRequiredObject(RengaApi.IParameterContainer.GetS, GuidArg.Braced(paramId));
                var before = ParameterReader.Read(handle);
                if (!before.Writable)
                {
                    throw new BridgeException(ErrorCodes.ReadOnly, $"Parameter '{before.DisplayName}' is read-only (IParameter.IsReadOnly).");
                }

                var valueType = (ParameterValueType)handle.GetInt(RengaApi.IParameter.ValueType);
                var converted = PropertyValueConverter.ForParameter(valueType, item.Element("value")!.Value);
                plan.Add(new PlannedChange
                {
                    Index = index,
                    ElementId = elementId,
                    Target = $"parameter:{before.SdkName ?? before.Name} ({paramId:D})",
                    Before = new { has_value = before.HasValue, value = before.Value, unit = before.Unit, unit_confirmed = before.UnitConfirmed },
                    Value = converted,
                    Handle = handle,
                });
            }
            catch (BridgeException ex) when (ex.Code is not (ErrorCodes.RengaDisconnected or ErrorCodes.NoProject or ErrorCodes.RengaBusy))
            {
                plan.Add(PlannedChange.Rejected(index, elementId, key is null ? null : "parameter:" + key, ex));
            }
        }

        return BatchWriter.Execute(s, plan, dryRun, mode, change =>
        {
            var after = ParameterReader.Read(change.Handle!);
            return new { has_value = after.HasValue, value = after.Value, unit = after.Unit };
        });
    }
}
