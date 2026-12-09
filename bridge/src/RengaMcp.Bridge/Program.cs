using System.Text.Json;
using RengaMcp.Bridge;
using RengaMcp.Bridge.Connection;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Logging;
using RengaMcp.Bridge.Protocol;
using RengaMcp.Bridge.Services;

Log.MinLevel = Log.ParseLevel(Environment.GetEnvironmentVariable("RENGA_MCP_LOG_LEVEL"));

if (args.Contains("--version"))
{
    Console.Out.WriteLine(ProjectService.BridgeVersion);
    return 0;
}

if (args.Contains("--selftest"))
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Out.WriteLine(Json.Serialize(new { check = "platform", ok = false, error = "The COM self-test requires Windows." }));
        return 2;
    }

    return SelfTest.Run();
}

if (args.Contains("--smoke"))
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Out.WriteLine(Json.Serialize(new { step = "platform", ok = false, error = "The smoke test requires Windows with Renga installed." }));
        return 2;
    }

    return await SmokeTest.RunAsync(args).ConfigureAwait(false);
}

return await BridgeHost.ServeAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), BridgeOptions.FromEnvironment()).ConfigureAwait(false);

namespace RengaMcp.Bridge
{
    /// <summary>Hosts the protocol loop: stdin requests → dispatcher → stdout responses.</summary>
    public static class BridgeHost
    {
        public static IApplicationProvider CreateProvider(BridgeOptions options) =>
            OperatingSystem.IsWindows() ? new RengaConnection(options) : new UnsupportedPlatformProvider();

        public static StaWorker CreateWorker(BridgeOptions options, IApplicationProvider provider) =>
            new(options.MaxQueuedRequests,
                threadInit: () =>
                {
                    if (OperatingSystem.IsWindows())
                    {
                        BusyMessageFilter.Register(options.BusyRetryWindowMs);
                    }
                },
                threadExit: () =>
                {
                    provider.Reset();
                    if (OperatingSystem.IsWindows())
                    {
                        BusyMessageFilter.Revoke();
                    }
                });

        public static async Task<int> ServeAsync(Stream input, Stream output, BridgeOptions options, IApplicationProvider? provider = null)
        {
            provider ??= CreateProvider(options);
            var writer = new ResponseWriter(output, options.MaxResponseBytes);
            using var worker = CreateWorker(options, provider);
            var dispatcher = new Dispatcher(Methods.CreateRegistry(), worker, provider, options, writer.Write);
            var pending = new List<Task>();

            writer.WriteEvent(new
            {
                v = ProtocolInfo.Version,
                @event = "ready",
                bridge_version = ProjectService.BridgeVersion,
                platform_supported = OperatingSystem.IsWindows(),
                pid = Environment.ProcessId,
            });
            Log.Info($"Bridge {ProjectService.BridgeVersion} started (pid {Environment.ProcessId}, windows={OperatingSystem.IsWindows()}).");

            var reader = new BoundedLineReader(input, options.MaxRequestBytes);
            await Task.Run(() =>
            {
                while (true)
                {
                    LineReadResult line;
                    try
                    {
                        line = reader.ReadLine();
                    }
                    catch (IOException ex)
                    {
                        Log.Warn("stdin closed: " + ex.Message);
                        break;
                    }

                    if (line.TooLong)
                    {
                        writer.Write(BridgeResponse.Failure(null, Errors.ErrorCodes.MessageTooLarge,
                            $"Request exceeds the limit of {options.MaxRequestBytes} bytes and was discarded."));
                    }
                    else if (!string.IsNullOrWhiteSpace(line.Line))
                    {
                        var (request, error) = RequestParser.Parse(line.Line);
                        if (error is not null)
                        {
                            writer.Write(error);
                        }
                        else
                        {
                            lock (pending)
                            {
                                pending.RemoveAll(t => t.IsCompleted);
                                pending.Add(dispatcher.HandleAsync(request!));
                            }
                        }
                    }

                    if (line.EndOfStream)
                    {
                        break;
                    }
                }
            }).ConfigureAwait(false);

            Log.Info("Input closed; finishing in-flight requests.");
            Task[] remaining;
            lock (pending)
            {
                remaining = pending.ToArray();
            }

            await Task.WhenAny(Task.WhenAll(remaining), Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
            worker.CompleteAdding();
            worker.Join(TimeSpan.FromSeconds(5));
            Log.Info("Bridge stopped.");
            return 0;
        }
    }

