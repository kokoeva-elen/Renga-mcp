using System.Text.Json;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;
using RengaMcp.Bridge.Services;
using RengaMcp.Bridge.Tests.Fakes;

namespace RengaMcp.Bridge.Tests;

public sealed class ReadServiceTests : ServiceTestBase
{
    [Fact]
    public void List_filters_by_type_level_and_name_with_paging()
    {
        var all = Run(ElementService.List);
        Assert.Equal(8, all.GetProperty("total_matched").GetInt32());

        var walls = Run(ElementService.List, "{\"types\":[\"Wall\"]}");
        Assert.Equal("10,11", Ids(walls.GetProperty("elements")));
        Assert.Equal("Wall", walls.GetProperty("elements")[0].GetProperty("type_name").GetString());
        Assert.Equal("Этаж 1", walls.GetProperty("elements")[0].GetProperty("level_name").GetString());

        var onLevel1 = Run(ElementService.List, "{\"level_ids\":[1]}");
        Assert.Equal("10,20,30", Ids(onLevel1.GetProperty("elements")));

        var page = Run(ElementService.List, "{\"offset\":1,\"limit\":2}");
        Assert.Equal(2, page.GetProperty("returned").GetInt32());
        Assert.True(page.GetProperty("has_more").GetBoolean());

        var byName = Run(ElementService.List, "{\"name_contains\":\"двер\"}");
        Assert.Equal("20", Ids(byName.GetProperty("elements")));

        var noLevel = Run(ElementService.List, "{\"has_level\":false}");
        Assert.Equal("1,2,40", Ids(noLevel.GetProperty("elements")));
    }

