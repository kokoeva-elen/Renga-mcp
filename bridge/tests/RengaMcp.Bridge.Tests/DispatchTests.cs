using System.Collections.Concurrent;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Protocol;
using RengaMcp.Bridge.Tests.Fakes;

namespace RengaMcp.Bridge.Tests;

public sealed class DispatchTests
{
    private static (Dispatcher Dispatcher, ConcurrentQueue<BridgeResponse> Responses, StaWorker Worker) Create(MethodRegistry registry, int capacity = 4)
    {
        var responses = new ConcurrentQueue<BridgeResponse>();
        var worker = new StaWorker(capacity);
        var model = new FakeModel();
        var dispatcher = new Dispatcher(registry, worker, model.Provider(), new BridgeOptions(), responses.Enqueue);
        return (dispatcher, responses, worker);
    }

    private static BridgeRequest Req(string method, int? timeoutMs = null, string id = "1")
    {
        var (r, _) = RequestParser.Parse($"{{\"v\":1,\"id\":\"{id}\",\"method\":\"{method}\"{(timeoutMs is null ? string.Empty : ",\"timeout_ms\":" + timeoutMs)}}}");
        return r!;
    }

    [Fact]
    public async Task Unknown_method_returns_error()
    {
        var (d, responses, w) = Create(new MethodRegistry());
        using (w)
        {
            await d.HandleAsync(Req("no.such"));
            Assert.True(responses.TryDequeue(out var r));
            Assert.Equal(ErrorCodes.UnknownMethod, r!.Error!.Code);
        }
    }

    [Fact]
    public async Task Handler_exception_is_mapped_to_error_response()
    {
        var registry = new MethodRegistry().Read("t.fail", _ => throw BridgeException.NotFound("nope"));
        var (d, responses, w) = Create(registry);
        using (w)
        {
            await d.HandleAsync(Req("t.fail"));
            Assert.True(responses.TryDequeue(out var r));
            Assert.False(r!.Ok);
            Assert.Equal(ErrorCodes.NotFound, r.Error!.Code);
        }
    }

    [Fact]
    public async Task Unexpected_exception_becomes_internal_error()
    {
        var registry = new MethodRegistry().Read("t.crash", _ => throw new InvalidOperationException("boom"));
        var (d, responses, w) = Create(registry);
        using (w)
        {
            await d.HandleAsync(Req("t.crash"));
            responses.TryDequeue(out var r);
            Assert.Equal(ErrorCodes.Internal, r!.Error!.Code);
        }
    }

    [Fact]
    public async Task Blocking_call_times_out_with_exactly_one_response()
    {
        using var release = new ManualResetEventSlim(false);
        var registry = new MethodRegistry().Write("t.block", _ =>
        {
            release.Wait(TimeSpan.FromSeconds(10)); // simulates a hung COM call that ignores cancellation
            return "late";
        });
        var (d, responses, w) = Create(registry);
        using (w)
        {
            await d.HandleAsync(Req("t.block", 200));
            Assert.Equal(1, responses.Count);
            responses.TryDequeue(out var r);
            Assert.Equal(ErrorCodes.Timeout, r!.Error!.Code);
            Assert.Contains("may or may not have been applied", r.Error.Message);
            release.Set();
            await Task.Delay(200);
            Assert.Equal(0, responses.Count); // late completion is discarded
        }
    }

    [Fact]
    public async Task Cooperative_cancellation_reports_timeout()
    {
        var registry = new MethodRegistry().Read("t.loop", ctx =>
        {
            while (true)
            {
                ctx.Cancellation.ThrowIfCancellationRequested();
                Thread.Sleep(10);
            }
        });
        var (d, responses, w) = Create(registry);
        using (w)
        {
            await d.HandleAsync(Req("t.loop", 150));
            responses.TryDequeue(out var r);
            Assert.Equal(ErrorCodes.Timeout, r!.Error!.Code);
        }
    }

    [Fact]
    public async Task Requests_run_sequentially_on_one_thread()
    {
        var threads = new ConcurrentBag<int>();
        var concurrent = 0;
        var maxConcurrent = 0;
        var registry = new MethodRegistry().Read("t.work", _ =>
        {
            var now = Interlocked.Increment(ref concurrent);
            maxConcurrent = Math.Max(maxConcurrent, now);
            threads.Add(Environment.CurrentManagedThreadId);
            Thread.Sleep(20);
            Interlocked.Decrement(ref concurrent);
            return null;
        });
        var (d, responses, w) = Create(registry, capacity: 8);
        using (w)
        {
            await Task.WhenAll(Enumerable.Range(0, 5).Select(i => d.HandleAsync(Req("t.work", null, i.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
            Assert.Equal(5, responses.Count);
            Assert.Equal(1, maxConcurrent);
            Assert.Equal(1, threads.Distinct().Count());
        }
    }

    [Fact]
    public async Task Full_queue_returns_bridge_busy()
    {
        using var release = new ManualResetEventSlim(false);
        var registry = new MethodRegistry().Read("t.block", _ =>
        {
            release.Wait(TimeSpan.FromSeconds(5));
            return null;
        });
        var (d, responses, w) = Create(registry, capacity: 1);
        using (w)
        {
            var first = d.HandleAsync(Req("t.block", 5000, "a")); // running
            await Task.Delay(100);
            var second = d.HandleAsync(Req("t.block", 5000, "b")); // queued (capacity 1)
            await d.HandleAsync(Req("t.block", 5000, "c")); // rejected
            Assert.True(responses.Any(r => r.Id == "c" && r.Error!.Code == ErrorCodes.BridgeBusy));
            release.Set();
            await Task.WhenAll(first, second);
        }
    }

    [Fact]
    public async Task Request_expired_in_queue_is_not_executed()
    {
        using var release = new ManualResetEventSlim(false);
        var executed = 0;
        var registry = new MethodRegistry()
            .Read("t.block", _ =>
            {
                release.Wait(TimeSpan.FromSeconds(5));
                return null;
            })
            .Read("t.count", _ =>
            {
                Interlocked.Increment(ref executed);
                return null;
            });
        var (d, responses, w) = Create(registry, capacity: 4);
        using (w)
        {
            var blocker = d.HandleAsync(Req("t.block", 3000, "a"));
            await Task.Delay(50);
            var queued = d.HandleAsync(Req("t.count", 100, "b"));
            await queued; // times out while waiting
            release.Set();
            await blocker;
            await Task.Delay(100);
            Assert.Equal(0, executed);
            Assert.True(responses.Any(r => r.Id == "b" && r.Error!.Code == ErrorCodes.Timeout));
        }
    }
}
