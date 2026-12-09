using System.Text.Json;
using System.Text.Json.Nodes;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Protocol;

namespace RengaMcp.Bridge.Dispatch;

/// <summary>Metadata and handler of one bridge method.</summary>
/// <param name="Name">Method name, e.g. "elements.list".</param>
/// <param name="IsWrite">True when the method may modify the Renga model or project file.</param>
/// <param name="Handler">Handler executed on the worker thread.</param>
public sealed record MethodDescriptor(string Name, bool IsWrite, Func<RequestContext, object?> Handler);

/// <summary>
/// Fixed allow-list of operations the bridge can perform. There is deliberately no
/// method that executes code or scripts supplied by the client.
/// </summary>
public sealed class MethodRegistry
{
    private readonly Dictionary<string, MethodDescriptor> methods = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Names => methods.Keys;

    public MethodRegistry Read(string name, Func<RequestContext, object?> handler) => Add(new MethodDescriptor(name, false, handler));

    /// <summary>
    /// Registers a model-changing method. Its result gets an <c>undo</c> section describing how the applied
    /// operations were recorded in Renga's undo history (OperationRunner), so the client never guesses.
    /// </summary>
    public MethodRegistry Write(string name, Func<RequestContext, object?> handler) =>
        Add(new MethodDescriptor(name, true, ctx => AttachUndo(ctx, handler(ctx))));

    public MethodDescriptor Get(string name) =>
        methods.TryGetValue(name, out var d)
            ? d
            : throw new BridgeException(ErrorCodes.UnknownMethod, $"Unknown bridge method '{name}'.", new { method = name });

    private static object? AttachUndo(RequestContext ctx, object? result)
    {
        var operations = ctx.SessionIfCreated?.Operations;
        if (operations is null || operations.Count == 0 || JsonSerializer.SerializeToNode(result, Json.Options) is not JsonObject node)
        {
            return result;
        }

        var recorded = operations.All(o => o.UndoHistory && o.HasUndoAfterApply != false);
        node["undo"] = JsonSerializer.SerializeToNode(
            new
            {
                recorded_in_renga_undo = recorded,
                operations = operations.Count,
                details = operations,
                note = recorded
                    ? operations.Count == 1
                        ? "The change is one step in Renga's undo history: Ctrl+Z (or the Undo button) in Renga reverts it."
                        : $"The changes are {operations.Count} steps in Renga's undo history."
                    : "The change is NOT in Renga's undo history: Ctrl+Z will not revert it. Undo it with another change (see the change journal) or reopen the saved project.",
            },
            Json.Options);
        return node;
    }

    private MethodRegistry Add(MethodDescriptor descriptor)
    {
        if (!methods.TryAdd(descriptor.Name, descriptor))
        {
            throw new InvalidOperationException("Duplicate method " + descriptor.Name);
        }

        return this;
    }
}
