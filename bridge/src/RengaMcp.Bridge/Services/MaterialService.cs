using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;

namespace RengaMcp.Bridge.Services;

/// <summary>Materials: IObjectWithMaterial, IObjectWithLayeredMaterial, IMaterialManager, ILayeredMaterialManager.</summary>
public static class MaterialService
{
    private static readonly string[] LayerQuantities = { "NetVolume", "NetArea", "NominalThickness", "NetMass" };

    public static MaterialDto? Material(RengaSession s, int materialId)
    {
        if (materialId <= 0)
        {
            return null;
        }

        var manager = s.Project.GetRequiredObject(RengaApi.IProject.MaterialManager);
        var m = manager.GetObject(RengaApi.IMaterialManager.GetMaterial, materialId);
        return m is null ? null : FromMaterial(m);
    }

    public static MaterialDto FromMaterial(IComObject m) =>
        new(m.GetInt(RengaApi.IMaterial.Id), m.GetString(RengaApi.IMaterial.Name), TryDouble(m, RengaApi.IMaterial.Density), null);

    public static LayeredMaterialDto? LayeredMaterial(RengaSession s, int layeredId, IComObject? elementLayers = null)
    {
        if (layeredId <= 0)
        {
            return null;
        }

        var manager = s.Project.GetRequiredObject(RengaApi.IProject.LayeredMaterialManager);
        var lm = manager.GetObject(RengaApi.ILayeredMaterialManager.GetLayeredMaterial, layeredId);
        if (lm is null)
        {
            return null;
        }

        var layers = new List<MaterialLayerDto>();
        var collection = lm.GetObject(RengaApi.ILayeredMaterial.Layers);
        var count = collection?.GetInt(RengaApi.IMaterialLayerCollection.Count) ?? 0;
        var elementLayerCount = elementLayers?.GetInt(RengaApi.ILayerCollection.Count) ?? 0;
        for (var i = 0; i < count; i++)
        {
            s.Check();
            var layer = collection!.GetObject(RengaApi.IMaterialLayerCollection.Get, i);
            if (layer is null)
            {
                continue;
            }

            var mat = layer.GetObject(RengaApi.IMaterialLayer.Material);
            List<QuantityValueDto>? quantities = null;
            if (elementLayers is not null && i < elementLayerCount)
            {
                // Quantities of this layer on the specific element (ILayer.GetQuantities).
                var el = elementLayers.GetObject(RengaApi.ILayerCollection.Get, i);
                var qc = el?.GetObject(RengaApi.ILayer.GetQuantities);
                if (qc is not null)
                {
                    quantities = LayerQuantities.Select(n => QuantityReader.Read(qc, RengaSdkConstants.Quantities[n])).Where(q => q is not null).Select(q => q!).ToList();
                }
            }

            layers.Add(new MaterialLayerDto(i, layer.GetInt(RengaApi.IMaterialLayer.Id), TryDouble(layer, RengaApi.IMaterialLayer.Thickness),
                mat is null ? null : FromMaterial(mat), quantities));
        }

        return new LayeredMaterialDto(lm.GetInt(RengaApi.ILayeredMaterial.Id), lm.GetString(RengaApi.ILayeredMaterial.Name),
            lm.GetInt(RengaApi.ILayeredMaterial.BaseLayerIndex), layers);
    }

    /// <summary>Detailed material information of one element.</summary>
    public static object ForElement(RengaSession s, ElementReader e)
    {
        var single = e.ComObject.QueryInterfaceByName(RengaApi.IObjectWithMaterial.InterfaceName);
        var layered = e.ComObject.QueryInterfaceByName(RengaApi.IObjectWithLayeredMaterial.InterfaceName);
        MaterialDto? material = null;
        var hasMaterial = false;
        if (single is not null)
        {
            hasMaterial = single.GetBool(RengaApi.IObjectWithMaterial.HasMaterial);
            if (hasMaterial)
            {
                material = Material(s, single.GetInt(RengaApi.IObjectWithMaterial.MaterialId));
            }
        }

        LayeredMaterialDto? layeredMaterial = null;
        var hasLayered = false;
        if (layered is not null)
        {
            hasLayered = layered.GetBool(RengaApi.IObjectWithLayeredMaterial.HasLayeredMaterial);
            if (hasLayered)
            {
                var layers = layered.GetObject(RengaApi.IObjectWithLayeredMaterial.GetLayers);
                layeredMaterial = LayeredMaterial(s, layered.GetInt(RengaApi.IObjectWithLayeredMaterial.LayeredMaterialId), layers);
            }
        }

