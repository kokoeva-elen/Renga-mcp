namespace RengaMcp.Bridge.Errors;

/// <summary>
/// Stable error codes shared with the TypeScript MCP server (server/src/errors/codes.ts).
/// </summary>
public static class ErrorCodes
{
    public const string InvalidArgument = "INVALID_ARGUMENT";
    public const string NotFound = "NOT_FOUND";
    public const string NotSupported = "NOT_SUPPORTED";
    public const string PlatformNotSupported = "PLATFORM_NOT_SUPPORTED";
    public const string RengaNotRunning = "RENGA_NOT_RUNNING";
    public const string RengaDisconnected = "RENGA_DISCONNECTED";
    public const string RengaBusy = "RENGA_BUSY";
    public const string NoProject = "NO_PROJECT";
    public const string OperationInProgress = "OPERATION_IN_PROGRESS";
    public const string ReadOnly = "READ_ONLY";
    public const string TypeMismatch = "TYPE_MISMATCH";
    public const string LimitExceeded = "LIMIT_EXCEEDED";
    public const string Timeout = "TIMEOUT";
    public const string BridgeBusy = "BRIDGE_BUSY";
    public const string ProtocolError = "BRIDGE_PROTOCOL_ERROR";
    public const string MessageTooLarge = "MESSAGE_TOO_LARGE";
    public const string UnknownMethod = "UNKNOWN_METHOD";
    public const string ApiMismatch = "API_MISMATCH";
    public const string ComError = "COM_ERROR";
    public const string OperationFailed = "OPERATION_FAILED";
    public const string Internal = "INTERNAL_ERROR";
}

/// <summary>Exception carrying a stable error code and optional structured details.</summary>
public sealed class BridgeException : Exception
{
    public BridgeException(string code, string message, object? details = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        Details = details;
    }

    public string Code { get; }

    public object? Details { get; }

    public static BridgeException InvalidArgument(string message, object? details = null) =>
        new(ErrorCodes.InvalidArgument, message, details);

    public static BridgeException NotFound(string message, object? details = null) =>
        new(ErrorCodes.NotFound, message, details);

    public static BridgeException NotSupported(string message, object? details = null) =>
        new(ErrorCodes.NotSupported, message, details);
}
