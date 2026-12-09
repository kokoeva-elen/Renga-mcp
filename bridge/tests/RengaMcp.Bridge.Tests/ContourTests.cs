using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Services;

namespace RengaMcp.Bridge.Tests;

/// <summary>
/// Contours, polylines and 3D baselines. On Renga 9.3 (Cottage.rnp) floors, roofs, rooms, ramps, stairs and
/// openings support IBaseline2DObject (a floor's baseline is a closed poly curve whose length is its perimeter);
/// beams support IBaseline3DObject. The SDK sample Baseline2DObjectEditing builds contours with
/// IMath.CreateCompositeCurve2D and sets them with IBaseline2DObject.SetBaseline.
/// </summary>
public sealed class ContourTests : ServiceTestBase
{
    private const string Rectangle = "[{\"x\":20000,\"y\":0},{\"x\":26000,\"y\":0},{\"x\":26000,\"y\":4000},{\"x\":20000,\"y\":4000}]";

    [Fact]
    public void Floor_roof_and_room_are_created_by_a_closed_contour()
    {
        foreach (var type in new[] { "Floor", "Roof", "Room" })
        {
            var r = Run(EditService.Create, $"{{\"dry_run\":false,\"type\":\"{type}\",\"host_object_id\":1,\"contour\":{Rectangle}}}");
            Assert.Equal("applied", r.GetProperty("status").GetString());
            var v = r.GetProperty("verification");
            Assert.Equal("matches_request", v.GetProperty("status").GetString(), type);
            Assert.Equal(20000.0, v.GetProperty("expected").GetProperty("length_mm").GetDouble());
            Assert.True(v.GetProperty("actual").GetProperty("closed").GetBoolean());
            var e = El(r.GetProperty("created").GetProperty("id").GetInt32());
            Assert.Equal(4, e.Path!.Value.Points.Count);
            Assert.True(e.Path.Value.Closed);
        }
    }

    [Fact]
    public void A_repeated_closing_point_is_accepted()
    {
        var closedTwice = "[{\"x\":0,\"y\":0},{\"x\":3000,\"y\":0},{\"x\":3000,\"y\":3000},{\"x\":0,\"y\":0}]";
        var r = Run(EditService.Create, $"{{\"type\":\"Floor\",\"host_object_id\":1,\"contour\":{closedTwice}}}");
        Assert.Equal(3, r.GetProperty("plan").GetProperty("path").GetProperty("points").GetArrayLength());
    }

    [Fact]
    public void Stair_follows_an_open_polyline_and_a_wall_path_becomes_a_chain_of_walls()
    {
        var stair = Run(EditService.Create, "{\"dry_run\":false,\"type\":\"Stair\",\"host_object_id\":1,\"path\":[{\"x\":0,\"y\":0},{\"x\":4000,\"y\":0}]}");
        Assert.Equal("matches_request", stair.GetProperty("verification").GetProperty("status").GetString());

        // Renga 9.3 ignored a composite baseline for a wall: the bridge creates one wall per segment.
        var r = Run(EditService.Create, "{\"dry_run\":false,\"type\":\"Wall\",\"host_object_id\":1,\"path\":[{\"x\":0,\"y\":0},{\"x\":4000,\"y\":0},{\"x\":4000,\"y\":3000}]}");
        Assert.Equal(2, r.GetProperty("created_all").GetArrayLength());
        Assert.Equal(2, Model.AppliedOperations);
        var second = El(r.GetProperty("created_all")[1].GetProperty("id").GetInt32());
        Assert.Equal((new Point2D(4000, 0), new Point2D(4000, 3000)), second.Baseline!.Value);
    }

    [Fact]
    public void Ignored_geometry_rolls_the_creation_back()
    {
        // A wall cannot take a closed contour; Renga keeps its default baseline, so nothing may be left behind.
        var before = Model.Elements.Count;
        Assert.ThrowsCode(ErrorCodes.OperationFailed, () => Run(EditService.Create, $"{{\"dry_run\":false,\"type\":\"Wall\",\"host_object_id\":1,\"contour\":{Rectangle}}}"));
        Assert.Equal(before, Model.Elements.Count);
        Assert.Equal(1, Model.RolledBackOperations);
    }

    [Fact]
    public void Beam_is_created_by_a_3D_baseline()
    {
        var r = Run(EditService.Create,
            "{\"dry_run\":false,\"type\":\"Beam\",\"host_object_id\":1,\"baseline_3d\":{\"start\":{\"x\":-5150,\"y\":2250,\"z\":0},\"end\":{\"x\":5150,\"y\":2250,\"z\":0}}}");
        Assert.Equal("matches_request", r.GetProperty("verification").GetProperty("status").GetString());
        var e = El(r.GetProperty("created").GetProperty("id").GetInt32());
        Assert.Equal(new Point3D(5150, 2250, 0), e.Line3D!.Value.End);
    }

    [Fact]
    public void Invalid_geometry_is_rejected_before_anything_is_created()
    {
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create, "{\"type\":\"Floor\",\"host_object_id\":1,\"contour\":[{\"x\":0,\"y\":0},{\"x\":1000,\"y\":0}]}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create, $"{{\"type\":\"Floor\",\"host_object_id\":1,\"contour\":{Rectangle},\"path\":{Rectangle}}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create, $"{{\"type\":\"Floor\",\"host_object_id\":1,\"contour\":{Rectangle},\"placement\":{{\"x\":0,\"y\":0}}}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create, "{\"type\":\"Floor\",\"host_object_id\":1,\"contour\":[{\"x\":0,\"y\":0},{\"x\":0,\"y\":0.5},{\"x\":1000,\"y\":1000}]}"));

        // A column has no contour: the operation is rolled back.
        var before = Model.Elements.Count;
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(EditService.Create, $"{{\"dry_run\":false,\"type\":\"Column\",\"host_object_id\":1,\"contour\":{Rectangle}}}"));
        Assert.Equal(before, Model.Elements.Count);
    }

    [Fact]
    public void Composite_curve_requires_curve_objects()
    {
        var math = new Fakes.FakeComObject(Com.Generated.RengaApi.IMath.InterfaceName);
        Assert.Throws<InvalidOperationException>(() => math.InvokeRecord(Com.Generated.RengaApi.IMath.CreateCompositeCurve2D, (object)Array.Empty<IComObject>()));
    }
}
