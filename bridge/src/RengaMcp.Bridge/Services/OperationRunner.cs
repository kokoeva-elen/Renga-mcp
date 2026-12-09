using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Logging;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Runs model changes inside IOperation (IProject.CreateOperationWithUndo(IModel.Id) → Start → Apply / Rollback),
/// as required by the Renga API: objects can be modified only between Start() and Apply(). Rollback discards
/// changes made since Start, and a new operation cannot be started while another one is active. Only operations
/// created WITH undo history become an undo step (SDK samples; on Renga 9.3 a plain CreateOperation left the
/// Undo button disabled).
/// </summary>
public static class OperationRunner
{
    public static void EnsureNoActiveOperation(RengaSession s)
    {
        if (s.Project.GetBool(RengaApi.IProject.HasActiveOperation))
        {
            throw new BridgeException(ErrorCodes.OperationInProgress,
                "Renga has an active editing operation (e.g. the user is editing the model). Finish it in Renga and retry.");
        }
    }

    /// <summary>
    /// Executes <paramref name="change"/> inside one operation. When it throws, the operation is
    /// rolled back and the exception is rethrown. Cancellation is NOT checked inside: once an
    /// operation has started it is always either applied or rolled back.
    /// </summary>
    public static void Run(RengaSession s, Action change)
    {
        s.Check();
        EnsureNoActiveOperation(s);
        var (op, modelId, fallbackReason) = CreateOperation(s);
        op.Call(RengaApi.IOperation.Start);
        try
        {
            change();
            op.Call(RengaApi.IOperation.Apply);
            s.Operations.Add(new UndoReport(
                modelId is not null,
                modelId is Guid g ? HasUndo(s, g) : null,
                modelId is not null ? "IProject.CreateOperationWithUndo(IModel.Id)" : "IProject.CreateOperation",
                fallbackReason));
        }
        catch
        {
            TryRollback(op);
            throw;
        }
        finally
        {
            // The object collection is a snapshot: re-read it after the change (applied or rolled back).
            s.InvalidateModelCache();
        }
    }

    /// <summary>
    /// "Try it in Renga" (preview): runs <paramref name="change"/> inside an operation, lets it inspect the result and
    /// ALWAYS rolls the operation back, so the model is unchanged. Unlike dry_run, Renga itself executes the change.
    /// </summary>
    public static void RunPreview(RengaSession s, Action change)
    {
        s.Check();
        EnsureNoActiveOperation(s);
        var op = s.Project.GetRequiredObject(RengaApi.IProject.CreateOperation);
        op.Call(RengaApi.IOperation.Start);
        try
        {
            change();
        }
        finally
        {
            TryRollback(op);
            s.InvalidateModelCache();
        }
    }

    /// <summary>
    /// Creates the operation with undo history, as the Renga SDK 2.50 samples do
    /// (<c>Project.CreateOperationWithUndo(model.Id)</c>). Verified on Renga 9.3: an operation from plain
    /// IProject.CreateOperation is applied but leaves the Undo button disabled. When the undo variant is not
    /// available the plain operation is used and the result says that Ctrl+Z will not undo the change.
    /// </summary>
    private static (IComObject Operation, Guid? ModelId, string? FallbackReason) CreateOperation(RengaSession s)
    {
        try
        {
            var modelId = s.Model.GetRecord<Guid>(RengaApi.IModel.Id);
            if (s.Project.InvokeRecord(RengaApi.IProject.CreateOperationWithUndo, modelId) is IComObject withUndo)
            {
                return (withUndo, modelId, null);
            }

            return (s.Project.GetRequiredObject(RengaApi.IProject.CreateOperation), null, "IProject.CreateOperationWithUndo returned no operation.");
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.ApiMismatch or ErrorCodes.NotSupported or ErrorCodes.TypeMismatch)
        {
            Log.Error("Operation with undo history unavailable, using IProject.CreateOperation: " + ex.Code + " " + ex.Message);
            return (s.Project.GetRequiredObject(RengaApi.IProject.CreateOperation), null, ex.Message);
        }
    }

    private static bool? HasUndo(RengaSession s, Guid modelId)
    {
        try
        {
            var stack = s.Project.InvokeRecord(RengaApi.IProject.GetUndoStack, modelId) as IComObject;
            return stack?.GetBool(RengaApi.IUndoStack.HasUndo);
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.ApiMismatch or ErrorCodes.NotSupported or ErrorCodes.TypeMismatch)
        {
            Log.Debug("IUndoStack.HasUndo not readable: " + ex.Message);
            return null;
        }
    }

    private static void TryRollback(IComObject op)
    {
        try
        {
            op.Call(RengaApi.IOperation.Rollback);
            Log.Info("Operation rolled back.");
        }
        catch (BridgeException ex)
        {
            Log.Error("Rollback failed: " + ex.Code + " " + ex.Message);
        }
    }
}

/// <summary>How one applied operation was recorded for undo in Renga.</summary>
/// <param name="UndoHistory">True when the operation was created with IProject.CreateOperationWithUndo.</param>
/// <param name="HasUndoAfterApply">IUndoStack.HasUndo right after Apply, or null when not readable.</param>
/// <param name="Method">API used to create the operation.</param>
/// <param name="FallbackReason">Why the undo variant was not used, or null.</param>
public sealed record UndoReport(bool UndoHistory, bool? HasUndoAfterApply, string Method, string? FallbackReason);
