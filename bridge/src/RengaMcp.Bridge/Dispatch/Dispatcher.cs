using System.Diagnostics;
using RengaMcp.Bridge.Connection;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Logging;
using RengaMcp.Bridge.Protocol;

namespace RengaMcp.Bridge.Dispatch;

/// <summary>
/// Routes requests to method handlers on the worker thread and guarantees exactly one
/// response per request, including when a COM call hangs past the timeout.
/// </summary>
public sealed class Dispatcher
{
    /// <summary>Extra time given to a cooperative handler to stop after its deadline.</summary>
    public static readonly TimeSpan HardTimeoutGrace = TimeSpan.FromMilliseconds(750);

    private readonly MethodRegistry registry;
    private readonly StaWorker worker;
    private readonly IApplicationProvider provider;
    private readonly BridgeOptions options;
    private readonly Action<BridgeResponse> respond;
    private int inFlight;

    public Dispatcher(MethodRegistry registry, StaWorker worker, IApplicationProvider provider, BridgeOptions options, Action<BridgeResponse> respond)
    {
        this.registry = registry;
        this.worker = worker;
        this.provider = provider;
        this.options = options;
        this.respond = respond;
    }

    public int InFlight => Volatile.Read(ref inFlight);

    /// <summary>Starts handling a request; returns a task that completes after the response was written.</summary>
    public Task HandleAsync(BridgeRequest request)
    {
        MethodDescriptor method;
        try
        {
            method = registry.Get(request.Method);
        }
        catch (BridgeException ex)
        {
            respond(BridgeResponse.Failure(request.Id, ex.Code, ex.Message, ex.Details));
            return Task.CompletedTask;
        }

        var timeout = TimeSpan.FromMilliseconds(request.TimeoutMs ?? options.DefaultTimeoutMs);
        var sw = Stopwatch.StartNew();
        Task<object?> work;
        try
        {
            work = worker.Enqueue(ct =>
            {
                using var ctx = new RequestContext(new Params(request.Params), options, provider, ct);
                return method.Handler(ctx);
            }, timeout);
        }
        catch (BridgeException ex)
        {
            respond(BridgeResponse.Failure(request.Id, ex.Code, ex.Message, ex.Details));
            return Task.CompletedTask;
        }

        Interlocked.Increment(ref inFlight);
        return CompleteAsync(request, method, work, timeout, sw);
    }

    private async Task CompleteAsync(BridgeRequest request, MethodDescriptor method, Task<object?> work, TimeSpan timeout, Stopwatch sw)
    {
        try
        {
            var finished = await Task.WhenAny(work, Task.Delay(timeout + HardTimeoutGrace)).ConfigureAwait(false);
            if (finished != work)
            {
                Log.Warn($"Request {request.Id} ({request.Method}) exceeded {timeout.TotalMilliseconds:F0} ms; a Renga call is still blocked.");
                respond(BridgeResponse.Failure(request.Id, ErrorCodes.Timeout,
                    $"Renga did not answer within {timeout.TotalMilliseconds:F0} ms. The call may still be running inside Renga" +
                    (method.IsWrite ? "; the change may or may not have been applied — check the model before retrying." : "."),
                    new { method = request.Method, timeout_ms = (int)timeout.TotalMilliseconds, write = method.IsWrite }));
                _ = work.ContinueWith(t => Log.Info($"Late completion of timed-out request {request.Id}: {t.Status}"), TaskScheduler.Default);
                return;
            }

            try
            {
                var result = await work.ConfigureAwait(false);
                respond(BridgeResponse.Success(request.Id, result, sw.ElapsedMilliseconds));
            }
            catch (BridgeException ex)
            {
                if (ex.Code == ErrorCodes.RengaDisconnected)
                {
                    await ResetOnWorkerAsync().ConfigureAwait(false);
                }

                Log.Debug($"Request {request.Id} ({request.Method}) failed: {ex.Code} {ex.Message}");
                respond(BridgeResponse.Failure(request.Id, ex.Code, ex.Message, ex.Details));
            }
            catch (Exception ex)
            {
                var mapped = ComErrorMapper.Map(ex, request.Method);
                Log.Error($"Request {request.Id} ({request.Method}) crashed: {ex}");
                respond(BridgeResponse.Failure(request.Id, mapped.Code, mapped.Message, mapped.Details));
            }
        }
        finally
        {
            Interlocked.Decrement(ref inFlight);
        }
    }

    private async Task ResetOnWorkerAsync()
    {
        try
        {
            await worker.Enqueue(_ =>
            {
                provider.Reset();
                return null;
            }, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (BridgeException ex)
        {
            Log.Debug("Connection reset was not queued: " + ex.Message);
        }
    }
}
