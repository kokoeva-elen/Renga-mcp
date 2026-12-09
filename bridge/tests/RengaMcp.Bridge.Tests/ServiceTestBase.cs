using System.Text.Json;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Protocol;
using RengaMcp.Bridge.Tests.Fakes;

namespace RengaMcp.Bridge.Tests;

/// <summary>Shared fixture: a small model with levels, walls, a door and a room.</summary>
public abstract class ServiceTestBase
{
    protected ServiceTestBase()
    {
        var f = DemoFixtures.Standard();
        Model = f.Model;
        CodeProperty = f.CodeProperty;
        LengthProperty = f.LengthProperty;
        StatusProperty = f.StatusProperty;
        CheckedProperty = f.CheckedProperty;
    }

    protected FakeModel Model { get; }

    protected Guid CodeProperty { get; }

    protected Guid LengthProperty { get; }

    protected Guid StatusProperty { get; }

    protected Guid CheckedProperty { get; }

    protected FakeElement El(int id) => Model.Elements.First(e => e.Id == id);

    protected JsonElement Run(Func<RequestContext, object?> handler, string paramsJson = "{}")
    {
        using var ctx = Model.Context(paramsJson);
        var result = handler(ctx);
        using var doc = JsonDocument.Parse(Json.Serialize(result));
        return doc.RootElement.Clone();
    }

    protected static string Ids(JsonElement array, string property = "id") =>
        string.Join(",", array.EnumerateArray().Select(e => e.GetProperty(property).GetInt32()));
}
