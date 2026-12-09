using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Services;

namespace RengaMcp.Bridge.Tests;

public sealed class WriteServiceTests : ServiceTestBase
{
    [Fact]
    public void Dry_run_validates_without_changing_the_model()
    {
        var r = Run(PropertyService.Set, "{\"dry_run\":true,\"items\":[{\"element_id\":10,\"property\":\"Код\",\"value\":\"W-99\"}]}");
        Assert.True(r.GetProperty("dry_run").GetBoolean());
        Assert.Equal("valid", r.GetProperty("status").GetString());
        Assert.Equal("W-01", r.GetProperty("items")[0].GetProperty("before").GetProperty("value").GetString());
        Assert.Equal("W-01", (string)El(10).Properties[CodeProperty].Value!);
        Assert.Equal(0, Model.AppliedOperations);
    }

    [Fact]
    public void Atomic_batch_applies_in_one_operation_with_units()
    {
        var r = Run(PropertyService.Set,
            "{\"dry_run\":false,\"items\":[{\"element_id\":10,\"property\":\"Код\",\"value\":\"W-99\"},{\"element_id\":10,\"property\":\"Длина проектная\",\"value\":4500},{\"element_id\":11,\"property\":\"Статус\",\"value\":\"Утверждено\"}]}");
        Assert.Equal("applied", r.GetProperty("status").GetString());
        Assert.Equal(1, Model.AppliedOperations);
        Assert.Equal("W-99", (string)El(10).Properties[CodeProperty].Value!);
        Assert.Equal(4500.0, (double)El(10).Properties[LengthProperty].Value!);
        Assert.Equal("Утверждено", (string)El(11).Properties[StatusProperty].Value!);
        Assert.Equal(4500.0, r.GetProperty("items")[1].GetProperty("after").GetProperty("value").GetDouble());
    }

    [Fact]
    public void Atomic_batch_with_invalid_item_is_rejected_entirely()
    {
        var r = Run(PropertyService.Set,
            "{\"dry_run\":false,\"items\":[{\"element_id\":10,\"property\":\"Код\",\"value\":\"W-99\"},{\"element_id\":10,\"property\":\"Статус\",\"value\":\"Нет такого\"}]}");
        Assert.Equal("rejected", r.GetProperty("status").GetString());
        Assert.Equal("W-01", (string)El(10).Properties[CodeProperty].Value!);
        Assert.Equal(0, Model.AppliedOperations);
        Assert.Equal("invalid", r.GetProperty("items")[1].GetProperty("status").GetString());
    }

    [Fact]
    public void Atomic_failure_during_write_rolls_back_everything()
    {
        El(10).Properties[LengthProperty].FailOnSet = true;
        var r = Run(PropertyService.Set,
            "{\"dry_run\":false,\"items\":[{\"element_id\":10,\"property\":\"Код\",\"value\":\"W-99\"},{\"element_id\":10,\"property\":\"Длина проектная\",\"value\":1}]}");
        Assert.Equal("rolled_back", r.GetProperty("status").GetString());
        Assert.Equal(1, Model.RolledBackOperations);
        Assert.Equal("W-01", (string)El(10).Properties[CodeProperty].Value!);
        Assert.False(Model.OperationActive);
    }

    [Fact]
    public void Best_effort_reports_partial_success()
    {
        El(10).Properties[LengthProperty].FailOnSet = true;
        var r = Run(PropertyService.Set,
            "{\"dry_run\":false,\"mode\":\"best_effort\",\"items\":[{\"element_id\":10,\"property\":\"Код\",\"value\":\"W-99\"},{\"element_id\":10,\"property\":\"Длина проектная\",\"value\":1},{\"element_id\":999,\"property\":\"Код\",\"value\":\"x\"}]}");
        Assert.Equal("partial", r.GetProperty("status").GetString());
        Assert.Equal(1, r.GetProperty("succeeded").GetInt32());
        Assert.Equal(2, r.GetProperty("failed").GetInt32());
        Assert.Equal("W-99", (string)El(10).Properties[CodeProperty].Value!);
        Assert.Equal(ErrorCodes.NotFound, r.GetProperty("items")[2].GetProperty("error_code").GetString());
    }

    [Fact]
    public void Computed_property_is_read_only()
    {
        Model.Expressions[(LengthProperty, FakeModelGuid.Wall)] = "Length * 2";
        var r = Run(PropertyService.Set, "{\"dry_run\":true,\"items\":[{\"element_id\":10,\"property\":\"Длина проектная\",\"value\":1}]}");
        Assert.Equal(ErrorCodes.ReadOnly, r.GetProperty("items")[0].GetProperty("error_code").GetString());
    }

