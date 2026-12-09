/**
 * Diagnostic logger. Writes ONLY to stderr: stdout carries the MCP stdio transport and
 * must never receive anything except JSON-RPC messages.
 */
export type LogLevel = "debug" | "info" | "warn" | "error";

const ORDER: Record<LogLevel, number> = { debug: 0, info: 1, warn: 2, error: 3 };

export interface LogSink {
  write(chunk: string): unknown;
}

export class Logger {
  private readonly sink: LogSink;
  private readonly minLevel: LogLevel;
  private readonly scope: string;

  constructor(minLevel: LogLevel = "info", sink: LogSink = process.stderr, scope = "server") {
    this.minLevel = minLevel;
    this.sink = sink;
    this.scope = scope;
  }

  child(scope: string): Logger {
    return new Logger(this.minLevel, this.sink, scope);
  }

  enabled(level: LogLevel): boolean {
    return ORDER[level] >= ORDER[this.minLevel];
  }

  debug(message: string, data?: Record<string, unknown>): void {
    this.log("debug", message, data);
  }

  info(message: string, data?: Record<string, unknown>): void {
    this.log("info", message, data);
  }

  warn(message: string, data?: Record<string, unknown>): void {
    this.log("warn", message, data);
  }

  error(message: string, data?: Record<string, unknown>): void {
    this.log("error", message, data);
  }

  /** Forwards a pre-formatted line (e.g. from the bridge's stderr). */
  raw(line: string): void {
    this.sink.write(line.replace(/[\r\n]+/g, " ") + "\n");
  }

  private log(level: LogLevel, message: string, data?: Record<string, unknown>): void {
    if (!this.enabled(level)) {
      return;
    }
    const suffix = data && Object.keys(data).length > 0 ? " " + safeJson(data) : "";
    const line = `${new Date().toISOString()} [${this.scope}] ${level.toUpperCase()} ${message}${suffix}`;
    this.sink.write(line.replace(/[\r\n]+/g, " ") + "\n");
  }
}

export function parseLogLevel(value: string | undefined): LogLevel {
  switch ((value ?? "").trim().toLowerCase()) {
    case "debug":
      return "debug";
    case "warn":
    case "warning":
      return "warn";
    case "error":
      return "error";
    default:
      return "info";
  }
}

function safeJson(value: unknown): string {
  try {
    return JSON.stringify(value);
  } catch {
    return "[unserializable]";
  }
}
