using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RengaMcp.Bridge.Logging;

namespace RengaMcp.Bridge.Connection;

/// <summary>
/// Retries calls that Renga rejects with SERVERCALL_RETRYLATER (for example while a modal
/// dialog is open) for a bounded time window, then lets the call fail with
/// RPC_E_CALL_REJECTED, which the bridge reports as RENGA_BUSY.
/// Must be registered on the STA worker thread.
/// </summary>
[SupportedOSPlatform("windows")]
[ComVisible(true)]
internal sealed class BusyMessageFilter : IOleMessageFilter
{
    private const int ServerCallIsHandled = 0;
    private const int ServerCallRetryLater = 2;
    private const int PendingMsgWaitDefProcess = 2;
    private const int RetryDelayMs = 200;

    private readonly int retryWindowMs;

    private BusyMessageFilter(int retryWindowMs)
    {
        this.retryWindowMs = retryWindowMs;
    }

    /// <summary>Registers the filter for the calling STA thread. Returns false on failure.</summary>
    public static bool Register(int retryWindowMs)
    {
        try
        {
            var hr = ComNative.CoRegisterMessageFilter(new BusyMessageFilter(retryWindowMs), out _);
            if (hr != 0)
            {
                Log.Warn($"CoRegisterMessageFilter failed with 0x{hr:X8}; busy calls will fail immediately.");
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or MarshalDirectiveException)
        {
            Log.Warn("Could not register the COM message filter: " + ex.Message);
            return false;
        }
    }

    public static void Revoke()
    {
        try
        {
            var hr = ComNative.CoRegisterMessageFilter(null, out _);
            if (hr != 0)
            {
                Log.Debug($"CoRegisterMessageFilter(null) returned 0x{hr:X8}.");
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            Log.Debug("Message filter revoke failed: " + ex.Message);
        }
    }

    public int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo) => ServerCallIsHandled;

    public int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType)
    {
        if (dwRejectType == ServerCallRetryLater && dwTickCount < retryWindowMs)
        {
            return RetryDelayMs;
        }

        return -1; // cancel: the call fails with RPC_E_CALL_REJECTED
    }

    public int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType) => PendingMsgWaitDefProcess;
}