    [Fact]
    public void List_normalizes_ids_and_rejects_bad_limits()
    {
        var r = Run(ElementService.List, "{\"ids\":[10]}");
        var e = r.GetProperty("elements")[0];
        Assert.Equal(El(10).UniqueId.ToString("D"), e.GetProperty("unique_id").GetString());
        Assert.Equal(FakeModelTypes.Wall, e.GetProperty("type_id").GetString());
        Assert.ThrowsCode(ErrorCodes.LimitExceeded, () => Run(ElementService.List, "{\"limit\":100000}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(ElementService.List, "{\"types\":[\"Stena\"]}"));
    }

    [Fact]
    public void Empty_model_returns_empty_results()
    {
        Model.Elements.Clear();
        var r = Run(ElementService.List);
        Assert.Equal(0, r.GetProperty("total_matched").GetInt32());
        Assert.Equal(0, r.GetProperty("elements").GetArrayLength());
        var summary = Run(ElementService.Summary);
        Assert.Equal(0, summary.GetProperty("total_objects").GetInt32());
    }

    [Fact]
    public void No_open_project_is_reported()
    {
        Model.HasProject = false;
        Assert.ThrowsCode(ErrorCodes.NoProject, () => Run(ElementService.List));
    }

    [Fact]
    public void Get_by_id_and_unique_id_with_includes()
    {
        var r = Run(ElementService.Get, "{\"element_id\":10,\"include\":[\"properties\",\"parameters\",\"quantities\",\"materials\",\"geometry\"]}");
        Assert.Equal("НС-1", r.GetProperty("mark").GetString());
        Assert.True(r.GetProperty("supported_interfaces").GetProperty("level_object").GetBoolean());
        Assert.True(r.GetProperty("properties").GetArrayLength() >= 3);
        Assert.Equal("Бетон B25", r.GetProperty("materials").GetProperty("material").GetProperty("name").GetString());

        var byUid = Run(ElementService.Get, $"{{\"unique_id\":\"{El(11).UniqueId}\"}}");
        Assert.Equal(11, byUid.GetProperty("element").GetProperty("id").GetInt32());
        Assert.ThrowsCode(ErrorCodes.NotFound, () => Run(ElementService.Get, "{\"element_id\":999}"));
        Assert.ThrowsCode(ErrorCodes.NotFound, () => Run(ElementService.Get, $"{{\"unique_id\":\"{Guid.NewGuid()}\"}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(ElementService.Get, "{}"));
    }

    [Fact]
    public void Properties_are_read_with_explicit_units()
    {
        var r = Run(PropertyService.Get, "{\"element_ids\":[10,999],\"include_expressions\":true}");
        var props = r.GetProperty("items")[0].GetProperty("properties").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);
        Assert.Equal("W-01", props["Код"].GetProperty("value").GetString());
        Assert.Equal(6000.0, props["Длина проектная"].GetProperty("value").GetDouble());
        Assert.Equal("mm", props["Длина проектная"].GetProperty("unit").GetString());
        Assert.Equal("true", props["Проверено"].GetProperty("value").GetString());
        Assert.False(props["Статус"].GetProperty("has_value").GetBoolean());
        Assert.Equal(2, props["Статус"].GetProperty("enum_items").GetArrayLength());
        Assert.True(props["Код"].GetProperty("writable").GetBoolean());
        Assert.Equal(ErrorCodes.NotFound, r.GetProperty("items")[1].GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Parameters_report_unit_confidence_and_read_only()
    {
        var r = Run(ParameterService.Get, "{\"element_ids\":[10]}");
        var pars = r.GetProperty("items")[0].GetProperty("parameters").EnumerateArray().ToDictionary(p => p.GetProperty("sdk_name").GetString()!);
        var height = pars["WallHeight"];
        Assert.Equal(3000.0, height.GetProperty("value").GetDouble());
        Assert.Equal("mm", height.GetProperty("unit").GetString());
        Assert.True(height.GetProperty("unit_confirmed").GetBoolean());
        Assert.True(height.GetProperty("writable").GetBoolean());
        Assert.False(pars["WallThickness"].GetProperty("writable").GetBoolean());
    }

    [Fact]
    public void Quantities_use_renga_unit_conversion()
    {
        var r = Run(ElementService.Quantities, "{\"element_ids\":[10]}");
        var qs = r.GetProperty("items")[0].GetProperty("quantities").EnumerateArray().ToDictionary(q => q.GetProperty("id").GetString()!);
        Assert.Equal(1.25, qs["NetVolume"].GetProperty("value").GetDouble());
        Assert.Equal("m3", qs["NetVolume"].GetProperty("unit").GetString());
        Assert.Equal("mm", qs["NominalHeight"].GetProperty("unit").GetString());
        Assert.False(qs["NetMass"].GetProperty("has_value").GetBoolean());
        Assert.Equal(JsonValueKind.Null, qs["NetMass"].GetProperty("value").ValueKind);

        var only = Run(ElementService.Quantities, "{\"element_ids\":[10],\"quantities\":[\"NetVolume\"]}");
        Assert.Equal(1, only.GetProperty("items")[0].GetProperty("quantities").GetArrayLength());
    }

    [Fact]
    public void Quantities_follow_the_sdk_entity_type_table_unless_probe_all()
    {
        // Element 10 is a wall. OverallWidth is not documented for walls in the SDK table
        // "Entity types and their quantities", so the default read does not ask for it.
        El(10).Quantities[FakeModel.Q("OverallWidth")] = (QuantityType.QuantityType_Length, 250.0);
        var byTable = Run(ElementService.Quantities, "{\"element_ids\":[10]}");
        Assert.Equal("sdk_entity_type_table", byTable.GetProperty("quantity_source").GetString());
        var ids = byTable.GetProperty("items")[0].GetProperty("quantities").EnumerateArray().Select(q => q.GetProperty("id").GetString()).ToList();
        Assert.True(ids.Contains("NetVolume") && !ids.Contains("OverallWidth"), string.Join(",", ids));

        var all = Run(ElementService.Quantities, "{\"element_ids\":[10],\"probe_all\":true}");
        Assert.Equal("all_sdk_quantities", all.GetProperty("quantity_source").GetString());
        Assert.True(all.GetProperty("items")[0].GetProperty("quantities").EnumerateArray().Any(q => q.GetProperty("id").GetString() == "OverallWidth"));

        // Every documented wall quantity is a known SDK quantity, and the table bounds the number of calls.
        var wallQuantities = RengaSdkConstants.QuantitiesByEntityType[RengaSdkConstants.EntityTypes["Wall"]];
        Assert.True(wallQuantities.All(RengaSdkConstants.Quantities.ContainsKey));
        Assert.True(wallQuantities.Length < RengaSdkConstants.Quantities.Count);
    }

    [Fact]
    public void Geometry_reads_level_offsets_in_mm_and_placement_through_transform()
    {
        // Wall 10 sits on level 1 (elevation 0 in the fixture): placement 500 mm, offset 100 mm, origin
        // (1000, 2000, 500), X axis rotated 90° around Z. Row-vector matrix with the translation in the last
        // row — the layout Renga 9.3 returned for a door in Cottage.rnp (verified against the plan).
        var wall = El(10);
        wall.PlacementElevation = 500;
        wall.VerticalOffset = 100;
        wall.PlacementMatrix = new[]
        {
            new[] { 0.0, 1.0, 0.0, 0.0 },
            new[] { -1.0, 0.0, 0.0, 0.0 },
            new[] { 0.0, 0.0, 1.0, 0.0 },
            new[] { 1000.0, 2000.0, 500.0, 1.0 },
        };
        var g = Run(Geometry, "{\"element_id\":10}");
        var placement = g.GetProperty("placement");
        Assert.Equal(600.0, placement.GetProperty("elevation_above_level_mm").GetDouble());
        Assert.True(placement.GetProperty("check").GetProperty("elevation_above_level_equals_placement_elevation_plus_vertical_offset").GetBoolean());
        var p3 = placement.GetProperty("placement_3d");
        Assert.Equal("verified", p3.GetProperty("status").GetString());
        Assert.Equal("translation_in_last_row", p3.GetProperty("convention").GetString());
        Assert.Equal(2000.0, p3.GetProperty("origin").GetProperty("y").GetDouble());
        Assert.Equal(1.0, p3.GetProperty("axis_x").GetProperty("y").GetDouble());
        Assert.True(p3.GetProperty("frame").GetString()!.StartsWith("level", StringComparison.Ordinal), p3.GetProperty("frame").GetString());

        // A column-vector layout was never observed in Renga: reported, but as unverified.
        wall.PlacementMatrix = new[]
        {
            new[] { 1.0, 0.0, 0.0, 1000.0 }, new[] { 0.0, 1.0, 0.0, 2000.0 }, new[] { 0.0, 0.0, 1.0, 500.0 }, new[] { 0.0, 0.0, 0.0, 1.0 },
        };
        var column = Run(Geometry, "{\"element_id\":10}").GetProperty("placement").GetProperty("placement_3d");
        Assert.Equal("unverified", column.GetProperty("status").GetString());

        // Objects without a placement (GetPlacement returns null) simply have no placement_3d.
        wall.PlacementMatrix = null;
        var none = Run(Geometry, "{\"element_id\":10}");
        Assert.Equal(JsonValueKind.Null, none.GetProperty("placement").GetProperty("placement_3d").ValueKind);
    }

    [Fact]
    public void Vertical_extent_adds_vertical_offset_and_height()
    {
        // Values observed on Renga 9.3.32980 (Cottage.rnp): a window with vertical offset 300 mm on the base
        // level (0) and a door on the basement level (-2400 mm) without offset.
        CheckVerticalExtent(0.0, 300.0, 1500.0, 300.0, 1800.0);
        CheckVerticalExtent(-2400.0, 0.0, 1600.0, -2400.0, -800.0);
    }

    private static void CheckVerticalExtent(double level, double aboveLevel, double height, double bottom, double top)
    {
        QuantityValueDto Q(string id, double v) => new(id, "g", id, "Length", true, v, "mm", "quantity");
        var dims = new[] { Q("OverallHeight", height), Q("RelativeObjectBottomElevation", bottom), Q("RelativeObjectTopElevation", top) };
        var json = JsonSerializer.SerializeToElement(ElementService.VerticalExtent(level, aboveLevel, dims));
        Assert.Equal(bottom, json.GetProperty("bottom_elevation_mm").GetDouble());
        Assert.Equal(top, json.GetProperty("top_elevation_mm").GetDouble());
        Assert.True(json.GetProperty("check").GetProperty("bottom_equals_reference_elevation").GetBoolean());
        Assert.True(json.GetProperty("check").GetProperty("top_equals_reference_plus_height").GetBoolean());

        // Walls have no OverallHeight (Renga 9.3, Cottage.rnp): NominalHeight 2200 on the basement (−2400) → top −200.
        var wall = JsonSerializer.SerializeToElement(ElementService.VerticalExtent(-2400, 0, new[]
        {
            Q("NominalHeight", 2200), Q("RelativeObjectBottomElevation", -2400), Q("RelativeObjectTopElevation", -200),
        }));
        Assert.Equal(-200.0, wall.GetProperty("top_elevation_mm").GetDouble());
        Assert.Equal("NominalHeight", wall.GetProperty("height_source").GetString());
        Assert.True(wall.GetProperty("check").GetProperty("top_equals_reference_plus_height").GetBoolean());

        // Floors hang below the level (Renga 9.3: basement floor 300 mm, bottom −2700, top −2400): Renga's
        // quantities win over the computed reference.
        var floor = JsonSerializer.SerializeToElement(ElementService.VerticalExtent(-2400, 0, new[]
        {
            Q("NominalThickness", 300), Q("RelativeObjectBottomElevation", -2700), Q("RelativeObjectTopElevation", -2400),
        }));
        Assert.Equal(-2700.0, floor.GetProperty("bottom_elevation_mm").GetDouble());
        Assert.Equal(-2400.0, floor.GetProperty("top_elevation_mm").GetDouble());
        Assert.Equal(-2400.0, floor.GetProperty("reference_elevation_mm").GetDouble());
        Assert.False(floor.GetProperty("check").GetProperty("bottom_equals_reference_elevation").GetBoolean());

        // Without the level elevation and quantities nothing is guessed.
        var unknown = JsonSerializer.SerializeToElement(ElementService.VerticalExtent(null, aboveLevel, new[] { Q("OverallHeight", height) }));
        Assert.Equal(JsonValueKind.Null, unknown.GetProperty("bottom_elevation_mm").ValueKind);
    }

    private static object Geometry(RengaMcp.Bridge.Dispatch.RequestContext ctx) =>
        ElementService.GeometryOf(ctx.Renga, ElementService.ResolveOne(ctx.Renga, ctx.Params));

    [Fact]
    public void Placement_matrix_convention_is_detected_or_reported_ambiguous()
    {
        var rowVectors = PlacementReader.Interpret(new[]
        {
            new[] { 1.0, 0.0, 0.0, 0.0 }, new[] { 0.0, 1.0, 0.0, 0.0 }, new[] { 0.0, 0.0, 1.0, 0.0 }, new[] { 5.0, 6.0, 7.0, 1.0 },
        });
        Assert.Equal("translation_in_last_row", rowVectors.Convention);
        Assert.Equal(new Vec3(5, 6, 7), rowVectors.Origin);

        var identity = PlacementReader.Interpret(new[]
        {
            new[] { 1.0, 0.0, 0.0, 0.0 }, new[] { 0.0, 1.0, 0.0, 0.0 }, new[] { 0.0, 0.0, 1.0, 0.0 }, new[] { 0.0, 0.0, 0.0, 1.0 },
        });
        Assert.Equal("zero_translation", identity.Convention);
        Assert.Equal(new Vec3(1, 0, 0), identity.AxisX);

        // Zero translation with a non-symmetric rotation: column and row readings disagree → axes withheld.
        var rotated = PlacementReader.Interpret(new[]
        {
            new[] { 0.0, -1.0, 0.0, 0.0 }, new[] { 1.0, 0.0, 0.0, 0.0 }, new[] { 0.0, 0.0, 1.0, 0.0 }, new[] { 0.0, 0.0, 0.0, 1.0 },
        });
        Assert.Equal(new Vec3(0, 0, 0), rotated.Origin);
        Assert.True(rotated.AxisX is null, "ambiguous axes must not be reported");

        var projective = PlacementReader.Interpret(new[]
        {
            new[] { 1.0, 0.0, 0.0, 3.0 }, new[] { 0.0, 1.0, 0.0, 0.0 }, new[] { 0.0, 0.0, 1.0, 0.0 }, new[] { 0.0, 2.0, 0.0, 1.0 },
        });
        Assert.Equal("not_affine", projective.Convention);
        Assert.True(projective.Origin is null);
        Assert.Throws<ArgumentException>(() => PlacementReader.Interpret(new[] { new[] { 1.0 } }));
    }

    [Fact]
    public void Smoke_probe_reports_quantities_missing_from_the_sdk_table()
    {
        El(10).Quantities[FakeModel.Q("OverallWidth")] = (QuantityType.QuantityType_Length, 250.0);
        var r = Run(ctx => SmokeProbes.QuantityTable(ctx, 10));
        Assert.True(r.GetProperty("type_in_sdk_table").GetBoolean());
        Assert.Equal("OverallWidth", r.GetProperty("missing_from_sdk_table")[0].GetString());
        Assert.Equal(r.GetProperty("found_by_table").GetInt32() + 1, r.GetProperty("found_by_probing_all").GetInt32());
    }

    [Fact]
    public void Summary_levels_and_rooms()
    {
        var s = Run(ElementService.Summary);
        Assert.Equal(8, s.GetProperty("total_objects").GetInt32());
        var levels = s.GetProperty("levels");
        Assert.Equal(2, levels.GetArrayLength());
        Assert.Equal(3300.0, levels[1].GetProperty("elevation_mm").GetDouble());
        Assert.Equal(3, levels[0].GetProperty("object_count").GetInt32());

        var l = Run(StructureService.Levels);
        Assert.Equal("Этаж 1", l.GetProperty("levels")[0].GetProperty("name").GetString());

        var rooms = Run(StructureService.Rooms);
        Assert.Equal(1, rooms.GetProperty("total_matched").GetInt32());
        Assert.Equal(15.5, rooms.GetProperty("rooms")[0].GetProperty("quantities")[0].GetProperty("value").GetDouble());
    }

    [Fact]
    public void Statistics_group_and_sum_quantities()
    {
        var r = Run(ElementService.Statistics, "{\"group_by\":[\"type\"],\"sum_quantities\":[\"NetVolume\"],\"types\":[\"Wall\"]}");
        var group = r.GetProperty("groups")[0];
        Assert.Equal("Wall", group.GetProperty("type_name").GetString());
        Assert.Equal(2, group.GetProperty("count").GetInt32());
        var sum = group.GetProperty("sums").GetProperty("NetVolume");
        Assert.Near(3.25, sum.GetProperty("sum").GetDouble());
        Assert.Equal("m3", sum.GetProperty("unit").GetString());
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(ElementService.Statistics, "{\"group_by\":[\"color\"]}"));
    }

    [Fact]
    public void Search_by_property_mark_and_parameter()
    {
        var byProp = Run(ElementService.Search, "{\"conditions\":[{\"field\":\"property\",\"key\":\"Код\",\"op\":\"equals\",\"value\":\"w-01\"}]}");
        Assert.Equal(1, byProp.GetProperty("total_matched").GetInt32());

        var missing = Run(ElementService.Search, "{\"types\":[\"Wall\",\"Door\"],\"conditions\":[{\"field\":\"property\",\"key\":\"Код\",\"op\":\"empty\"}]}");
        Assert.Equal("11,20", string.Join(",", missing.GetProperty("results").EnumerateArray().Select(x => x.GetProperty("element").GetProperty("id").GetInt32())));

        var anyOf = Run(ElementService.Search, "{\"match\":\"any\",\"conditions\":[{\"field\":\"mark\",\"op\":\"starts_with\",\"value\":\"Д\"},{\"field\":\"parameter\",\"key\":\"WallHeight\",\"op\":\"gte\",\"value\":3000}]}");
        Assert.Equal(2, anyOf.GetProperty("total_matched").GetInt32());

        Assert.ThrowsCode(ErrorCodes.NotFound, () => Run(ElementService.Search, "{\"conditions\":[{\"field\":\"property\",\"key\":\"Нет такого\",\"op\":\"exists\"}]}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(ElementService.Search, "{\"conditions\":[{\"field\":\"color\",\"op\":\"exists\"}]}"));
    }

    [Fact]
    public void Snapshot_contains_requested_fields()
    {
        var r = Run(ElementService.Snapshot, "{\"types\":[\"Wall\"],\"properties\":[\"Код\"],\"parameters\":[\"WallHeight\"],\"quantities\":[\"NetVolume\"],\"include_materials\":true}");
        var rows = r.GetProperty("elements");
        Assert.Equal(2, rows.GetArrayLength());
        var first = rows[0];
        Assert.Equal("W-01", first.GetProperty("properties").GetProperty("Код").GetProperty("value").GetString());
        Assert.False(rows[1].GetProperty("properties").GetProperty("Код").GetProperty("has_value").GetBoolean());
        Assert.Equal(3000.0, first.GetProperty("parameters").GetProperty("WallHeight").GetProperty("value").GetDouble());
        Assert.False(rows[1].GetProperty("parameters").GetProperty("WallHeight").GetProperty("exists").GetBoolean());
        Assert.True(first.GetProperty("material").GetProperty("has_material").GetBoolean());
    }

    [Fact]
    public void Selection_and_project_properties()
    {
        Model.Selection = new[] { 20, 10 };
        var sel = Run(ElementService.Selection);
        Assert.Equal(2, sel.GetProperty("selected_count").GetInt32());

        var pp = Run(PropertyService.ProjectProperties);
        var reg = pp.GetProperty("registered_properties").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);
        Assert.Equal("Length", reg["Длина проектная"].GetProperty("type").GetString());
        var assigned = reg["Код"].GetProperty("assigned_to_types_present_in_model").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.True(assigned.Contains("Wall") && assigned.Contains("Door"));
    }

    [Fact]
    public void Status_and_application_info()
    {
        var st = Run(ProjectService.Status);
        Assert.True(st.GetProperty("connected").GetBoolean());
        Assert.Equal("2.50", st.GetProperty("api_version").GetString());
        Assert.True(st.GetProperty("has_project").GetBoolean());
        var app = Run(ProjectService.ApplicationInfo);
        Assert.Equal("9.3.32980", app.GetProperty("version").GetString());
        var info = Run(ProjectService.ProjectInfo);
        Assert.Equal("Project", info.GetProperty("project_type").GetString());
    }

    [Fact]
    public void Cancelled_request_stops_scanning()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var ctx = Model.Context("{}", cts.Token);
        Assert.Throws<OperationCanceledException>(() => ElementService.List(ctx));
    }
}

internal static class FakeModelTypes
{
    public static readonly string Wall = Com.Generated.RengaSdkConstants.EntityTypes["Wall"].ToString("D");
}
