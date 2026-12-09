using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace RengaMcp.Bridge.Connection;

/// <summary>
/// Native COM entry points. Marshal.GetActiveObject is not available in .NET 5+, so the
/// documented OLE functions are called directly (ole32/oleaut32).
/// DllImport (not LibraryImport) is required because these signatures marshal COM
/// interfaces with the built-in COM interop.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ComNative
{
#pragma warning disable SYSLIB1054 // LibraryImport cannot marshal built-in COM interfaces (IRunningObjectTable, IBindCtx, IOleMessageFilter).
    [DllImport("ole32.dll")]
    public static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable prot);

    [DllImport("ole32.dll")]
    public static extern int CreateBindCtx(int reserved, out IBindCtx ppbc);

    [DllImport("ole32.dll")]
    public static extern int CoRegisterMessageFilter(IOleMessageFilter? newFilter, out IOleMessageFilter? oldFilter);

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    public static extern int CLSIDFromProgID(string progId, out Guid clsid);

    [DllImport("oleaut32.dll")]
    public static extern int GetActiveObject(ref Guid rclsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object? ppunk);
#pragma warning restore SYSLIB1054
}

/// <summary>
/// IOleMessageFilter (IID 00000016-0000-0000-C000-000000000046), as declared in the
/// Microsoft documentation for handling RPC_E_CALL_REJECTED from automation servers.
/// </summary>
[ComImport]
[Guid("00000016-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleMessageFilter
{
    [PreserveSig]
    int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);

    [PreserveSig]
    int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);

    [PreserveSig]
    int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
}
