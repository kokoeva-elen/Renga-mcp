using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;
using RengaMcp.Bridge.Protocol;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Engineering systems: ports of equipment and fixtures (IEntityWithPorts / IPort) and system connections through
/// IProject.EngineeringObjectConnector (Renga API 2.47+, official how-to "How to use EngineeringObjectConnector").
/// The workflow and the checks follow the open-source rnpmcp project, which verified pipe connections on Renga
/// 9.3: an API call that returns without an exception does not prove a route exists, so the bridge compares the
/// model before and after the call and checks that both endpoint ports are now connected.
/// </summary>
public static class MepService
{
    public static readonly IReadOnlyDictionary<string, string> Disciplines = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["DomesticColdWater"] = "pipe", ["DomesticHotWater"] = "pipe", ["DomesticSewerage"] = "pipe", ["DomesticGasSupply"] = "pipe",
        ["WaterFireExtinguishing"] = "pipe", ["WaterHeating"] = "pipe", ["GasFireExtinguishing"] = "pipe", ["StormDrain"] = "pipe",
        ["IndustrialColdWater"] = "pipe", ["IndustrialHotWater"] = "pipe", ["IndustrialSewerage"] = "pipe", ["OtherPipeSystem"] = "pipe",
        ["Ventilation"] = "duct", ["Exhaust"] = "duct", ["Pressurization"] = "duct", ["SmokeExhaust"] = "duct", ["Vacuum"] = "duct",
        ["OtherDuctSystem"] = "duct",
        ["LightingCircuit"] = "electrical", ["PowerCircuit"] = "electrical", ["OtherElectricalSystem"] = "electrical",
    };

    /// <summary>bridge method <c>mep.ports</c>: ports of one object.</summary>
    public static object Ports(RequestContext ctx)
    {
        var e = ElementService.ResolveOne(ctx.Renga, ctx.Params);
        var ports = ReadPorts(e.ComObject);
        return new
        {
            element = e.Brief(),
            ports,
            note = ports is null
                ? "The object has no engineering ports (IEntityWithPorts)."
                : "Port indexes are zero-based. A route endpoint uses port -1 in renga_connect_mep_system.",
        };
    }

    public static List<object>? ReadPorts(IComObject obj)
    {
        var ports = obj.QueryInterfaceByName(RengaApi.IEntityWithPorts.InterfaceName);
        if (ports is null)
        {
            return null;
        }

        var result = new List<object>();
        var count = ports.GetInt(RengaApi.IEntityWithPorts.Count);
        for (var i = 0; i < count; i++)
        {
            var port = ports.GetRequiredObject(RengaApi.IEntityWithPorts.GetByIndex, i);
            var connected = port.GetBool(RengaApi.IPort.HasConnectionWithRoute);
            result.Add(new
            {
                index = i,
                name = port.GetString(RengaApi.IPort.Name),
                flow_direction = EnumName<FlowDirectionType>(port.GetInt(RengaApi.IPort.FlowDirection)),
                role = EnumName<PortRole>(port.GetInt(RengaApi.IPort.PortRole)),
                system_categories = Categories(port),
                connected,
                connected_route_id = connected ? port.GetInt(RengaApi.IPort.ConnectedRouteId) : (int?)null,
                origin = Origin(port),
                connection = ConnectionParams(port),
            });
        }

        return result;
    }

    private static string[] Categories(IComObject port) =>
        port.GetIntArray(RengaApi.IPort.AvailableSystemCategories).Select(c => EnumName<SystemCategory>(c)).ToArray();

    private static object? Origin(IComObject port)
    {
        try
        {
            var p = port.GetRecord<Placement3D>(RengaApi.IPort.GlobalPlacement);
            return new
            {
                x = p.Origin.X,
                y = p.Origin.Y,
                z = p.Origin.Z,
                direction = new { x = p.ZAxis.X, y = p.ZAxis.Y, z = p.ZAxis.Z },
                note = "IPort.GlobalPlacement (vtable record call); not yet verified on a live Renga.",
            };
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.ApiMismatch or ErrorCodes.NotSupported)
        {
            return null;
        }
    }

    private static object? ConnectionParams(IComObject port)
    {
        var raw = port.GetObject(RengaApi.IPort.PortConnectionParams);
        if (raw?.ViewAs(RengaApi.IPortPipeParams.InterfaceName) is { } pipe)
        {
            return new { kind = "pipe", nominal_diameter_mm = pipe.GetDouble(RengaApi.IPortPipeParams.NominalDiameter) };
        }

        if (raw?.ViewAs(RengaApi.IPortDuctParams.InterfaceName) is { } duct)
        {
            return new
            {
                kind = "duct",
                profile = duct.GetInt(RengaApi.IPortDuctParams.DuctProfile),
                nominal_diameter_mm = duct.GetDouble(RengaApi.IPortDuctParams.NominalDiameter),
                nominal_width_mm = duct.GetDouble(RengaApi.IPortDuctParams.NominalWidth),
                nominal_height_mm = duct.GetDouble(RengaApi.IPortDuctParams.NominalHeight),
            };
        }

        return null;
    }

    private sealed record Endpoint(int Id, int Port, ElementReader Element, bool IsRoute);

    /// <summary>
    /// bridge method <c>mep.connect</c>: one system connection between two ports. dry_run validates the request;
    /// preview executes it in Renga, inspects what was generated and rolls back; otherwise it is applied as one
    /// undoable operation and verified.
    /// </summary>
    public static object Connect(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var dryRun = p.GetBool("dry_run", true);
        var preview = p.GetBool("preview", false);
        var categoryName = p.GetString("system_category", 64);
        if (!Disciplines.TryGetValue(categoryName, out var discipline))
        {
            throw BridgeException.InvalidArgument($"Unknown system_category '{categoryName}'.", new { allowed = Disciplines.Keys.Order(StringComparer.Ordinal) });
        }

        var category = (int)Enum.Parse<SystemCategory>("SystemCategory_" + categoryName);
        var source = ReadEndpoint(s, p, "source", category);
        var target = ReadEndpoint(s, p, "target", category);
        if (source.IsRoute && target.IsRoute)
        {
            throw BridgeException.NotSupported("Renga does not create route-to-route connections.");
        }

        if (source.Id == target.Id && source.Port == target.Port)
        {
            throw BridgeException.InvalidArgument("A port cannot be connected to itself.");
        }

        var settings = ReadSettings(p, discipline);
        var plan = new
        {
            discipline,
            system_category = categoryName,
            source = new { element = source.Element.Brief(), port = source.Port },
            target = new { element = target.Element.Brief(), port = target.Port },
            settings = settings.Describe(),
        };
        var warnings = new List<string>
        {
            "A route generated by Renga is not an engineering design: check slopes, clashes, penetrations and service access.",
        };
        if (dryRun && !preview)
        {
            return new { dry_run = true, status = "valid", plan, warnings };
        }

        object? outcome = null;
        void Change()
        {
            var before = s.Model.GetRequiredObject(RengaApi.IModel.GetObjects).GetIntArray(RengaApi.IModelObjectCollection.GetIds).ToHashSet();
            var connector = s.Project.GetRequiredObject(RengaApi.IProject.EngineeringObjectConnector);
            var parameters = settings.Create(connector);
            var call = discipline switch
            {
                "pipe" => RengaApi.IEngineeringObjectConnector.CreatePipeSystemConnection,
                "duct" => RengaApi.IEngineeringObjectConnector.CreateDuctSystemConnection,
                _ => RengaApi.IEngineeringObjectConnector.CreateElectricalSystemConnection,
            };
            connector.Invoke(call, parameters, source.Id, source.Port, target.Id, target.Port, category);

            var objects = s.Model.GetRequiredObject(RengaApi.IModel.GetObjects);
            var createdIds = objects.GetIntArray(RengaApi.IModelObjectCollection.GetIds).Where(id => !before.Contains(id)).ToList();
            if (createdIds.Count == 0)
            {
                throw new BridgeException(ErrorCodes.OperationFailed, "Renga created no route, segment or fitting. Check ports, system category, styles and heights.",
                    new { plan, last_error = s.LastError() });
            }

            var created = createdIds.Select(id => new ElementReader(s, id, objects.GetRequiredObject(RengaApi.IModelObjectCollection.GetById, id)).Brief(withLevelName: false)).ToList();
            var portsAfter = new[] { source, target }.Where(x => !x.IsRoute).Select(x => new
            {
                element_id = x.Id,
                port = x.Port,
                connected = PortConnected(objects.GetRequiredObject(RengaApi.IModelObjectCollection.GetById, x.Id), x.Port),
            }).ToList();
            if (portsAfter.Any(x => !x.connected))
            {
                throw new BridgeException(ErrorCodes.OperationFailed, "Renga generated objects, but an endpoint port is not connected; the operation was rolled back.",
                    new { plan, created, ports = portsAfter, last_error = s.LastError() });
            }

            outcome = new
            {
                created_count = created.Count,
                created_types = created.GroupBy(c => c.TypeName).Select(g => new { type = g.Key, count = g.Count() }).ToList(),
                created,
                ports = portsAfter,
            };
        }

        if (preview)
        {
            OperationRunner.RunPreview(s, Change);
            return new { dry_run = true, status = "preview_succeeded", note = "Renga executed the connection; the result was inspected and rolled back, the model is unchanged.", plan, result = outcome, warnings };
        }

        OperationRunner.Run(s, Change);
        return new { dry_run = false, status = "applied", plan, result = outcome, warnings };
    }

    private static Endpoint ReadEndpoint(RengaSession s, Params p, string name, int category)
    {
        var o = p.GetObject(name) ?? throw BridgeException.InvalidArgument($"'{name}' with element_id and port is required.");
        var id = o.GetInt("element_id", null, 1);
        var port = o.GetInt("port", null, -1, 1000);
        var e = new ElementReader(s, id, s.GetObjectOrThrow(id));
        var isRoute = e.TypeGuid == RengaSdkConstants.EntityTypes["Route"];
        if (isRoute)
        {
            return new Endpoint(id, -1, e, true);
        }

        if (port < 0)
        {
            throw BridgeException.InvalidArgument($"'{name}.port' must be a zero-based port index (-1 only for a route).");
        }

        var ports = e.ComObject.QueryInterfaceByName(RengaApi.IEntityWithPorts.InterfaceName)
            ?? throw BridgeException.InvalidArgument($"{e.Name} ({e.TypeName}) has no engineering ports.", new { element = e.Brief() });
        var count = ports.GetInt(RengaApi.IEntityWithPorts.Count);
        if (port >= count)
        {
            throw BridgeException.InvalidArgument($"{e.Name} has ports 0..{count - 1}; port {port} does not exist.", new { element = e.Brief() });
        }

        var ip = ports.GetRequiredObject(RengaApi.IEntityWithPorts.GetByIndex, port);
        if (ip.GetBool(RengaApi.IPort.HasConnectionWithRoute))
        {
            throw BridgeException.InvalidArgument($"Port {port} of {e.Name} is already connected to a route.", new { element = e.Brief(), port });
        }

        var available = ip.GetIntArray(RengaApi.IPort.AvailableSystemCategories);
        if (!available.Contains(category))
        {
            throw BridgeException.InvalidArgument($"Port {port} of {e.Name} does not accept this system category.",
                new { element = e.Brief(), port, available = available.Select(c => EnumName<SystemCategory>(c)) });
        }

        return new Endpoint(id, port, e, false);
    }

    private static bool PortConnected(IComObject obj, int port) =>
        obj.QueryInterfaceByName(RengaApi.IEntityWithPorts.InterfaceName)?.GetRequiredObject(RengaApi.IEntityWithPorts.GetByIndex, port).GetBool(RengaApi.IPort.HasConnectionWithRoute) == true;

    private sealed record Settings(
        string Discipline,
        double? HeightMain,
        double? HeightBranch,
        double? OffsetMain,
        double? OffsetBranch,
        bool? ConsiderMain,
        bool? ConsiderBranch,
        IReadOnlyList<int> StylesMain,
        IReadOnlyList<int> StylesBranch,
        int InsulationMain,
        int InsulationBranch,
        IReadOnlyList<int> FittingStyles)
    {
        public object Describe() => new
        {
            height_main_mm = HeightMain,
            height_branch_mm = HeightBranch,
            offset_main_mm = OffsetMain,
            offset_branch_mm = OffsetBranch,
            consider_enclosing_structures_main = ConsiderMain,
            consider_enclosing_structures_branch = ConsiderBranch,
            styles_main = StylesMain,
            styles_branch = StylesBranch,
            insulation_main = InsulationMain,
            insulation_branch = InsulationBranch,
            fitting_styles = FittingStyles,
        };

        public IComObject Create(IComObject connector)
        {
            if (Discipline == "electrical")
            {
                var e = connector.GetRequiredObject(RengaApi.IEngineeringObjectConnector.CreateElectricalSystemConnectionParameters);
                if (HeightMain is double h) e.Put(RengaApi.IElectricalSystemConnectionParameters.Put_Height, h);
                if (OffsetMain is double o) e.Put(RengaApi.IElectricalSystemConnectionParameters.Put_offset, o);
                if (ConsiderMain is bool c) e.Put(RengaApi.IElectricalSystemConnectionParameters.Put_ConsiderEnclosingStructures, c);
                foreach (var id in StylesMain) e.Call(RengaApi.IElectricalSystemConnectionParameters.AddElectricalCircuitLineStyle, id);
                return e;
            }

            if (Discipline == "pipe")
            {
                var q = connector.GetRequiredObject(RengaApi.IEngineeringObjectConnector.CreatePipeSystemConnectionParameters);
                if (HeightMain is double hm) q.Put(RengaApi.IPipeSystemConnectionParameters.Put_HeightMagistral, hm);
                if (HeightBranch is double hb) q.Put(RengaApi.IPipeSystemConnectionParameters.Put_HeightBranch, hb);
                if (OffsetMain is double om) q.Put(RengaApi.IPipeSystemConnectionParameters.Put_OffsetMagistral, om);
                if (OffsetBranch is double ob) q.Put(RengaApi.IPipeSystemConnectionParameters.Put_OffsetBranch, ob);
                if (ConsiderMain is bool cm) q.Put(RengaApi.IPipeSystemConnectionParameters.Put_ConsiderEnclosingStructuresMagistral, cm);
                if (ConsiderBranch is bool cb) q.Put(RengaApi.IPipeSystemConnectionParameters.Put_ConsiderEnclosingStructuresBranch, cb);
                foreach (var id in StylesMain) q.Call(RengaApi.IPipeSystemConnectionParameters.AddPipeStyleMagistral, id, InsulationMain);
                foreach (var id in StylesBranch) q.Call(RengaApi.IPipeSystemConnectionParameters.AddPipeStyleBranch, id, InsulationBranch);
                foreach (var id in FittingStyles) q.Call(RengaApi.IPipeSystemConnectionParameters.AddPipeFittingStyle, id);
                return q;
            }

            var d = connector.GetRequiredObject(RengaApi.IEngineeringObjectConnector.CreateDuctSystemConnectionParameters);
            if (HeightMain is double dhm) d.Put(RengaApi.IDuctSystemConnectionParameters.Put_HeightMagistral, dhm);
            if (HeightBranch is double dhb) d.Put(RengaApi.IDuctSystemConnectionParameters.Put_HeightBranch, dhb);
            if (OffsetMain is double dom) d.Put(RengaApi.IDuctSystemConnectionParameters.Put_OffsetMagistral, dom);
            if (OffsetBranch is double dob) d.Put(RengaApi.IDuctSystemConnectionParameters.Put_OffsetBranch, dob);
            if (ConsiderMain is bool dcm) d.Put(RengaApi.IDuctSystemConnectionParameters.Put_ConsiderEnclosingStructuresMagistral, dcm);
            if (ConsiderBranch is bool dcb) d.Put(RengaApi.IDuctSystemConnectionParameters.Put_ConsiderEnclosingStructuresBranch, dcb);
            foreach (var id in StylesMain) d.Call(RengaApi.IDuctSystemConnectionParameters.AddDuctStyleMagistral, id, InsulationMain);
            foreach (var id in StylesBranch) d.Call(RengaApi.IDuctSystemConnectionParameters.AddDuctStyleBranch, id, InsulationBranch);
            foreach (var id in FittingStyles) d.Call(RengaApi.IDuctSystemConnectionParameters.AddDuctFittingStyle, id);
            return d;
        }
    }

    private static Settings ReadSettings(Params p, string discipline)
    {
        double? D(string n) => p.Has(n) ? p.GetDouble(n, null, 0, 100_000) : null;
        bool? B(string n) => p.Has(n) ? p.GetBool(n, false) : null;
        var settings = new Settings(
            discipline,
            D("height_main_mm"),
            D("height_branch_mm"),
            D("offset_main_mm"),
            D("offset_branch_mm"),
            B("consider_enclosing_structures_main"),
            B("consider_enclosing_structures_branch"),
            p.GetIntArray("styles_main", 20),
            p.GetIntArray("styles_branch", 20),
            p.GetOptionalInt("insulation_main", 0) ?? 0,
            p.GetOptionalInt("insulation_branch", 0) ?? 0,
            p.GetIntArray("fitting_styles", 20));
        if (discipline == "electrical" && (settings.StylesBranch.Count > 0 || settings.FittingStyles.Count > 0 || settings.HeightBranch is not null || settings.OffsetBranch is not null))
        {
            throw BridgeException.InvalidArgument("Electrical connections take height_main_mm, offset_main_mm, consider_enclosing_structures_main and styles_main (circuit line styles) only.");
        }

        return settings;
    }

    private static string EnumName<T>(int value)
        where T : struct, Enum
    {
        var name = Enum.GetName(typeof(T), value);
        if (name is null)
        {
            return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var cut = name.IndexOf('_', StringComparison.Ordinal);
        return cut >= 0 ? name[(cut + 1)..] : name;
    }
}
