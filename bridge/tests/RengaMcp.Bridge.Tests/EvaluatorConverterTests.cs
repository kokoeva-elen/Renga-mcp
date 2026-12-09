using System.Text.Json;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Services;

namespace RengaMcp.Bridge.Tests;

public sealed class EvaluatorConverterTests
{
    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Fact]
    public void Existence_and_emptiness_operators()
    {
        Assert.True(ConditionEvaluator.Evaluate("exists", true, null, null));
        Assert.False(ConditionEvaluator.Evaluate("exists", false, null, null));
        Assert.True(ConditionEvaluator.Evaluate("not_exists", false, null, null));
        Assert.True(ConditionEvaluator.Evaluate("empty", true, "  ", null));
        Assert.True(ConditionEvaluator.Evaluate("empty", false, null, null));
        Assert.True(ConditionEvaluator.Evaluate("not_empty", true, "x", null));
        Assert.False(ConditionEvaluator.Evaluate("not_empty", true, null, null));
    }

    [Fact]
    public void String_operators_are_case_insensitive_by_default()
    {
        Assert.True(ConditionEvaluator.Evaluate("equals", true, "Стена", J("\"стена\"")));
        Assert.False(ConditionEvaluator.Evaluate("equals", true, "Стена", J("\"стена\""), caseSensitive: true));
        Assert.True(ConditionEvaluator.Evaluate("contains", true, "Наружная стена", J("\"СТЕНА\"")));
        Assert.True(ConditionEvaluator.Evaluate("starts_with", true, "НС-01", J("\"нс\"")));
        Assert.True(ConditionEvaluator.Evaluate("ends_with", true, "НС-01", J("\"01\"")));
        Assert.True(ConditionEvaluator.Evaluate("regex", true, "НС-01", J("\"^нс-\\\\d+$\"")));
        Assert.True(ConditionEvaluator.Evaluate("in", true, "B", J("[\"a\",\"b\"]")));
    }

    [Fact]
    public void Numeric_operators_and_tolerance()
    {
        Assert.True(ConditionEvaluator.Evaluate("equals", true, 0.1 + 0.2, J("0.3")));
        Assert.True(ConditionEvaluator.Evaluate("gt", true, 3000.0, J("2999")));
        Assert.True(ConditionEvaluator.Evaluate("lte", true, 5, J("5")));
        Assert.False(ConditionEvaluator.Evaluate("lt", true, "abc", J("5")));
        Assert.True(ConditionEvaluator.Evaluate("equals", true, 12.0, J("\"12\"")));
    }

    [Fact]
    public void Missing_values_fail_positive_and_pass_negative_comparisons()
    {
        Assert.False(ConditionEvaluator.Evaluate("equals", false, null, J("\"x\"")));
        Assert.True(ConditionEvaluator.Evaluate("not_equals", false, null, J("\"x\"")));
        Assert.True(ConditionEvaluator.Evaluate("not_contains", true, null, J("\"x\"")));
    }

    [Fact]
    public void Operator_errors()
    {
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => ConditionEvaluator.Evaluate("equals", true, "x", null));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => ConditionEvaluator.Evaluate("gt", true, 1, J("\"a\"")));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => ConditionEvaluator.Evaluate("in", true, 1, J("1")));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => ConditionEvaluator.Evaluate("regex", true, "a", J("\"(\"")));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => ConditionEvaluator.Evaluate("bogus", true, "a", J("1")));
    }

    [Fact]
    public void Converter_passes_documented_units_to_renga()
    {
        var length = PropertyValueConverter.ForProperty(PropertyType.PropertyType_Length, J("3000"), null);
        Assert.Equal(RengaApi.IProperty.SetLengthValue, length.Setter);
        Assert.Equal(3000.0, (double)length.Arguments[0]!);
        Assert.Equal((int)LengthUnit.LengthUnit_Millimeters, (int)length.Arguments[1]!);
        var area = PropertyValueConverter.ForProperty(PropertyType.PropertyType_Area, J("12.5"), null);
        Assert.Equal((int)AreaUnit.AreaUnit_Meters2, (int)area.Arguments[1]!);
        var angle = PropertyValueConverter.ForProperty(PropertyType.PropertyType_Angle, J("90"), null);
        Assert.Equal((int)AngleUnit.AngleUnit_Degrees, (int)angle.Arguments[1]!);
        var logical = PropertyValueConverter.ForProperty(PropertyType.PropertyType_Logical, J("\"indeterminate\""), null);
        Assert.Equal((int)Logical.Logical_Indeterminate, (int)logical.Arguments[0]!);
    }

    [Fact]
    public void Converter_validates_types_and_enumerations()
    {
        Assert.ThrowsCode(ErrorCodes.TypeMismatch, () => PropertyValueConverter.ForProperty(PropertyType.PropertyType_String, J("5"), null));
        Assert.ThrowsCode(ErrorCodes.TypeMismatch, () => PropertyValueConverter.ForProperty(PropertyType.PropertyType_Integer, J("1.5"), null));
        Assert.ThrowsCode(ErrorCodes.TypeMismatch, () => PropertyValueConverter.ForProperty(PropertyType.PropertyType_Boolean, J("\"yes\""), null));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => PropertyValueConverter.ForProperty(PropertyType.PropertyType_Volume, J("-1"), null));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => PropertyValueConverter.ForProperty(PropertyType.PropertyType_Enumeration, J("\"Z\""), new[] { "A", "B" }));
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => PropertyValueConverter.ForProperty(PropertyType.PropertyType_Undefined, J("1"), null));
        var ok = PropertyValueConverter.ForProperty(PropertyType.PropertyType_Enumeration, J("\"B\""), new[] { "A", "B" });
        Assert.Equal("B", ok.Display);
        Assert.ThrowsCode(ErrorCodes.TypeMismatch, () => PropertyValueConverter.ForParameter(ParameterValueType.ParameterValueType_Int, J("\"x\"")));
    }
}