    [Fact]
    public void Property_not_assigned_to_type_and_duplicates_are_rejected()
    {
        var r = Run(PropertyService.Set,
            "{\"dry_run\":true,\"items\":[{\"element_id\":30,\"property\":\"Код\",\"value\":\"x\"},{\"element_id\":10,\"property\":\"Код\",\"value\":\"a\"},{\"element_id\":10,\"property\":\"Код\",\"value\":\"b\"}]}");
        Assert.Equal(ErrorCodes.NotFound, r.GetProperty("items")[0].GetProperty("error_code").GetString());
        Assert.Equal("planned", r.GetProperty("items")[1].GetProperty("status").GetString());
        Assert.Equal(ErrorCodes.InvalidArgument, r.GetProperty("items")[2].GetProperty("error_code").GetString());
    }

    [Fact]
    public void Reset_clears_value()
    {
        var r = Run(PropertyService.Set, "{\"dry_run\":false,\"items\":[{\"element_id\":10,\"property\":\"Код\",\"reset\":true}]}");
        Assert.Equal("applied", r.GetProperty("status").GetString());
        Assert.Null(El(10).Properties[CodeProperty].Value);
    }

    [Fact]
    public void Active_operation_in_renga_blocks_writes()
    {
        Model.ExternalOperationActive = true;
        Assert.ThrowsCode(ErrorCodes.OperationInProgress, () =>
            Run(PropertyService.Set, "{\"dry_run\":false,\"items\":[{\"element_id\":10,\"property\":\"Код\",\"value\":\"x\"}]}"));
    }

    [Fact]
    public void Batch_size_is_limited()
    {
        var items = string.Join(",", Enumerable.Range(0, 501).Select(_ => "{\"element_id\":10,\"property\":\"Код\",\"value\":\"x\"}"));
        Assert.ThrowsCode(ErrorCodes.LimitExceeded, () => Run(PropertyService.Set, "{\"items\":[" + items + "]}"));
    }

    [Fact]
    public void Parameters_respect_read_only_and_value_types()
    {
        var r = Run(ParameterService.Set,
            "{\"dry_run\":false,\"items\":[{\"element_id\":10,\"parameter\":\"WallHeight\",\"value\":3200},{\"element_id\":10,\"parameter\":\"WallThickness\",\"value\":300}]}");
        Assert.Equal("rejected", r.GetProperty("status").GetString());
        Assert.Equal(ErrorCodes.ReadOnly, r.GetProperty("items")[1].GetProperty("error_code").GetString());

        var ok = Run(ParameterService.Set, "{\"dry_run\":false,\"items\":[{\"element_id\":10,\"parameter\":\"WallHeight\",\"value\":3200}]}");
        Assert.Equal("applied", ok.GetProperty("status").GetString());
        Assert.Equal(3200.0, (double)El(10).Parameters[Fakes.FakeModel.P("WallHeight")].Value!);
    }

    [Fact]
    public void Delete_dry_run_lists_dependents_and_execution_removes_them()
    {
        var dry = Run(EditService.Delete, "{\"element_ids\":[11]}");
        Assert.True(dry.GetProperty("dry_run").GetBoolean());
        Assert.Equal(21, dry.GetProperty("additional_dependent_ids")[0].GetInt32());
        Assert.True(Model.Elements.Any(e => e.Id == 11));

        var done = Run(EditService.Delete, "{\"element_ids\":[11],\"dry_run\":false}");
        Assert.Equal("applied", done.GetProperty("status").GetString());
        Assert.False(Model.Elements.Any(e => e.Id is 11 or 21));
        Assert.ThrowsCode(ErrorCodes.NotFound, () => Run(EditService.Delete, "{\"element_ids\":[12345],\"dry_run\":false}"));
    }

    [Fact]
    public void Delete_count_is_limited()
    {
        var ids = string.Join(",", Enumerable.Range(1, 51));
        Assert.ThrowsCode(ErrorCodes.LimitExceeded, () => Run(EditService.Delete, "{\"element_ids\":[" + ids + "]}"));
    }

