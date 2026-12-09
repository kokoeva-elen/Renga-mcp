using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Tests.Fakes;

namespace RengaMcp.Bridge.Tests;

/// <summary>Standard fake project used by unit tests and by the TEST-ONLY "--serve-fake" mode.</summary>
public static class DemoFixtures
{
    public sealed record Fixture(FakeModel Model, Guid CodeProperty, Guid LengthProperty, Guid StatusProperty, Guid CheckedProperty);

    public static Fixture Standard()
    {
        var model = new FakeModel();
        model.Add(new FakeElement { Id = 1, Type = "Level", Name = "Этаж 1", Elevation = 0 });
        model.Add(new FakeElement { Id = 2, Type = "Level", Name = "Этаж 2", Elevation = 3300 });

        var wall1 = model.Add(new FakeElement { Id = 10, Type = "Wall", Name = "Стена", LevelId = 1, Mark = "НС-1", MaterialId = 5 });
        wall1.Parameters[FakeModel.P("WallHeight")] = new FakeParameter
        {
            Name = "WallHeight", Text = "Высота", ParameterType = ParameterType.ParameterType_Length, Value = 3000.0,
        };
        wall1.Parameters[FakeModel.P("WallThickness")] = new FakeParameter
        {
            Name = "WallThickness", Text = "Толщина", ParameterType = ParameterType.ParameterType_Length, Value = 250.0, ReadOnly = true,
        };
        wall1.Quantities[FakeModel.Q("NetVolume")] = (QuantityType.QuantityType_Volume, 1.25);
        wall1.Quantities[FakeModel.Q("NominalHeight")] = (QuantityType.QuantityType_Length, 3000.0);
        wall1.Quantities[FakeModel.Q("NetMass")] = (QuantityType.QuantityType_Mass, null);

        var wall2 = model.Add(new FakeElement { Id = 11, Type = "Wall", Name = "Стена", LevelId = 2, Mark = "НС-2", Dependents = new[] { 21 } });
        wall2.Quantities[FakeModel.Q("NetVolume")] = (QuantityType.QuantityType_Volume, 2.0);

        model.Add(new FakeElement { Id = 20, Type = "Door", Name = "Дверь", LevelId = 1, Mark = "Д-1" });
        model.Add(new FakeElement { Id = 21, Type = "Window", Name = "Окно", LevelId = 2 });
        model.Styles["DoorStyles"] = new() { FakeStyle.Make(501, "Однопольная распашная (глухое)", ("CasingWidth", 70)) };
        model.Styles["WindowStyles"] = new() { FakeStyle.Make(601, "Двустворчатое", ("FrameThickness", 60)) };
        model.Styles["ColumnStyles"] = new() { FakeStyle.Make(701, "Колонна 400x400", ("ColumnHeight", 3000)) };
        var room = model.Add(new FakeElement { Id = 30, Type = "Room", Name = "Помещение", LevelId = 1 });
        room.Quantities[FakeModel.Q("NetFloorArea")] = (QuantityType.QuantityType_Area, 15.5);
        model.Add(new FakeElement { Id = 40, Type = "Axis", Name = "Ось 1" });

        model.Materials[5] = ("Бетон B25", 2400);

        var codeProperty = model.RegisterProperty("Код", PropertyType.PropertyType_String, "Wall", "Door");
        var lengthProperty = model.RegisterProperty("Длина проектная", PropertyType.PropertyType_Length, "Wall");
        var statusProperty = model.RegisterProperty("Статус", PropertyType.PropertyType_Enumeration, "Wall");
        model.PropertyDefinitions[statusProperty].EnumItems = new[] { "Проект", "Утверждено" };
        var checkedProperty = model.RegisterProperty("Проверено", PropertyType.PropertyType_Logical, "Wall");
        wall1.Properties[codeProperty] = new FakeProperty { Type = PropertyType.PropertyType_String, Value = "W-01" };
        wall1.Properties[lengthProperty] = new FakeProperty { Type = PropertyType.PropertyType_Length, Value = 6000.0 };
        wall1.Properties[checkedProperty] = new FakeProperty { Type = PropertyType.PropertyType_Logical, Value = (int)Logical.Logical_True };
        return new Fixture(model, codeProperty, lengthProperty, statusProperty, checkedProperty);
    }
}
