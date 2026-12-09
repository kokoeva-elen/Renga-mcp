using System.Text.Json;
using RengaMcp.Bridge.Protocol;
using RengaMcp.Bridge.Services;
using A = RengaMcp.Bridge.Com.Generated.RengaApi;

namespace RengaMcp.Bridge.Tests;

/// <summary>
/// Undo history: Renga 9.3 records an undo step only for operations created with
/// IProject.CreateOperationWithUndo(IModel.Id), as in the SDK 2.50 samples (verified on 2026-10-19: a wall created
/// through IProject.CreateOperation could not be undone, the Undo button stayed disabled).
/// </summary>
public sealed class UndoTests : ServiceTestBase
{
    private JsonElement RunWrite(string method, string paramsJson)
    {
        var registry = Methods.CreateRegistry();
        using var ctx = Model.Context(paramsJson);
        var result = registry.Get(method).Handler(ctx);
        using var doc = JsonDocument.Parse(Json.Serialize(result));
        return doc.RootElement.Clone();
    }

    [Fact]
    public void Changes_use_operations_with_undo_history_and_report_it()
    {
        var r = RunWrite("elements.create", "{\"dry_run\":false,\"type\":\"Wall\",\"host_object_id\":1,\"baseline\":{\"start\":{\"x\":0,\"y\":0},\"end\":{\"x\":6000,\"y\":0}}}");
        Assert.Equal("applied", r.GetProperty("status").GetString());
        Assert.Equal(1, Model.UndoSteps);
        var undo = r.GetProperty("undo");
        Assert.True(undo.GetProperty("recorded_in_renga_undo").GetBoolean());
        Assert.Equal("IProject.CreateOperationWithUndo(IModel.Id)", undo.GetProperty("details")[0].GetProperty("method").GetString());
        Assert.True(undo.GetProperty("details")[0].GetProperty("has_undo_after_apply").GetBoolean());
    }

    [Fact]
    public void Without_the_undo_api_the_change_is_applied_and_reported_as_not_undoable()
    {
        Model.SupportsUndoOperations = false;
        var r = RunWrite("elements.delete", "{\"dry_run\":false,\"element_ids\":[20]}");
        Assert.Equal("applied", r.GetProperty("status").GetString());
        Assert.Equal(0, Model.UndoSteps);
        var undo = r.GetProperty("undo");
        Assert.False(undo.GetProperty("recorded_in_renga_undo").GetBoolean());
        Assert.Contains("NOT", undo.GetProperty("note").GetString()!);
    }

    [Fact]
    public void Dry_runs_and_reads_have_no_undo_section()
    {
        var dry = RunWrite("elements.delete", "{\"element_ids\":[20]}");
        Assert.False(dry.TryGetProperty("undo", out _));
        Assert.Equal(0, Model.AppliedOperations);
        Assert.True(Com.RecordCalls.Whitelist.ContainsKey(A.IProject.CreateOperationWithUndo));
    }
}