    [Fact]
    public void Create_validates_and_creates_with_host()
    {
        var dry = Run(EditService.Create, "{\"type\":\"Column\",\"host_object_id\":1}");
        Assert.Equal("valid", dry.GetProperty("status").GetString());
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create, "{\"type\":\"Equipment\",\"host_object_id\":1}"));
        Assert.ThrowsCode(ErrorCodes.NotFound, () => Run(EditService.Create, "{\"type\":\"Column\",\"host_object_id\":777}"));

        var created = Run(EditService.Create, "{\"type\":\"Column\",\"host_object_id\":1,\"dry_run\":false}");
        Assert.Equal("Column", created.GetProperty("created").GetProperty("type_name").GetString());
        Assert.True(Model.Elements.Any(e => e.Type == "Column"));
    }

    [Fact]
    public void Create_follows_the_sdk_object_creation_sample_rules()
    {
        // Doors, windows, openings, MEP accessories… need a host (SDK sample ObjectCreation).
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create, "{\"type\":\"Door\"}"));
        var door = Run(EditService.Create, "{\"type\":\"Door\",\"host_object_id\":10,\"style\":501}");
        Assert.Equal("valid", door.GetProperty("status").GetString());

        // Linked objects need INewEntityArgs.FilePath; drawing objects live in a drawing model.
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(EditService.Create, "{\"type\":\"IfcModel\",\"host_object_id\":1}"));
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(EditService.Create, "{\"type\":\"DrawingText\"}"));
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(EditService.Create, "{\"type\":\"Drawing\"}"));

        // Every creatable / host-required / style-required type is a known SDK entity type.
        foreach (var t in EditService.CreatableTypes.Concat(EditService.HostRequiredTypes).Concat(EditService.StyleRequiredTypes))
        {
            Assert.True(RengaMcp.Bridge.Com.Generated.RengaSdkConstants.EntityTypes.ContainsKey(t), t);
        }

        Assert.True(EditService.HostRequiredTypes.All(EditService.CreatableTypes.Contains));
    }

    [Fact]
    public void Register_property_follows_official_sample_sequence()
    {
        var dry = Run(PropertyService.Register, "{\"name\":\"Класс\",\"type\":\"Enumeration\",\"enum_items\":[\"A\",\"B\"],\"assign_to_types\":[\"Wall\"]}");
        Assert.Equal("valid", dry.GetProperty("status").GetString());
        var count = Model.PropertyDefinitions.Count;

        var id = Guid.NewGuid();
        var r = Run(PropertyService.Register, $"{{\"name\":\"Класс\",\"type\":\"Enumeration\",\"id\":\"{id}\",\"enum_items\":[\"A\",\"B\"],\"assign_to_types\":[\"Wall\"],\"dry_run\":false}}");
        Assert.Equal("applied", r.GetProperty("status").GetString());
        Assert.Equal(count + 1, Model.PropertyDefinitions.Count);
        Assert.Equal("B", Model.PropertyDefinitions[id].EnumItems[1]);
        Assert.True(Model.Assignments.Contains((id, FakeModelGuid.Wall)));

        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(PropertyService.Register, "{\"name\":\"X\",\"type\":\"Enumeration\"}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(PropertyService.Register, $"{{\"name\":\"X\",\"type\":\"String\",\"id\":\"{id}\"}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(PropertyService.Register, "{\"name\":\"X\",\"type\":\"Colour\"}"));
    }

    [Fact]
    public void Register_warns_about_duplicate_names()
    {
        var r = Run(PropertyService.Register, "{\"name\":\"Код\",\"type\":\"String\"}");
        Assert.Equal(1, r.GetProperty("warnings").GetArrayLength());
    }

    [Fact]
    public void Assign_property_to_types()
    {
        var dry = Run(PropertyService.Assign, "{\"property\":\"Код\",\"types\":[\"Wall\",\"Room\"]}");
        Assert.Equal("valid", dry.GetProperty("status").GetString());
        var done = Run(PropertyService.Assign, "{\"property\":\"Код\",\"types\":[\"Room\"],\"dry_run\":false}");
        Assert.Equal("applied", done.GetProperty("status").GetString());
        Assert.True(Model.Assignments.Contains((CodeProperty, Fakes.FakeModel.T("Room"))));
        var again = Run(PropertyService.Assign, "{\"property\":\"Код\",\"types\":[\"Room\"],\"dry_run\":false}");
        Assert.Equal("nothing_to_do", again.GetProperty("status").GetString());
    }

    [Fact]
    public void Save_requires_file_and_reports_failures()
    {
        var ok = Run(ProjectService.Save);
        Assert.True(ok.GetProperty("saved").GetBoolean());
        Model.SaveResult = 1;
        Assert.ThrowsCode(ErrorCodes.OperationFailed, () => Run(ProjectService.Save));
        Model.FilePath = null;
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(ProjectService.Save));
    }

    [Fact]
    public void Writes_never_leave_an_operation_open()
    {
        El(10).Properties[CodeProperty].FailOnSet = true;
        Run(PropertyService.Set, "{\"dry_run\":false,\"items\":[{\"element_id\":10,\"property\":\"Код\",\"value\":\"x\"}]}");
        Assert.False(Model.OperationActive);
        Assert.True(Model.Journal.Contains("rollback"));
    }
}

internal static class FakeModelGuid
{
    public static readonly Guid Wall = RengaSdkConstants.EntityTypes["Wall"];
}
