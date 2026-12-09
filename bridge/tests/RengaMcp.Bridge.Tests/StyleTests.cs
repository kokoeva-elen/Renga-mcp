using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Services;
using RengaMcp.Bridge.Tests.Fakes;

namespace RengaMcp.Bridge.Tests;

/// <summary>Choosing, assigning and creating styles (door and window styles).</summary>
public sealed class StyleTests : ServiceTestBase
{
    public StyleTests()
    {
        StyleService.CreationEnabled = true;
        Model.Styles["DoorStyles"] = new()
        {
            FakeStyle.Make(501, "Однопольная распашная (глухое)", ("CasingWidth", 70), ("DoorLiningThickness", 40)),
            FakeStyle.Make(502, "Двупольная распашная", ("CasingWidth", 80), ("DoorLiningThickness", 50)),
            FakeStyle.Make(503, "Однопольная раздвижная", ("CasingWidth", 60), ("DoorLiningThickness", 40)),
        };
        Model.Styles["WindowStyles"] = new() { FakeStyle.Make(601, "Двустворчатое", ("FrameThickness", 60)) };
        El(20).Parameters[FakeModel.P("DoorStyleId")] = new FakeParameter
        {
            Name = "DoorStyleId", ParameterType = Com.Generated.ParameterType.ParameterType_IntID, ValueType = Com.Generated.ParameterValueType.ParameterValueType_Int, Value = 0,
        };
    }

    private const string Door = "{\"type\":\"Door\",\"host_object_id\":10";

