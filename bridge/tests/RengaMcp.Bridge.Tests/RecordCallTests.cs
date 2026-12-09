using System.Runtime.InteropServices;
using System.Text.Json;
using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Services;
using RengaMcp.Bridge.Tests.Fakes;
using A = RengaMcp.Bridge.Com.Generated.RengaApi;

namespace RengaMcp.Bridge.Tests;

/// <summary>Record calls through the vtable (Point2D/Point3D/Cube) and the features built on them.</summary>
public sealed class RecordCallTests : ServiceTestBase
{
    [Fact]
    public void Records_match_the_type_library_layout()
    {
        // docs/reference/renga-typelib-9.3.32980.txt: Point2D {double X, Y}, Point3D {double X, Y, Z}, Cube {Point3D MIN, MAX}.
        Assert.Equal(16, Marshal.SizeOf<Point2D>());
        Assert.Equal(16, Marshal.SizeOf<Vector2D>());
        Assert.Equal(24, Marshal.SizeOf<Point3D>());
        Assert.Equal(24, Marshal.SizeOf<Vector3D>());
        Assert.Equal(48, Marshal.SizeOf<Cube>());
    }

    [Fact]
    public void Vtable_slots_come_from_the_type_library()
    {
        // IUnknown (3) + IDispatch (4) slots precede the interface members of a dual interface.
        Assert.Equal(7, A.IPlacement3D.Origin.VtableSlot);
        Assert.Equal(9, A.ICurve2D.GetBeginPoint.VtableSlot);
        Assert.Equal(10, A.ICurve2D.GetEndPoint.VtableSlot);
        Assert.Equal(12, A.IMath.CreateLineSegment2D.VtableSlot);
        foreach (var (member, _) in RecordCalls.Whitelist)
        {
            Assert.True(member.VtableSlot >= 7, member + " has no vtable slot");
            Assert.True(!member.LateBindingSafe, member + " does not need a record call");
            Assert.Null(member.Deprecated, member + " is deprecated");
        }
    }

    [Fact]
    public void Only_whitelisted_members_with_the_right_arguments_are_called()
    {
        var curve = new FakeComObject(A.ICurve2D.InterfaceName).Value(A.ICurve2D.GetBeginPoint, new Point2D(1, 2));
        Assert.Equal(new Point2D(1, 2), curve.GetRecord<Point2D>(A.ICurve2D.GetBeginPoint));

        // Not whitelisted: a record member that changes geometry in an undocumented way.
        var placement = new FakeComObject(A.IPlacement3D.InterfaceName);
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => placement.InvokeRecord(A.IPlacement3D.Rotate2, new Point3D(), new Vector3D(), 1.0));

        // Wrong argument types are a programming error, never sent to Renga.
        var math = new FakeComObject(A.IMath.InterfaceName);
        Assert.Throws<InvalidOperationException>(() => math.InvokeRecord(A.IMath.CreateLineSegment2D, 1.0, 2.0));