    /// <summary>
    /// Minimal end-to-end smoke test against a real Renga (Windows only):
    /// launch (optional) → connect → status → project info → elements → properties → close.
    /// Usage: RengaMcp.Bridge --smoke [--launch] [--project PATH] [--keep-open]
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static class SmokeTest
    {
        public static async Task<int> RunAsync(string[] args)
        {
            var options = BridgeOptions.FromEnvironment();
            var connection = new RengaConnection(options);
            using var worker = BridgeHost.CreateWorker(options, connection);
            var registry = Methods.CreateRegistry();
            var launch = args.Contains("--launch");
            var keepOpen = args.Contains("--keep-open");
            var projectIdx = Array.IndexOf(args, "--project");
            var projectPath = projectIdx >= 0 && projectIdx + 1 < args.Length ? args[projectIdx + 1] : null;
            var failures = 0;
            int? firstElement = null;

            async Task<JsonElement?> Step(string name, Func<RequestContext, object?> work, string paramsJson = "{}")
            {
                var started = DateTime.UtcNow;
                try
                {
                    var result = await worker.Enqueue(ct =>
                    {
                        using var doc = JsonDocument.Parse(paramsJson);
                        using var ctx = new RequestContext(new Params(doc.RootElement.Clone()), options, connection, ct);
                        return work(ctx);
                    }, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
                    var json = Json.Serialize(result);
                    Console.Out.WriteLine(Json.Serialize(new { step = name, ok = true, duration_ms = (int)(DateTime.UtcNow - started).TotalMilliseconds, result }));
                    using var parsed = JsonDocument.Parse(json);
                    return parsed.RootElement.Clone();
                }
                catch (Exception ex)
                {
                    failures++;
                    var be = Errors.ComErrorMapper.Map(ex, name);
                    Console.Out.WriteLine(Json.Serialize(new { step = name, ok = false, duration_ms = (int)(DateTime.UtcNow - started).TotalMilliseconds, error = new { code = be.Code, message = be.Message, details = be.Details } }));
                    return null;
                }
            }

            if (launch)
            {
                await Step("launch", _ =>
                {
                    var app = connection.LaunchNew();
                    // Renga started by COM is invisible (documented); make it visible for the smoke test.
                    var wrapper = new Com.DispatchComObject(app, Com.Generated.RengaApi.IApplication.InterfaceName, null);
                    Com.ComObjectExtensions.Put(wrapper, Com.Generated.RengaApi.IApplication.Put_Visible, true);
                    return new { launched = true };
                }).ConfigureAwait(false);
            }

            if (projectPath is not null)
            {
                await Step("open_project", ctx =>
                {
                    var code = Com.ComObjectExtensions.GetInt(ctx.Renga.Application, Com.Generated.RengaApi.IApplication.OpenProject, projectPath);
                    return code == 0 ? new { opened = projectPath } : throw new Errors.BridgeException(Errors.ErrorCodes.OperationFailed, "OpenProject returned " + code);
                }).ConfigureAwait(false);
            }

            await Step("connection.status", registry.Get("connection.status").Handler).ConfigureAwait(false);
            await Step("project.info", registry.Get("project.info").Handler).ConfigureAwait(false);
            var list = await Step("elements.list", registry.Get("elements.list").Handler, "{\"limit\":20}").ConfigureAwait(false);
            if (list is { } l && l.TryGetProperty("elements", out var els) && els.GetArrayLength() > 0)
            {
                // Prefer an element placed on a level: exercises ILevelObject, placement and level units.
                var onLevel = els.EnumerateArray().FirstOrDefault(x => x.TryGetProperty("level_id", out var lv) && lv.ValueKind == JsonValueKind.Number);
                firstElement = (onLevel.ValueKind == JsonValueKind.Object ? onLevel : els[0]).GetProperty("id").GetInt32();
            }

            if (firstElement is int fe)
            {
                await Step("elements.properties", registry.Get("elements.properties").Handler, $"{{\"element_ids\":[{fe}]}}").ConfigureAwait(false);
                await Step("elements.parameters", registry.Get("elements.parameters").Handler, $"{{\"element_ids\":[{fe}],\"only_with_value\":true}}").ConfigureAwait(false);
                await Step("elements.quantities", registry.Get("elements.quantities").Handler, $"{{\"element_ids\":[{fe}]}}").ConfigureAwait(false);

                // Checks of points the SDK leaves undocumented; their results go into the report.
                await Step("sdk_probe.guid_format", ctx => SmokeProbes.GuidFormats(ctx, fe)).ConfigureAwait(false);
                await Step("sdk_probe.quantity_table", ctx => SmokeProbes.QuantityTable(ctx, fe)).ConfigureAwait(false);
                await Step("sdk_probe.geometry_and_placement", registry.Get("elements.geometry").Handler, $"{{\"element_id\":{fe}}}").ConfigureAwait(false);
                await Step("sdk_probe.records", SmokeProbes.Records).ConfigureAwait(false);
            }
            else
            {
                Console.Out.WriteLine(Json.Serialize(new { step = "elements.properties", ok = false, skipped = true, reason = "No elements in the model." }));
            }

            // Unit probe: compares a wall's raw WallHeight parameter with its NominalHeight quantity (mm).
            await Step("unit_probe.wall_height", registry.Get("model.snapshot").Handler,
                "{\"types\":[\"Wall\"],\"limit\":1,\"parameters\":[\"WallHeight\"],\"quantities\":[\"NominalHeight\",\"OverallHeight\"]}").ConfigureAwait(false);

            if (launch && !keepOpen)
            {
                await Step("close", ctx =>
                {
                    var app = ctx.Renga.Application;
                    if (ctx.Renga.HasProject)
                    {
                        Com.ComObjectExtensions.GetInt(app, Com.Generated.RengaApi.IApplication.CloseProject, true);
                    }

                    Com.ComObjectExtensions.Call(app, Com.Generated.RengaApi.IApplication.Quit);
                    return new { closed = true };
                }).ConfigureAwait(false);
            }

            worker.CompleteAdding();
            worker.Join(TimeSpan.FromSeconds(10));
            Console.Out.WriteLine(Json.Serialize(new { step = "summary", ok = failures == 0, failures }));
            return failures == 0 ? 0 : 1;
        }
    }

    /// <summary>
    /// COM self-test for diagnostics (Windows): verifies the raw IDispatch invoker on a system COM
    /// object (Scripting.Dictionary), the Running Object Table, and — when Renga is running — an
    /// additional-interface call (ILevelObject.LevelId) through GetInterfaceByName.
    /// Usage: RengaMcp.Bridge --selftest
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static class SelfTest
    {
        private static readonly Guid DictionaryIid = new("42C642C1-97E1-11CF-978F-00A02463E06F"); // IDictionary (scrrun.dll)

        public static int Run()
        {
            var failures = 0;
            void Report(string check, bool ok, object? detail)
            {
                if (!ok)
                {
                    failures++;
                }

                Console.Out.WriteLine(Json.Serialize(new { check, ok, detail }));
            }

            var thread = new Thread(() =>
            {
                // 1. Raw IDispatch on a system object: method with 2 args, propget, propget with arg, propput with arg.
                try
                {
                    var type = Type.GetTypeFromProgID("Scripting.Dictionary", throwOnError: true)!;
                    var dict = Activator.CreateInstance(type)!;
                    Com.RawDispatch.Invoke(dict, DictionaryIid, "Add", Com.DispatchFlags.For(Com.ComInvokeKind.Method), new object?[] { "key", 41 });
                    Com.RawDispatch.Invoke(dict, DictionaryIid, "Item", Com.DispatchFlags.For(Com.ComInvokeKind.PropertyPut), new object?[] { "key", 42 });
                    var count = Com.RawDispatch.Invoke(dict, DictionaryIid, "Count", Com.DispatchFlags.For(Com.ComInvokeKind.PropertyGet), Array.Empty<object?>());
                    var item = Com.RawDispatch.Invoke(dict, DictionaryIid, "Item", Com.DispatchFlags.For(Com.ComInvokeKind.PropertyGet), new object?[] { "key" });
                    var keys = Com.RawDispatch.Invoke(dict, DictionaryIid, "Keys", Com.DispatchFlags.For(Com.ComInvokeKind.Method), Array.Empty<object?>());
                    Report("raw_idispatch", Equals(count, 1) && Equals(item, 42) && keys is object[] { Length: 1 },
                        new { count, item, keys_type = keys?.GetType().Name });
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(dict);
                }
                catch (Exception ex)
                {
                    Report("raw_idispatch", false, ex.GetType().Name + ": " + ex.Message);
                }

                // 2. Message filter registration on an STA thread.
                Report("message_filter", BusyMessageFilter.Register(5000), null);

                // 3. Running Object Table and Renga.
                var options = BridgeOptions.FromEnvironment();
                var connection = new RengaConnection(options);
                var status = connection.GetStatus(connect: true);
                Report("running_object_table", status.LastError is null || status.Instances.Count == 0,
                    new { renga_instances = status.Instances.Select(i => new { i.ProcessId, i.ApiVersion }).ToArray(), status.LastError });
                if (!status.Connected)
                {
                    Report("renga_connection", true, "Renga is not running: Renga checks skipped.");
                }
                else
                {
                    using var scope = new Com.ComScope();
                    try
                    {
                        var app = connection.GetApplication(scope);
                        var hasProject = Com.ComObjectExtensions.GetBool(app, Com.Generated.RengaApi.IApplication.HasProject);
                        var version = Com.ComObjectExtensions.GetString(app, Com.Generated.RengaApi.IApplication.VersionS);
                        Report("renga_application", true, new { version, has_project = hasProject });
                        if (hasProject)
                        {
                            var session = new RengaSession(app, options, CancellationToken.None);
                            int? levelId = null;
                            var checkedObjects = 0;
                            foreach (var id in session.AllObjectIds().Take(500))
                            {
                                var obj = session.TryGetObject(id);
                                var lo = obj?.QueryInterfaceByName(Com.Generated.RengaApi.ILevelObject.InterfaceName);
                                checkedObjects++;
                                if (lo is not null)
                                {
                                    levelId = Com.ComObjectExtensions.GetInt(lo, Com.Generated.RengaApi.ILevelObject.LevelId);
                                    break;
                                }
                            }

                            // Without objects on a level the check cannot run: report it as skipped, not as a failure.
                            Report("additional_interface_call", true,
                                new { checked_objects = checkedObjects, level_id = levelId, skipped = levelId is null, note = levelId is null ? "Skipped: no object placed on a level was found among the first objects (add a wall to the project to run this check)." : null });
                        }

                        // Record call through the vtable (Com/RecordCalls.cs): build a 2D line in memory and read its end point
                        // back. Nothing is added to the model; the vtable slot is checked against the live type information.
                        try
                        {
                            var math = Com.ComObjectExtensions.GetRequiredObject(app, Com.Generated.RengaApi.IApplication.Math);
                            var line = math.InvokeRecord(Com.Generated.RengaApi.IMath.CreateLineSegment2D, new Com.Point2D(0, 0), new Com.Point2D(1000, 500)) as Com.IComObject;
                            var end = line is null ? (Com.Point2D?)null : Com.ComObjectExtensions.GetRecord<Com.Point2D>(line, Com.Generated.RengaApi.ICurve2D.GetEndPoint);
                            Report("record_call", end is { X: 1000, Y: 500 }, new { end, note = "IMath.CreateLineSegment2D(Point2D, Point2D) → ICurve2D.GetEndPoint" });
                        }
                        catch (Exception ex)
                        {
                            var be = ex as Errors.BridgeException ?? Errors.ComErrorMapper.Map(ex, "selftest record_call");
                            Report("record_call", false, new { be.Code, be.Message, be.Details });
                        }

                        // Undo history API (read-only): IModel.Id (GUID record) → IProject.GetUndoStack → HasUndo.
                        if (hasProject)
                        {
                            try
                            {
                                var project = Com.ComObjectExtensions.GetRequiredObject(app, Com.Generated.RengaApi.IApplication.Project);
                                var model = Com.ComObjectExtensions.GetRequiredObject(project, Com.Generated.RengaApi.IProject.Model);
                                var modelId = Com.ComObjectExtensions.GetRecord<Guid>(model, Com.Generated.RengaApi.IModel.Id);
                                var stack = project.InvokeRecord(Com.Generated.RengaApi.IProject.GetUndoStack, modelId) as Com.IComObject;
                                var hasUndo = stack is null ? (bool?)null : Com.ComObjectExtensions.GetBool(stack, Com.Generated.RengaApi.IUndoStack.HasUndo);
                                Report("undo_api", stack is not null, new { model_id = modelId, has_undo = hasUndo, note = "IModel.Id → IProject.GetUndoStack → IUndoStack.HasUndo (read-only)" });
                            }
                            catch (Exception ex)
                            {
                                var be = ex as Errors.BridgeException ?? Errors.ComErrorMapper.Map(ex, "selftest undo_api");
                                Report("undo_api", false, new { be.Code, be.Message, be.Details });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        var be = Errors.ComErrorMapper.Map(ex, "selftest");
                        Report("renga_application", false, new { be.Code, be.Message, be.Details });
                    }
                    finally
                    {
                        connection.Reset();
                    }
                }

                BusyMessageFilter.Revoke();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Console.Out.WriteLine(Json.Serialize(new { check = "summary", ok = failures == 0, failures }));
            return failures == 0 ? 0 : 1;
        }
    }
}
