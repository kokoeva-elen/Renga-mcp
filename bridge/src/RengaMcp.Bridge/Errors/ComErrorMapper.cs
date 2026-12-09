using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace RengaMcp.Bridge.Errors;

/// <summary>
/// Maps COM failures (HRESULTs) to stable bridge error codes.
/// HRESULT values are standard Windows/COM codes (winerror.h).
/// </summary>
public static class ComErrorMapper
{
    public const int RpcECallRejected = unchecked((int)0x80010001);
    public const int RpcEServerCallRetryLater = unchecked((int)0x8001010A);
    public const int RpcEDisconnected = unchecked((int)0x80010108);
    public const int RpcSServerUnavailable = unchecked((int)0x800706BA);
    public const int RpcSCallFailed = unchecked((int)0x800706BE);
    public const int CoEObjNotConnected = unchecked((int)0x800401FD);
    public const int MkEUnavailable = unchecked((int)0x800401E3);
    public const int DispEMemberNotFound = unchecked((int)0x80020003);
    public const int DispEUnknownName = unchecked((int)0x80020006);
    public const int DispETypeMismatch = unchecked((int)0x80020005);
    public const int DispEBadParamCount = unchecked((int)0x8002000E);
    public const int DispEException = unchecked((int)0x80020009);
    public const int EInvalidArg = unchecked((int)0x80070057);
    public const int ENotImplemented = unchecked((int)0x80004001);
    public const int ENoInterface = unchecked((int)0x80004002);
    public const int EFail = unchecked((int)0x80004005);

    /// <summary>True when the HRESULT means the Renga process/proxy is gone.</summary>
    public static bool IsDisconnect(int hr) =>
        hr is RpcEDisconnected or RpcSServerUnavailable or RpcSCallFailed or CoEObjNotConnected;

    public static string CodeFor(int hr) => hr switch
    {
        RpcECallRejected or RpcEServerCallRetryLater => ErrorCodes.RengaBusy,
        _ when IsDisconnect(hr) => ErrorCodes.RengaDisconnected,
        DispEMemberNotFound or DispEUnknownName or DispEBadParamCount => ErrorCodes.ApiMismatch,
        DispETypeMismatch => ErrorCodes.TypeMismatch,
        EInvalidArg => ErrorCodes.InvalidArgument,
        ENotImplemented or ENoInterface => ErrorCodes.NotSupported,
        _ => ErrorCodes.ComError,
    };

    public static string Hex(int hr) => "0x" + hr.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>
    /// Converts any exception thrown by a COM call into a <see cref="BridgeException"/>.
    /// </summary>
    public static BridgeException Map(Exception ex, string memberSignature)
    {
        while (ex is TargetInvocationException { InnerException: { } inner })
        {
            ex = inner;
        }

        if (ex is BridgeException be)
        {
            return be;
        }

        if (ex is COMException or Com.ComCallException)
        {
            var com = ex;
            var code = CodeFor(com.HResult);
            var message = code switch
            {
                ErrorCodes.RengaBusy => "Renga is busy (e.g. a modal dialog is open or a command is running) and rejected the call.",
                ErrorCodes.RengaDisconnected => "The connection to Renga was lost (Renga was closed or crashed).",
                ErrorCodes.ApiMismatch => "The installed Renga does not expose the requested API member.",
                _ => "Renga API call failed: " + com.Message,
            };
            return new BridgeException(code, message, new { hresult = Hex(com.HResult), member = memberSignature, com_message = com.Message }, com);
        }

        if (ex is InvalidCastException or ArgumentException)
        {
            return new BridgeException(ErrorCodes.TypeMismatch, "Unexpected value type returned or accepted by the Renga API: " + ex.Message,
                new { member = memberSignature }, ex);
        }

        if (ex is PlatformNotSupportedException)
        {
            return new BridgeException(ErrorCodes.PlatformNotSupported, "COM interop with Renga is available only on Windows.", null, ex);
        }

        return new BridgeException(ErrorCodes.Internal, ex.GetType().Name + ": " + ex.Message, new { member = memberSignature }, ex);
    }
}