        // Record members cannot go through IDispatch.
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => curve.Invoke(A.ICurve2D.GetBeginPoint));
    }

    [Fact]
    public void Geometry_reports_the_wall_baseline()
    {
        El(10).Baseline = (new Point2D(-5150, -6000), new Point2D(850, -6000));
        var g = Run(Geometry, "{\"element_id\":10}");
        var b = g.GetProperty("baseline");
        Assert.Equal("verified", b.GetProperty("status").GetString());
        Assert.Equal("line_segment", b.GetProperty("curve_type").GetString());
        Assert.Equal(-5150.0, b.GetProperty("begin").GetProperty("x").GetDouble());
        Assert.Equal(850.0, b.GetProperty("end").GetProperty("x").GetDouble());
        Assert.Equal(6000.0, b.GetProperty("length_mm").GetDouble());
        Assert.Equal(JsonValueKind.Null, g.GetProperty("bounding_box").ValueKind, "the mesh is read only on request");

        // A door has no baseline.
        Assert.Equal(JsonValueKind.Null, Run(Geometry, "{\"element_id\":20}").GetProperty("baseline").ValueKind);
    }

    [Fact]
    public void Bounding_box_is_computed_from_mesh_vertices_with_a_limit()
    {
        var door = new FakeElement
        {
            Id = 50,
            Type = "Door",
            Name = "Дверь",
            LevelId = 1,
            MeshVertices = new[] { new[] { -800f, 4800f, -2400f }, new[] { 800f, 4900f, -800f }, new[] { 0f, 4850f, -1600f } },
        };
        Model.Add(door);
        var box = Run(Geometry, "{\"element_id\":50,\"with_bounding_box\":true}").GetProperty("bounding_box");
        Assert.Equal("verified", box.GetProperty("status").GetString());
        Assert.Equal(-2400.0, box.GetProperty("min").GetProperty("z").GetDouble());
        Assert.Equal(-800.0, box.GetProperty("max").GetProperty("z").GetDouble());
        Assert.Equal(1600.0, box.GetProperty("size").GetProperty("x").GetDouble());
        Assert.Equal(3, box.GetProperty("vertices_read").GetInt32());

        var partial = Run(Geometry, "{\"element_id\":50,\"with_bounding_box\":true,\"max_vertices\":100}").GetProperty("bounding_box");
        Assert.Equal("verified", partial.GetProperty("status").GetString());

        // An object without exported geometry.
        var none = Run(Geometry, "{\"element_id\":10,\"with_bounding_box\":true}").GetProperty("bounding_box");
        Assert.Equal("no_geometry", none.GetProperty("status").GetString());
    }

    [Fact]
    public void Mesh_vertex_limit_truncates_the_box()
    {
        var vertices = Enumerable.Range(0, 150).Select(i => new[] { (float)i, 0f, 0f }).ToArray();
        Model.Add(new FakeElement { Id = 51, Type = "Equipment", Name = "Оборудование", LevelId = 1, MeshVertices = vertices });
        var box = Run(Geometry, "{\"element_id\":51,\"with_bounding_box\":true,\"max_vertices\":100}").GetProperty("bounding_box");
        Assert.Equal("truncated", box.GetProperty("status").GetString());
        Assert.Equal(100, box.GetProperty("vertices_read").GetInt32());
        Assert.Equal(100, Model.VertexReads);
    }

    [Fact]
    public void Model_summary_reports_the_model_bounding_box()
    {
        Model.BoundingBox = new Cube(new Point3D(-5150, -6000, -2400), new Point3D(12000, 9000, 7500));
        var box = Run(ElementService.Summary).GetProperty("model_bounding_box");
        Assert.Equal("unverified", box.GetProperty("status").GetString());
        Assert.Equal(-2400.0, box.GetProperty("min").GetProperty("z").GetDouble());

        // Failure of the record call does not break the summary.
        Model.BoundingBox = null;
        Assert.Equal("unavailable", Run(ElementService.Summary).GetProperty("model_bounding_box").GetProperty("status").GetString());
    }

    [Fact]
    public void Placement_origin_is_cross_checked_with_IPlacement3D_Origin()
    {
        El(20).PlacementMatrix = new[] { new[] { 1.0, 0, 0, 0 }, new[] { 0, 1.0, 0, 0 }, new[] { 0, 0, 1.0, 0 }, new[] { 0, 4850.0, 0, 1 } };
        var check = Run(Geometry, "{\"element_id\":20}").GetProperty("placement").GetProperty("placement_3d").GetProperty("check");
        Assert.True(check.GetProperty("origin_equals_direct_origin").GetBoolean());
    }

    [Fact]
    public void Inspect_lists_supported_interfaces_only()
    {
        El(10).Baseline = (new Point2D(0, 0), new Point2D(1000, 0));
        var r = Run(ElementService.Interfaces, "{\"element_id\":10}");
        var names = r.GetProperty("supported_interfaces").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.True(names.Contains("ILevelObject"));
        Assert.True(names.Contains("IBaseline2DObject"));
        Assert.True(names.Contains("IObjectWithMark"));
        Assert.False(names.Contains("ILevel"));
        Assert.True(r.GetProperty("checked_count").GetInt32() > 100);
    }

    [Fact]
    public void Create_wall_by_two_points_and_verify()
    {
        var dry = Run(EditService.Create, "{\"type\":\"Wall\",\"host_object_id\":1,\"baseline\":{\"start\":{\"x\":0,\"y\":0},\"end\":{\"x\":6000,\"y\":0}}}");
        Assert.Equal("valid", dry.GetProperty("status").GetString());
        Assert.Equal(6000.0, dry.GetProperty("plan").GetProperty("baseline").GetProperty("end").GetProperty("x").GetDouble());
        Assert.Equal(0, Model.AppliedOperations);

        var r = Run(EditService.Create, "{\"dry_run\":false,\"type\":\"Wall\",\"host_object_id\":1,\"baseline\":{\"start\":{\"x\":1000,\"y\":2000},\"end\":{\"x\":7000,\"y\":2000}}}");
        Assert.Equal("applied", r.GetProperty("status").GetString());
        Assert.Equal(1, Model.AppliedOperations);
        Assert.Equal("matches_request", r.GetProperty("verification").GetProperty("status").GetString());
        var wall = El(r.GetProperty("created").GetProperty("id").GetInt32());
        Assert.Equal((new Point2D(1000, 2000), new Point2D(7000, 2000)), wall.Baseline!.Value);
    }

    [Fact]
    public void Create_column_at_a_point_with_rotation()
    {
        var r = Run(EditService.Create, "{\"dry_run\":false,\"type\":\"Column\",\"host_object_id\":1,\"placement\":{\"x\":-5150,\"y\":-6000,\"rotation_deg\":90}}");
        Assert.Equal("matches_request", r.GetProperty("verification").GetProperty("status").GetString());
        var column = El(r.GetProperty("created").GetProperty("id").GetInt32());
        Assert.Equal(-5150.0, column.PlacementMatrix![3][0]);
        Assert.Near(1.0, column.PlacementMatrix[0][1], 1e-12); // X axis turned to +Y
    }

    [Fact]
    public void Create_rejects_coordinates_that_do_not_fit_the_object()
    {
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create,
            "{\"type\":\"Column\",\"host_object_id\":1,\"placement\":{\"x\":0,\"y\":0},\"baseline\":{\"start\":{\"x\":0,\"y\":0},\"end\":{\"x\":1,\"y\":5}}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create,
            "{\"type\":\"Wall\",\"host_object_id\":1,\"baseline\":{\"start\":{\"x\":0,\"y\":0},\"end\":{\"x\":0.5,\"y\":0}}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create,
            "{\"type\":\"Column\",\"host_object_id\":1,\"placement\":{\"x\":1e12,\"y\":0}}"));

        // A column has no baseline: the operation is rolled back, the model is unchanged.
        var before = Model.Elements.Count;
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(EditService.Create,
            "{\"dry_run\":false,\"type\":\"Column\",\"host_object_id\":1,\"baseline\":{\"start\":{\"x\":0,\"y\":0},\"end\":{\"x\":1000,\"y\":0}}}"));
        Assert.Equal(before, Model.Elements.Count);
        Assert.Equal(1, Model.RolledBackOperations);
    }

    private FakeElement AddColumn(int id, double y) => Model.Add(new FakeElement
    {
        Id = id,
        Type = "Column",
        Name = "Колонна",
        LevelId = 1,
        PlacementMatrix = new[] { new[] { 1.0, 0, 0, 0 }, new[] { 0, 1.0, 0, 0 }, new[] { 0, 0, 1.0, 0 }, new[] { 0, y, 0, 1 } },
    });

    [Fact]
    public void Move_plans_then_moves_baseline_and_placement_objects()
    {
        El(10).Baseline = (new Point2D(0, 0), new Point2D(6000, 0));
        var column = AddColumn(60, 4850);

        var dry = Run(PlacementWriter.Move, "{\"element_ids\":[10,60],\"dx\":1000,\"dy\":-500}");
        Assert.Equal("valid", dry.GetProperty("status").GetString());
        Assert.Equal(7000.0, dry.GetProperty("planned")[0].GetProperty("to").GetProperty("end").GetProperty("x").GetDouble());
        Assert.Equal(4350.0, dry.GetProperty("planned")[1].GetProperty("to").GetProperty("y").GetDouble());
        Assert.Equal(0, Model.AppliedOperations);

        var r = Run(PlacementWriter.Move, "{\"dry_run\":false,\"element_ids\":[10,60],\"dx\":1000,\"dy\":-500}");
        Assert.Equal(1, Model.AppliedOperations);
        Assert.Equal((new Point2D(1000, -500), new Point2D(7000, -500)), El(10).Baseline!.Value);
        Assert.Equal(4350.0, column.PlacementMatrix![3][1]);
        foreach (var v in r.GetProperty("verification").EnumerateArray())
        {
            Assert.Equal("matches_request", v.GetProperty("check").GetProperty("status").GetString());
        }
    }

    [Fact]
    public void Move_refuses_doors_windows_pinned_objects_and_vertical_moves_of_baseline_objects()
    {
        El(10).Baseline = (new Point2D(0, 0), new Point2D(6000, 0));
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(PlacementWriter.Move, "{\"dry_run\":false,\"element_ids\":[10],\"dz\":300}"));
        El(10).BaselineType = Curve2DTypeArc();
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(PlacementWriter.Move, "{\"element_ids\":[10],\"dx\":300}"));

        // Doors and windows: Renga 9.3 ignores SetPlacement for dependent objects.
        El(20).PlacementMatrix = new[] { new[] { 1.0, 0, 0, 0 }, new[] { 0, 1.0, 0, 0 }, new[] { 0, 0, 1.0, 0 }, new[] { 0, 0, 0, 1.0 } };
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(PlacementWriter.Move, "{\"dry_run\":false,\"element_ids\":[20],\"dx\":300}"));

        var column = AddColumn(61, 0);
        column.Pinned = true;
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(PlacementWriter.Move, "{\"dry_run\":false,\"element_ids\":[61],\"dx\":300}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(PlacementWriter.Move, "{\"element_ids\":[61]}"));
        Assert.Equal(0, Model.AppliedOperations);
    }

    [Fact]
    public void Doors_and_windows_are_placed_at_creation_in_the_host_wall()
    {
        El(10).Baseline = (new Point2D(10000, 0), new Point2D(16000, 0));
        var r = Run(EditService.Create, "{\"dry_run\":false,\"type\":\"Window\",\"style\":\"Двустворчатое\",\"host_object_id\":10,\"placement\":{\"x\":12000,\"y\":0}}");
        Assert.Equal("matches_request", r.GetProperty("verification").GetProperty("status").GetString());
        var window = El(r.GetProperty("created").GetProperty("id").GetInt32());
        Assert.Equal(12000.0, window.PlacementMatrix![3][0]);
        Assert.Equal(1, window.LevelId!.Value);
    }

    [Fact]
    public void Placement_on_an_upper_level_is_relative_to_the_level()
    {
        // Level 2 is at +3300; on Renga 9.3 the creation arguments and the object both use z relative to the level.
        var r = Run(EditService.Create, "{\"dry_run\":false,\"type\":\"Column\",\"host_object_id\":2,\"placement\":{\"x\":100,\"y\":200,\"z\":0}}");
        Assert.Equal("matches_request", r.GetProperty("verification").GetProperty("status").GetString());
        Assert.Equal(0.0, El(r.GetProperty("created").GetProperty("id").GetInt32()).PlacementMatrix![3][2]);
    }

    [Fact]
    public void Smoke_probe_cross_checks_mesh_against_vertical_extent()
    {
        El(10).Baseline = (new Point2D(0, 0), new Point2D(6000, 0));
        Model.Elements.RemoveAll(e => e.Id is 20 or 21);
        Model.Add(new FakeElement
        {
            Id = 20,
            Type = "Door",
            Name = "Дверь",
            LevelId = 1,
            PlacementMatrix = new[] { new[] { 1.0, 0, 0, 0 }, new[] { 0, 1.0, 0, 0 }, new[] { 0, 0, 1.0, 0 }, new[] { 0, 4850.0, 0, 1 } },
            MeshVertices = new[] { new[] { -800f, 4800f, 0f }, new[] { 800f, 4900f, 2100f } },
            Quantities = { [FakeModel.Q("OverallHeight")] = (Com.Generated.QuantityType.QuantityType_Length, 2100.0) },
        });
        var r = Run(SmokeProbes.Records);
        Assert.True(r.GetProperty("checks").GetProperty("mesh_min_z_equals_vertical_extent_bottom").GetBoolean());
        Assert.True(r.GetProperty("checks").GetProperty("mesh_max_z_equals_vertical_extent_top").GetBoolean());
        Assert.Equal("verified", r.GetProperty("wall").GetProperty("geometry").GetProperty("baseline").GetProperty("status").GetString());
    }

    private static Com.Generated.Curve2DType Curve2DTypeArc() => Com.Generated.Curve2DType.Curve2DType_Arc;

    private static object Geometry(Dispatch.RequestContext ctx) =>
        ElementService.GeometryOf(
            ctx.Renga,
            ElementService.ResolveOne(ctx.Renga, ctx.Params),
            ctx.Params.GetBool("with_bounding_box", false),
            ctx.Params.GetInt("max_vertices", ShapeReader.DefaultMaxVertices, 100, 1_000_000));
}
