using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Models;

namespace RengaMcp.Bridge.Services;

/// <summary>One validated (or rejected) change of a batch.</summary>
public sealed class PlannedChange
{
    public required int Index { get; init; }

    public int? ElementId { get; init; }

    public string? Target { get; init; }

    public object? Before { get; init; }

    public ConvertedValue? Value { get; init; }

    public bool Reset { get; init; }

    /// <summary>IProperty or IParameter to write.</summary>
    public IComObject? Handle { get; init; }

    public string? ErrorCode { get; init; }

    public string? Message { get; init; }

    public bool IsValid => ErrorCode is null && Handle is not null;

    public static PlannedChange Rejected(int index, int? elementId, string? target, BridgeException ex) =>
        new() { Index = index, ElementId = elementId, Target = target, ErrorCode = ex.Code, Message = ex.Message };
}

/// <summary>
/// Executes validated batches with explicit semantics:
///  * dry_run      — nothing is written; the plan with current values is returned.
///  * atomic       — all changes in ONE operation; any failure rolls back everything
///                   (IOperation.Rollback). Invalid items reject the whole batch up front.
///  * best_effort  — each change in its own operation; failures are rolled back individually
///                   and reported, successful changes are kept (one operation per change).
/// </summary>
public static class BatchWriter
{
    public static WriteResult Execute(RengaSession s, IReadOnlyList<PlannedChange> plan, bool dryRun, string mode, Func<PlannedChange, object?> readAfter)
    {
        if (mode is not ("atomic" or "best_effort"))
        {
            throw BridgeException.InvalidArgument("'mode' must be 'atomic' or 'best_effort'.");
        }

        var notes = new List<string>();
        var invalid = plan.Count(p => !p.IsValid);
        if (dryRun)
        {
            var items = plan.Select(p => Item(p, p.IsValid ? "planned" : "invalid", p.Value?.Display)).ToList();
            notes.Add("Dry run: the model was not changed. Validation covers object existence, property/parameter existence, type, units and enumeration values; Renga may still reject a value on write.");
            return new WriteResult(true, mode, invalid == 0 ? "valid" : "invalid", plan.Count, plan.Count - invalid, invalid, mode == "atomic", items, notes);
        }

        if (mode == "atomic")
        {
            if (invalid > 0)
            {
                var rejected = plan.Select(p => Item(p, p.IsValid ? "not_applied" : "invalid", p.Value?.Display)).ToList();
                notes.Add("Atomic mode: no changes were made because some items are invalid.");
                return new WriteResult(false, mode, "rejected", plan.Count, 0, invalid, true, rejected, notes);
            }

            PlannedChange? failing = null;
            BridgeException? failure = null;
            try
            {
                OperationRunner.Run(s, () =>
                {
                    foreach (var p in plan)
                    {
                        failing = p;
                        Apply(p);
                    }

                    failing = null;
                });
            }
            catch (BridgeException ex) when (ex.Code is not (ErrorCodes.RengaDisconnected or ErrorCodes.OperationInProgress or ErrorCodes.NoProject))
            {
                failure = ex;
            }

            if (failure is not null)
            {
                var items = plan.Select(p => ReferenceEquals(p, failing)
                    ? new BatchItemResult(p.Index, p.ElementId, p.Target, "failed", p.Before, null, failure.Code, failure.Message)
                    : Item(p, "rolled_back", null)).ToList();
                notes.Add("Atomic mode: the operation was rolled back (IOperation.Rollback); the model is unchanged.");
                return new WriteResult(false, mode, "rolled_back", plan.Count, 0, plan.Count, true, items, notes);
            }

            var applied = plan.Select(p => new BatchItemResult(p.Index, p.ElementId, p.Target, "applied", p.Before, SafeRead(readAfter, p), null, null)).ToList();
            notes.Add("Applied in one Renga operation.");
            return new WriteResult(false, mode, "applied", plan.Count, plan.Count, 0, true, applied, notes);
        }

        // best_effort
        var results = new List<BatchItemResult>(plan.Count);
        var ok = 0;
        foreach (var p in plan)
        {
            if (!p.IsValid)
            {
                results.Add(Item(p, "invalid", null));
                continue;
            }

            try
            {
                OperationRunner.Run(s, () => Apply(p));
                ok++;
                results.Add(new BatchItemResult(p.Index, p.ElementId, p.Target, "applied", p.Before, SafeRead(readAfter, p), null, null));
            }
            catch (BridgeException ex) when (ex.Code is not (ErrorCodes.RengaDisconnected or ErrorCodes.NoProject))
            {
                results.Add(new BatchItemResult(p.Index, p.ElementId, p.Target, "failed", p.Before, null, ex.Code, ex.Message));
            }
        }

        notes.Add("Best-effort mode: each change ran in its own Renga operation. Partial success is possible.");
        var failed = plan.Count - ok;
        return new WriteResult(false, mode, failed == 0 ? "applied" : ok == 0 ? "failed" : "partial", plan.Count, ok, failed, false, results, notes);
    }

    private static void Apply(PlannedChange p)
    {
        if (p.Reset)
        {
            p.Handle!.Call(RengaApi.IProperty.ResetValue);
            return;
        }

        p.Handle!.Invoke(p.Value!.Setter, p.Value.Arguments);
    }

    private static object? SafeRead(Func<PlannedChange, object?> readAfter, PlannedChange p)
    {
        try
        {
            return readAfter(p);
        }
        catch (BridgeException ex)
        {
            return new { read_error = ex.Code };
        }
    }

    private static BatchItemResult Item(PlannedChange p, string status, object? after) =>
        new(p.Index, p.ElementId, p.Target, status, p.Before, after, p.ErrorCode, p.Message);
}
