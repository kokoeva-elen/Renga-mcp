/**
 * Stable error codes. Codes produced by the bridge are defined in
 * bridge/src/RengaMcp.Bridge/Errors/BridgeException.cs (ErrorCodes) and must stay in sync.
 */
export const ErrorCode = {
  // produced by the bridge
  InvalidArgument: "INVALID_ARGUMENT",
  NotFound: "NOT_FOUND",
  NotSupported: "NOT_SUPPORTED",
  PlatformNotSupported: "PLATFORM_NOT_SUPPORTED",
  RengaNotRunning: "RENGA_NOT_RUNNING",
  RengaDisconnected: "RENGA_DISCONNECTED",
  RengaBusy: "RENGA_BUSY",
  NoProject: "NO_PROJECT",
  OperationInProgress: "OPERATION_IN_PROGRESS",
  ReadOnly: "READ_ONLY",
  TypeMismatch: "TYPE_MISMATCH",
  LimitExceeded: "LIMIT_EXCEEDED",
  Timeout: "TIMEOUT",
  BridgeBusy: "BRIDGE_BUSY",
  ProtocolError: "BRIDGE_PROTOCOL_ERROR",
  MessageTooLarge: "MESSAGE_TOO_LARGE",
  UnknownMethod: "UNKNOWN_METHOD",
  ApiMismatch: "API_MISMATCH",
  ComError: "COM_ERROR",
  OperationFailed: "OPERATION_FAILED",
  Internal: "INTERNAL_ERROR",
  // produced by the MCP server
  BridgeUnavailable: "BRIDGE_UNAVAILABLE",
  WritesDisabled: "WRITES_DISABLED",
  ConfirmationRequired: "CONFIRMATION_REQUIRED",
  DuplicateRequest: "DUPLICATE_REQUEST",
  ExportNotConfigured: "EXPORT_NOT_CONFIGURED",
} as const;

export type ErrorCodeValue = (typeof ErrorCode)[keyof typeof ErrorCode];

/** Short, actionable hints for the model / user, keyed by error code. */
export const ErrorHints: Partial<Record<string, string>> = {
  RENGA_NOT_RUNNING: "Start Renga, open a project and call the tool again.",
  NO_PROJECT: "Open a project in Renga and call the tool again.",
  RENGA_BUSY: "Close modal dialogs in Renga or finish the current command, then retry.",
  RENGA_DISCONNECTED: "Renga was closed or crashed. Start Renga again; the server reconnects automatically.",
  OPERATION_IN_PROGRESS: "Finish the current editing command in Renga, then retry.",
  PLATFORM_NOT_SUPPORTED: "The Renga COM API is available only on Windows with Renga installed.",
  BRIDGE_UNAVAILABLE: "The bridge process could not be started. Run scripts/diagnose.ps1 and check RENGA_MCP_BRIDGE_PATH.",
  TIMEOUT: "Narrow the request (filters, limit) or raise RENGA_MCP_TIMEOUT_MS. For writes, check the model before retrying.",
  LIMIT_EXCEEDED: "Use paging (offset/limit) or narrower filters.",
  WRITES_DISABLED: "Model editing is disabled. Set RENGA_MCP_ALLOW_WRITES=1 in the MCP server configuration to enable it.",
  CONFIRMATION_REQUIRED: "Repeat the call with confirm=true after reviewing the dry-run result.",
  API_MISMATCH: "The installed Renga version does not provide this API member.",
  EXPORT_NOT_CONFIGURED: "Set RENGA_MCP_EXPORT_DIR (output files) and, for IFC mapping files, RENGA_MCP_IFC_MAPPING_DIR to absolute directories in the MCP server configuration.",
};

/** Error carrying a stable code; converted to an MCP tool error result. */
export class ToolError extends Error {
  readonly code: string;
  readonly details: unknown;

  constructor(code: string, message: string, details?: unknown) {
    super(message);
    this.name = "ToolError";
    this.code = code;
    this.details = details;
  }
}

export function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}