    [Fact]
    public void A_door_needs_an_explicit_style_choice_and_the_dry_run_lists_the_styles()
    {
        var error = Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create, Door + "}"));
        Assert.True(error.Message.Contains("style", StringComparison.Ordinal));

        var dry = Run(EditService.Create, Door + ",\"style\":\"двупольная\"}");
        Assert.Equal(502, dry.GetProperty("plan").GetProperty("style").GetProperty("id").GetInt32());
        Assert.Equal("DoorStyles", dry.GetProperty("available_styles").GetProperty("collection").GetString());
        Assert.Equal(3, dry.GetProperty("available_styles").GetProperty("styles").GetArrayLength());

        // "Однопольная" matches two styles.
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create, Door + ",\"style\":\"Однопольная\"}"));
        Assert.ThrowsCode(ErrorCodes.NotFound, () => Run(EditService.Create, Door + ",\"style\":\"Входная\"}"));
        Assert.ThrowsCode(ErrorCodes.NotFound, () => Run(EditService.Create, Door + ",\"style\":999}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(EditService.Create, Door + ",\"style\":\"Двупольная распашная\",\"style_id\":502}"));
    }

    [Fact]
    public void A_door_is_created_with_the_chosen_style_or_explicitly_as_an_opening()
    {
        Run(EditService.Create, Door + ",\"style\":\"Двупольная распашная\",\"dry_run\":false}");
        var door = Model.Elements.Last();
        Assert.Equal(502, (int)door.Parameters[FakeModel.P("DoorStyleId")].Value!);

        var opening = Run(EditService.Create, Door + ",\"style\":\"none\",\"dry_run\":false}");
        Assert.Equal(0, (int)Model.Elements.Last().Parameters[FakeModel.P("DoorStyleId")].Value!);
        Assert.True(opening.GetProperty("warnings").EnumerateArray().Any(w => w.GetString()!.Contains("opening", StringComparison.Ordinal)));
    }

    [Fact]
    public void Assigning_a_style_changes_the_style_parameter_in_one_operation()
    {
        var dry = Run(StyleService.Assign, "{\"element_ids\":[20],\"style\":\"Двупольная распашная\"}");
        Assert.Equal("valid", dry.GetProperty("status").GetString());
        Assert.Equal("(нет)", dry.GetProperty("items")[0].GetProperty("before").GetProperty("name").GetString());
        Assert.Equal(0, Model.AppliedOperations);

        var r = Run(StyleService.Assign, "{\"element_ids\":[20],\"style\":502,\"dry_run\":false}");
        Assert.Equal("applied", r.GetProperty("status").GetString());
        Assert.Equal(502, (int)El(20).Parameters[FakeModel.P("DoorStyleId")].Value!);
        Assert.Equal(1, Model.AppliedOperations);

        // A wall has no style collection; a door and a window cannot share one call.
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(StyleService.Assign, "{\"element_ids\":[10],\"style\":502}"));
        El(21).Parameters[FakeModel.P("WindowStyleId")] = new FakeParameter { Name = "WindowStyleId", ValueType = Com.Generated.ParameterValueType.ParameterValueType_Int, Value = 0 };
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(StyleService.Assign, "{\"element_ids\":[20,21],\"style\":502}"));
    }

    [Fact]
    public void Style_parameters_are_listed()
    {
        var r = Run(StyleService.Parameters, "{\"collection\":\"doorstyles\",\"style\":\"Двупольная распашная\"}");
        Assert.Equal(502, r.GetProperty("style").GetProperty("id").GetInt32());
        Assert.True(r.GetProperty("parameters").EnumerateArray().Any(p => p.GetProperty("sdk_name").GetString() == "CasingWidth" && p.GetProperty("value").GetDouble() == 80));
    }

    [Fact]
    public void A_new_style_is_created_with_a_name_only_and_needs_the_experimental_flag()
    {
        StyleService.CreationEnabled = false;
        try
        {
            const string Args = "{\"collection\":\"ColumnStyles\",\"name\":\"Колонна 300\"";
            Assert.Equal("valid", Run(StyleService.Create, Args + "}").GetProperty("status").GetString());
            Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(StyleService.Create, Args + ",\"dry_run\":false}"));
            Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(StyleService.Create, Args + ",\"based_on\":\"Двупольная распашная\"}"));

            var r = Run(StyleService.Create, Args + ",\"dry_run\":false,\"experimental\":true}");
            Assert.Equal("applied", r.GetProperty("status").GetString());
            Assert.Equal("Колонна 300", Model.Styles["ColumnStyles"].Last().Name);
            Assert.Equal(1, Model.AppliedOperations);
        }
        finally
        {
            StyleService.CreationEnabled = true;
        }

        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(StyleService.Create, "{\"collection\":\"ColumnStyles\",\"name\":\"колонна 300\"}"));
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(StyleService.Create, "{\"collection\":\"DoorStyles\",\"name\":\"Дверь\"}"));
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(StyleService.Create, "{\"collection\":\"WindowStyles\",\"name\":\"Окно\"}"));
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(StyleService.Create, "{\"collection\":\"SystemStyles\",\"name\":\"X\"}"));
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => Run(StyleService.Create, "{\"collection\":\"ElementStyles\",\"name\":\"X\"}"));
    }

    [Fact]
    public void Style_parameters_are_changed_in_one_operation_and_read_back_after_apply()
    {
        foreach (var (index, code) in new[] { (0, 1), (1, 0) })
        {
            Model.Styles["DoorStyles"][index].Parameters[FakeModel.P("Casing")] = new FakeParameter
            {
                Name = "Casing", ParameterType = Com.Generated.ParameterType.ParameterType_AppDefinedEnum, ValueType = Com.Generated.ParameterValueType.ParameterValueType_Int, Value = code,
            };
        }

        const string Style = "{\"collection\":\"DoorStyles\",\"style\":\"Двупольная распашная\"";
        const string Change = ",\"parameters\":[{\"parameter\":\"CasingWidth\",\"value\":90},{\"parameter\":\"Casing\",\"value\":1}]}";
        Assert.Equal("valid", Run(StyleService.SetParameters, Style + Change).GetProperty("status").GetString());
        Assert.Equal(0, Model.AppliedOperations);

        var r = Run(StyleService.SetParameters, Style + ",\"dry_run\":false" + Change);
        Assert.Equal("applied", r.GetProperty("status").GetString());
        Assert.Equal(90.0, (double)Model.Styles["DoorStyles"][1].Parameters[FakeModel.P("CasingWidth")].Value!);
        Assert.Equal(1, Model.AppliedOperations);

        // Items by name through the verified table (Casing counts from 0).
        var byName = Run(StyleService.SetParameters, Style + ",\"dry_run\":false,\"parameters\":[{\"parameter\":\"Casing\",\"value\":\"Изнутри и снаружи\"}]}");
        Assert.Equal(3, (int)Model.Styles["DoorStyles"][1].Parameters[FakeModel.P("Casing")].Value!);
        Assert.Equal("applied", byName.GetProperty("status").GetString());
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(StyleService.SetParameters, Style + ",\"parameters\":[{\"parameter\":\"Casing\",\"value\":\"Сверху\"}]}"));

        // Codes that no style uses, non-positive lengths and unknown parameters are refused before anything is written.
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(StyleService.SetParameters, Style + ",\"parameters\":[{\"parameter\":\"Casing\",\"value\":7}]}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(StyleService.SetParameters, Style + ",\"parameters\":[{\"parameter\":\"CasingWidth\",\"value\":0}]}"));
        Assert.ThrowsCode(ErrorCodes.NotFound, () => Run(StyleService.SetParameters, Style + ",\"parameters\":[{\"parameter\":\"FrameThickness\",\"value\":5}]}"));
    }

    [Fact]
    public void A_failed_style_creation_is_rolled_back()
    {
        Model.StyleCreationWorks = false;
        Assert.ThrowsCode(ErrorCodes.OperationFailed, () => Run(StyleService.Create, "{\"collection\":\"ColumnStyles\",\"name\":\"Новая колонна\",\"dry_run\":false}"));
        Assert.Equal(0, Model.AppliedOperations);
        Assert.Equal(1, Model.RolledBackOperations);
    }
}