        return new
        {
            supports_material = single is not null,
            has_material = hasMaterial,
            material,
            supports_layered_material = layered is not null,
            has_layered_material = hasLayered,
            layered_material = layeredMaterial,
            units_note = "density_raw and thickness_raw are raw API values (units are not stated in the API reference); layer quantities are in m3 / m2 / mm / kg.",
        };
    }

    /// <summary>Cheap material summary for snapshots and audits.</summary>
    public static object SummaryForElement(RengaSession s, ElementReader e)
    {
        var single = e.ComObject.QueryInterfaceByName(RengaApi.IObjectWithMaterial.InterfaceName);
        var layered = e.ComObject.QueryInterfaceByName(RengaApi.IObjectWithLayeredMaterial.InterfaceName);
        int? materialId = null;
        string? materialName = null;
        var hasMaterial = single is not null && single.GetBool(RengaApi.IObjectWithMaterial.HasMaterial);
        if (hasMaterial)
        {
            materialId = single!.GetInt(RengaApi.IObjectWithMaterial.MaterialId);
            materialName = Material(s, materialId.Value)?.Name;
        }

        int? layeredId = null;
        string? layeredName = null;
        var hasLayered = layered is not null && layered.GetBool(RengaApi.IObjectWithLayeredMaterial.HasLayeredMaterial);
        if (hasLayered)
        {
            layeredId = layered!.GetInt(RengaApi.IObjectWithLayeredMaterial.LayeredMaterialId);
            var manager = s.Project.GetRequiredObject(RengaApi.IProject.LayeredMaterialManager);
            layeredName = manager.GetObject(RengaApi.ILayeredMaterialManager.GetLayeredMaterial, layeredId.Value)?.GetString(RengaApi.ILayeredMaterial.Name);
        }

        return new
        {
            supports_material = single is not null,
            has_material = hasMaterial,
            material_id = materialId,
            material_name = materialName,
            supports_layered_material = layered is not null,
            has_layered_material = hasLayered,
            layered_material_id = layeredId,
            layered_material_name = layeredName,
        };
    }

    /// <summary>bridge method <c>elements.materials</c>.</summary>
    public static object Get(RequestContext ctx)
    {
        var s = ctx.Renga;
        var ids = ctx.Params.GetIntArray("element_ids", ctx.Options.MaxIdsPerRequest, required: true);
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
            items.Add(new { element = e.Brief(withLevelName: false), materials = ForElement(s, e) });
        }

        return new { items };
    }

    /// <summary>bridge method <c>materials.list</c>: project materials and layered materials.</summary>
    public static object List(RequestContext ctx)
    {
        var s = ctx.Renga;
        var includeLayers = ctx.Params.GetBool("include_layers", true);
        var limit = ctx.Params.GetInt("limit", 500, 1, ctx.Options.MaxPageSize);
        var project = s.Project;
        var materials = new List<MaterialDto>();
        var materialEntities = project.GetRequiredObject(RengaApi.IProject.Materials);
        var materialIds = materialEntities.GetIntArray(RengaApi.IEntityCollection.GetIds);
        foreach (var id in materialIds.Take(limit))
        {
            s.Check();
            var entity = materialEntities.GetObject(RengaApi.IEntityCollection.GetById, id);
            if (entity is null)
            {
                continue;
            }

            var dto = Material(s, id);
            materials.Add(new MaterialDto(id, entity.GetString(RengaApi.IEntity.Name), dto?.DensityRaw, entity.GetGuidString(RengaApi.IEntity.UniqueIdS)));
        }

        var layered = new List<object>();
        var layeredEntities = project.GetRequiredObject(RengaApi.IProject.LayeredMaterials);
        var layeredIds = layeredEntities.GetIntArray(RengaApi.IEntityCollection.GetIds);
        foreach (var id in layeredIds.Take(limit))
        {
            s.Check();
            var entity = layeredEntities.GetObject(RengaApi.IEntityCollection.GetById, id);
            if (entity is null)
            {
                continue;
            }

            layered.Add(new
            {
                id,
                name = entity.GetString(RengaApi.IEntity.Name),
                unique_id = entity.GetGuidString(RengaApi.IEntity.UniqueIdS),
                details = includeLayers ? LayeredMaterial(s, id) : null,
            });
        }

        return new
        {
            material_count = materialIds.Length,
            layered_material_count = layeredIds.Length,
            truncated = materialIds.Length > limit || layeredIds.Length > limit,
            materials,
            layered_materials = layered,
            units_note = "density_raw and thickness_raw are raw API values; the API reference does not state their units.",
        };
    }

    private static double? TryDouble(IComObject o, ComMember m)
    {
        try
        {
            return o.GetDouble(m);
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.NotSupported or ErrorCodes.TypeMismatch)
        {
            return null;
        }
    }
}
