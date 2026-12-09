/**
 * Bridge protocol v1 (newline-delimited JSON over the bridge process stdin/stdout).
 * Mirror of bridge/src/RengaMcp.Bridge/Protocol/Messages.cs.
 */
export const PROTOCOL_VERSION = 1;

export interface BridgeRequest {
  v: typeof PROTOCOL_VERSION;
  id: string;
  method: string;
  params: Record<string, unknown>;
  timeout_ms?: number;
}

export interface BridgeErrorPayload {
  code: string;
  message: string;
  details?: unknown;
}

export interface BridgeResponse {
  v: number;
  id: string | null;
  ok: boolean;
  result?: unknown;
  error?: BridgeErrorPayload;
  meta?: { duration_ms?: number };
}

export interface BridgeEvent {
  v: number;
  event: string;
  [key: string]: unknown;
}

export type BridgeMessage = { kind: "response"; message: BridgeResponse } | { kind: "event"; message: BridgeEvent } | { kind: "invalid"; reason: string; line: string };

/** Classifies one decoded line from the bridge. Never throws. */
export function parseBridgeLine(line: string): BridgeMessage {
  let value: unknown;
  try {
    value = JSON.parse(line);
  } catch (e) {
    return { kind: "invalid", reason: "malformed JSON: " + (e as Error).message, line: line.slice(0, 200) };
  }
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    return { kind: "invalid", reason: "not a JSON object", line: line.slice(0, 200) };
  }
  const obj = value as Record<string, unknown>;
  if (obj.v !== PROTOCOL_VERSION) {
    return { kind: "invalid", reason: `unsupported protocol version ${String(obj.v)}`, line: line.slice(0, 200) };
  }
  if (typeof obj.event === "string") {
    return { kind: "event", message: obj as BridgeEvent };
  }
  if (typeof obj.ok !== "boolean") {
    return { kind: "invalid", reason: "missing 'ok' field", line: line.slice(0, 200) };
  }
  if (obj.id !== null && typeof obj.id !== "string") {
    return { kind: "invalid", reason: "'id' must be a string or null", line: line.slice(0, 200) };
  }
  if (obj.ok === false) {
    const err = obj.error as Record<string, unknown> | undefined;
    if (!err || typeof err.code !== "string" || typeof err.message !== "string") {
      return { kind: "invalid", reason: "error response without code/message", line: line.slice(0, 200) };
    }
  }
  return { kind: "response", message: obj as unknown as BridgeResponse };
}

/**
 * Splits a byte stream into UTF-8 lines with a hard limit per line.
 * Oversized lines are dropped (reported through onOverflow) instead of growing memory.
 */
export class LineSplitter {
  private chunks: Buffer[] = [];
  private size = 0;
  private overflowing = false;

  constructor(
    private readonly maxBytes: number,
    private readonly onLine: (line: string) => void,
    private readonly onOverflow: (bytes: number) => void,
  ) {}

  push(data: Buffer): void {
    let start = 0;
    while (start < data.length) {
      const nl = data.indexOf(0x0a, start);
      const end = nl === -1 ? data.length : nl;
      const piece = data.subarray(start, end);
      if (!this.overflowing) {
        if (this.size + piece.length > this.maxBytes) {
          this.overflowing = true;
          this.chunks = [];
        } else {
          this.chunks.push(piece);
        }
      }
      this.size += piece.length;
      if (nl === -1) {
        return;
      }
      this.flushLine();
      start = nl + 1;
    }
  }

  private flushLine(): void {
    if (this.overflowing) {
      this.onOverflow(this.size);
    } else {
      let line = Buffer.concat(this.chunks).toString("utf8");
      if (line.endsWith("\r")) {
        line = line.slice(0, -1);
      }
      if (line.trim().length > 0) {
        this.onLine(line);
      }
    }
    this.chunks = [];
    this.size = 0;
    this.overflowing = false;
  }
}
