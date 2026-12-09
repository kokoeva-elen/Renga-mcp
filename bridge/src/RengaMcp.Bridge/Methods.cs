using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Services;

namespace RengaMcp.Bridge;

/// <summary>The complete, fixed list of bridge methods.</summary>
public static class Methods
{
    public static MethodRegistry CreateRegistry() => new MethodRegistry()
        // connection / application / project
        .Read("system.ping", _ => new { pong = true, bridge_version = ProjectService.BridgeVersion, platform = Environment.OSVersion.Platform.ToString() })
        .Read("connection.status", ProjectService.Status)
        .Read("application.info", ProjectService.ApplicationInfo)
        .Read("project.info", ProjectService.ProjectInfo)
        .Read("project.properties", PropertyService.ProjectProperties)
        // model and elements
        .Read("model.summary", ElementService.Summary)
        .Read("model.statistics", ElementService.Statistics)
        .Read("model.snapshot", ElementService.Snapshot)
        .Read("selection.get", ElementService.Selection)
        .Read("elements.list", ElementService.List)
        .Read("elements.get", ElementService.Get)
        .Read("elements.search", ElementService.Search)
        .Read("elements.properties", PropertyService.Get)
        .Read("elements.parameters", ParameterService.Get)
        .Read("elements.quantities", ElementService.Quantities)
        .Read("elements.materials", MaterialService.Get)
        .Read("elements.geometry", ctx =>
        {
            var e = ElementService.ResolveOne(ctx.Renga, ctx.Params);
            var geometry = ElementService.GeometryOf(
                ctx.Renga,
                e,
                ctx.Params.GetBool("with_bounding_box", false),
                ctx.Params.GetInt("max_vertices", ShapeReader.DefaultMaxVertices, 100, 1_000_000));
            return new { element = e.Brief(), geometry, units = ElementService.UnitsLegend };
        })
        .Read("elements.interfaces", ElementService.Interfaces)
        .Read("mep.ports", MepService.Ports)
        // building structure
        .Read("levels.list", StructureService.Levels)
        .Read("rooms.list", StructureService.Rooms)
        .Read("types.categories", StructureService.Categories)
        .Read("styles.list", StructureService.Styles)
        .Read("styles.parameters", StyleService.Parameters)
        .Read("materials.list", MaterialService.List)
        // export through Renga's own exporter (does not change the model)
        .Read("project.export_ifc", ExportService.ExportIfc)
        // model changes (all support dry_run; executed inside IOperation)
        .Write("properties.set", PropertyService.Set)
        .Write("properties.register", PropertyService.Register)
        .Write("properties.assign", PropertyService.Assign)
        .Write("parameters.set", ParameterService.Set)
        .Write("elements.create", EditService.Create)
        .Write("elements.move", PlacementWriter.Move)
        .Write("roof.set_slopes", RoofService.SetSlopes)
        .Write("styles.assign", StyleService.Assign)
        .Write("styles.create", StyleService.Create)
        .Write("styles.set_parameters", StyleService.SetParameters)
        .Write("mep.connect", MepService.Connect)
        .Write("elements.delete", EditService.Delete)
        .Write("project.save", ProjectService.Save);
}
