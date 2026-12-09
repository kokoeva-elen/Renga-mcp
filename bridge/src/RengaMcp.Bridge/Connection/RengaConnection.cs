using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Logging;

namespace RengaMcp.Bridge.Connection;

/// <summary>Connection state reported by <c>connection.status</c>.</summary>
public sealed record ConnectionStatus(
    bool PlatformSupported,
    bool Connected,
    int? ProcessId,
    string? ApiVersion,
    IReadOnlyList<RengaInstanceInfo> Instances,
    string? LastError);

/// <summary>Provides the Renga application object for a request.</summary>
public interface IApplicationProvider
{
    /// <summary>
    /// Returns the IApplication wrapper bound to <paramref name="scope"/>. Connects lazily and
    /// reconnects once when the previous connection is dead. Must be called on the worker thread.
    /// </summary>
    IComObject GetApplication(ComScope scope);

    /// <summary>Discovers instances and (optionally) connects. Must be called on the worker thread.</summary>
    ConnectionStatus GetStatus(bool connect);

    /// <summary>Drops the current connection (next call reconnects).</summary>
    void Reset();
}

/// <summary>
/// Connection to a running Renga through the Running Object Table (documented in
/// "Accessing an existing instance via the ROT"). The bridge never starts Renga on its own;
/// launching is available only to the smoke test (<see cref="LaunchNew"/>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RengaConnection : IApplicationProvider
{
    private readonly BridgeOptions options;
    private object? application;
    private RengaInstanceInfo? current;
    private string? lastError;

    public RengaConnection(BridgeOptions options)
    {
        this.options = options;
    }

    public IComObject GetApplication(ComScope scope)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (application is null)
            {
                Connect();
            }

            var wrapper = new DispatchComObject(application!, RengaApi.IApplication.InterfaceName, scope);
            try
            {
                // Cheap liveness probe (documented member IApplication.HasProject).
                wrapper.GetBool(RengaApi.IApplication.HasProject);
                return wrapper;
            }
            catch (BridgeException ex) when (ex.Code == ErrorCodes.RengaDisconnected && attempt == 0)
            {
                Log.Warn("Renga connection lost; reconnecting.");
                Reset();
            }
        }

        throw new BridgeException(ErrorCodes.RengaDisconnected, "Could not re-establish the connection to Renga.");
    }

    public ConnectionStatus GetStatus(bool connect)
    {
        List<RengaInstanceInfo> instances;
        try
        {
            instances = RotDiscovery.Enumerate();
        }
        catch (Exception ex) when (ex is COMException or BridgeException)
        {
            lastError = "Running Object Table is not accessible: " + ex.Message;
            return new ConnectionStatus(true, false, null, null, Array.Empty<RengaInstanceInfo>(), lastError);
        }

        // Try to connect even when no moniker matched the documented format: Connect() falls back to
        // the documented GetActiveObject("Renga.Application.1").
        if (connect && application is null)
        {
            try
            {
                Connect();
            }
            catch (BridgeException ex)
            {
                lastError = ex.Message;
            }
        }

        if (application is not null && current?.ProcessId is int pid && instances.All(i => i.ProcessId != pid))
        {
            // The instance we were attached to is gone.
            Reset();
            lastError = "The Renga instance this bridge was connected to is no longer running.";
        }

        return new ConnectionStatus(true, application is not null, current?.ProcessId, current?.ApiVersion, instances, lastError);
    }

    public void Reset()
    {
        if (application is not null)
        {
            try
            {
                Marshal.ReleaseComObject(application);
            }
            catch (InvalidComObjectException)
            {
                // already detached
            }
        }

        application = null;
        current = null;
    }

    /// <summary>
    /// Starts a new Renga process as a COM local server (documented in "Using Renga as a local
    /// server"). Used only by the smoke test. Renga starts invisible; the caller decides on Visible.
    /// </summary>
    public object LaunchNew()
    {
        var type = Type.GetTypeFromProgID(RengaApi.ApplicationProgId, throwOnError: false)
            ?? throw new BridgeException(ErrorCodes.RengaNotRunning, $"ProgID {RengaApi.ApplicationProgId} is not registered. Is Renga installed?");
        var app = Activator.CreateInstance(type)
            ?? throw new BridgeException(ErrorCodes.RengaNotRunning, "Renga could not be started as a COM local server.");
        Reset();
        application = app;
        current = new RengaInstanceInfo("launched-by-bridge", null, null);
        return app;
    }

    private void Connect()
    {
        List<RengaInstanceInfo> instances;
        try
        {
            instances = RotDiscovery.Enumerate();
        }
        catch (COMException ex)
        {
            throw new BridgeException(ErrorCodes.RengaNotRunning, "Running Object Table is not accessible: " + ex.Message, null, ex);
        }

        RengaInstanceInfo? target = null;
        if (options.PreferredProcessId > 0)
        {
            target = instances.FirstOrDefault(i => i.ProcessId == options.PreferredProcessId)
                ?? throw new BridgeException(ErrorCodes.RengaNotRunning,
                    $"No Renga instance with process id {options.PreferredProcessId} (RENGA_MCP_RENGA_PID) is running.",
                    new { running = instances.Select(i => i.ProcessId).ToArray() });
        }
        else if (instances.Count > 0)
        {
            target = instances[0];
            if (instances.Count > 1)
            {
                Log.Warn($"{instances.Count} Renga instances are running; using pid {target.ProcessId}. Set RENGA_MCP_RENGA_PID to choose.");
            }
        }

        object? app = null;
        if (target is not null)
        {
            app = RotDiscovery.Bind(target.MonikerDisplayName);
        }

        if (app is null && options.PreferredProcessId == 0)
        {
            // Documented alternative: GetActiveObject("Renga.Application.1") returns the first instance.
            app = RotDiscovery.GetActiveByProgId(RengaApi.ApplicationProgId);
            target ??= app is null ? null : new RengaInstanceInfo("progid:" + RengaApi.ApplicationProgId, null, null);
        }

        if (app is null)
        {
            lastError = "Renga is not running (no instance in the Running Object Table).";
            throw new BridgeException(ErrorCodes.RengaNotRunning, "Renga is not running. Start Renga and open a project, then retry.");
        }

        application = app;
        current = target;
        lastError = null;
        Log.Info($"Connected to Renga (pid {target?.ProcessId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}, api {target?.ApiVersion ?? "?"}).");
    }
}

/// <summary>Provider used on non-Windows platforms: every Renga call is unsupported.</summary>
public sealed class UnsupportedPlatformProvider : IApplicationProvider
{
    public IComObject GetApplication(ComScope scope) =>
        throw new BridgeException(ErrorCodes.PlatformNotSupported, "Renga COM API is available only on Windows.");

    public ConnectionStatus GetStatus(bool connect) =>
        new(false, false, null, null, Array.Empty<RengaInstanceInfo>(), "Renga COM API is available only on Windows.");

    public void Reset()
    {
    }
}
