using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Services;
using RengaMcp.Bridge.Tests.Fakes;

namespace RengaMcp.Bridge.Tests;

/// <summary>Ports, engineering connections (IEngineeringObjectConnector) and roof slopes.</summary>
public sealed class MepAndRoofTests : ServiceTestBase
{
    private void AddFixtures()
    {
        Model.Add(new FakeElement
        {
            Id = 70,
            Type = "PlumbingFixture",
            Name = "Раковина",
            LevelId = 1,
            Ports = new() { new FakePort { Name = "ХВС", Origin = new Point(1000, 2000, 600).P }, new FakePort { Name = "Канализация", Categories = new[] { SystemCategory.SystemCategory_DomesticSewerage }, Flow = FlowDirectionType.FlowDirectionType_Outlet } },
        });
        Model.Add(new FakeElement
        {
            Id = 71,
            Type = "MechanicalEquipment",
            Name = "Водонагреватель",
            LevelId = 1,
            Ports = new() { new FakePort { Name = "Выход ХВС", Flow = FlowDirectionType.FlowDirectionType_Outlet } },
        });
    }

    private readonly record struct Point(double X, double Y, double Z)
    {
        public Com.Point3D P => new(X, Y, Z);
    }

    private const string Connect = "{\"system_category\":\"DomesticColdWater\",\"source\":{\"element_id\":71,\"port\":0},\"target\":{\"element_id\":70,\"port\":0},\"height_main_mm\":2700,\"styles_main\":[5],\"insulation_main\":0";

    [Fact]
    public void Ports_are_listed_with_categories_flow_connection_and_position()
    {
        AddFixtures();
        var r = Run(MepService.Ports, "{\"element_id\":70}");
        var ports = r.GetProperty("ports");
        Assert.Equal(2, ports.GetArrayLength());
        Assert.Equal("ХВС", ports[0].GetProperty("name").GetString());
        Assert.Equal("DomesticColdWater", ports[0].GetProperty("system_categories")[0].GetString());
        Assert.Equal("Outlet", ports[1].GetProperty("flow_direction").GetString());
        Assert.False(ports[0].GetProperty("connected").GetBoolean());
        Assert.Equal(600.0, ports[0].GetProperty("origin").GetProperty("z").GetDouble());
        Assert.Equal(20.0, ports[0].GetProperty("connection").GetProperty("nominal_diameter_mm").GetDouble());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, Run(MepService.Ports, "{\"element_id\":10}").GetProperty("ports").ValueKind);
    }

    [Fact]
    public void Dry_run_checks_ports_and_categories_without_calling_the_connector()
    {
        AddFixtures();
        var r = Run(MepService.Connect, Connect + "}");
        Assert.Equal("valid", r.GetProperty("status").GetString());
        Assert.Equal(0, Model.ConnectorCalls.Count);

        // The sewerage port does not accept cold water.
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(MepService.Connect,
            "{\"system_category\":\"DomesticColdWater\",\"source\":{\"element_id\":71,\"port\":0},\"target\":{\"element_id\":70,\"port\":1}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(MepService.Connect,
            "{\"system_category\":\"DomesticColdWater\",\"source\":{\"element_id\":71,\"port\":0},\"target\":{\"element_id\":70,\"port\":7}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(MepService.Connect,
            "{\"system_category\":\"Steam\",\"source\":{\"element_id\":71,\"port\":0},\"target\":{\"element_id\":70,\"port\":0}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(MepService.Connect,
            "{\"system_category\":\"DomesticColdWater\",\"source\":{\"element_id\":10,\"port\":0},\"target\":{\"element_id\":70,\"port\":0}}"));
    }

    [Fact]
    public void Applied_connection_is_verified_and_reports_created_objects()
    {
        AddFixtures();
        var before = Model.Elements.Count;
        var r = Run(MepService.Connect, Connect + ",\"dry_run\":false}");
        Assert.Equal("applied", r.GetProperty("status").GetString());
        Assert.Equal(2, r.GetProperty("result").GetProperty("created_count").GetInt32());
        Assert.Equal(before + 2, Model.Elements.Count);
        Assert.Equal(("pipe", 71, 0, 70, 0, (int)SystemCategory.SystemCategory_DomesticColdWater), Model.ConnectorCalls[0]);
        Assert.True(Model.ConnectorSettings.Contains("HeightMagistral=2700"));
        Assert.True(Model.ConnectorSettings.Contains("AddPipeStyleMagistral=5,0"));
        Assert.Equal(1, Model.AppliedOperations);

        // The port is now occupied.
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(MepService.Connect, Connect + "}"));
    }

    [Fact]
    public void Preview_executes_in_Renga_and_rolls_back()
    {
        AddFixtures();
        var before = Model.Elements.Count;
        var r = Run(MepService.Connect, Connect + ",\"preview\":true}");
        Assert.Equal("preview_succeeded", r.GetProperty("status").GetString());
        Assert.Equal(2, r.GetProperty("result").GetProperty("created_count").GetInt32());
        Assert.Equal(before, Model.Elements.Count);
        Assert.Equal(0, Model.AppliedOperations);
        Assert.Equal(1, Model.RolledBackOperations);
    }

    [Fact]
    public void A_connection_that_creates_nothing_is_rolled_back()
    {
        AddFixtures();
        Model.ConnectorCreatesObjects = false;
        Assert.ThrowsCode(ErrorCodes.OperationFailed, () => Run(MepService.Connect, Connect + ",\"dry_run\":false}"));
        Assert.Equal(0, Model.AppliedOperations);
        Assert.Equal(1, Model.RolledBackOperations);
    }

    [Fact]
    public void Electrical_connections_take_only_main_settings()
    {
        AddFixtures();
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(MepService.Connect,
            "{\"system_category\":\"PowerCircuit\",\"source\":{\"element_id\":71,\"port\":0},\"target\":{\"element_id\":70,\"port\":0},\"fitting_styles\":[3]}"));
    }

    [Fact]
    public void Roof_slopes_are_read_and_changed_per_edge()
    {
        Model.Add(new FakeElement { Id = 80, Type = "Roof", Name = "Кровля", LevelId = 2, RoofEdges = new() { new(), new(), new(), new() } });
        var g = ElementServiceGeometry(80);
        Assert.Equal(4, g.GetProperty("roof_slopes").GetProperty("edges").GetArrayLength());

        var dry = Run(RoofService.SetSlopes, "{\"element_id\":80,\"edges\":[{\"index\":1,\"shape\":\"gable\"},{\"index\":0,\"slope_angle\":35}]}");
        Assert.Equal("valid", dry.GetProperty("status").GetString());
        Assert.Equal(0, Model.AppliedOperations);

        var r = Run(RoofService.SetSlopes, "{\"dry_run\":false,\"element_id\":80,\"edges\":[{\"index\":1,\"shape\":\"gable\"},{\"index\":0,\"slope_angle\":35,\"overhang\":600}]}");
        Assert.Equal("gable", r.GetProperty("after").GetProperty("edges")[1].GetProperty("shape").GetString());
        Assert.Equal(35.0, El(80).RoofEdges![0].Angle);
        Assert.Equal(600.0, El(80).RoofEdges![0].Overhang);
        Assert.Equal(1, Model.AppliedOperations);

        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(RoofService.SetSlopes, "{\"element_id\":80,\"edges\":[{\"index\":9,\"slope_angle\":10}]}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(RoofService.SetSlopes, "{\"element_id\":80,\"edges\":[{\"index\":1,\"shape\":\"gable\",\"slope_angle\":10}]}"));
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(RoofService.SetSlopes, "{\"element_id\":10,\"edges\":[{\"index\":0,\"slope_angle\":10}]}"));
    }

    private System.Text.Json.JsonElement ElementServiceGeometry(int id) =>
        Run(ctx => ElementService.GeometryOf(ctx.Renga, ElementService.ResolveOne(ctx.Renga, ctx.Params)), $"{{\"element_id\":{id}}}");
}
