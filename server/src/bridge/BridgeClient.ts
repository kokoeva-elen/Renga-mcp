import { spawn as nodeSpawn } from "node:child_process";
import type { Readable, Writable } from "node:stream";
import { ErrorCode, ToolError } from "../errors/codes.js";
import type { Logger } from "../logging/logger.js";
import { Mutex } from "../util/mutex.js";
import { LineSplitter, parseBridgeLine, PROTOCOL_VERSION, type BridgeRequest, type BridgeResponse } from "./protocol.js";

/** The part of ChildProcess the client needs (lets tests substitute a fake process). */
export interface BridgeProcess {
  readonly stdin: Writable | null;
  readonly stdout: Readable | null;
  readonly stderr: Readable | null;
  readonly pid?: number | undefined;
  kill(signal?: NodeJS.Signals | number): boolean;
  on(event: "exit", listener: (code: number | null, signal: NodeJS.Signals | null) => void): this;
  on(event: "error", listener: (err: Error) => void): this;
}

export type SpawnBridge = () => BridgeProcess;

export interface BridgeClientOptions {
  spawn: SpawnBridge;
  logger: Logger;
  startupTimeoutMs: number;
  defaultTimeoutMs: number;
  writeTimeoutMs: number;
  maxInFlight: number;
  maxMessageBytes: number;
  /** Max size of one request line sent to the bridge (bridge limit is 1 MiB by default). */
  maxRequestBytes?: number;
  /** Extra time after the request timeout during which the bridge is expected to send its own TIMEOUT. */
  hardTimeoutGraceMs?: number;
}

export interface RequestOptions {
  timeoutMs?: number;
  /** Write requests are serialized with each other on the server side as well. */
  write?: boolean;
}

export type BridgeState = "stopped" | "starting" | "ready" | "failed";

interface Pending {
  method: string;
  resolve: (value: unknown) => void;
  reject: (err: ToolError) => void;
  timer: NodeJS.Timeout;
  started: number;
}

/**
 * Owns the bridge child process and the request/response protocol.
 *  - starts the bridge lazily and waits for its "ready" event;
 *  - correlates responses by id and enforces client-side hard timeouts;
 *  - restarts the bridge after a crash or when it stops responding;
 *  - limits requests in flight and serializes write requests.
 */
export class BridgeClient {
  private readonly opts: Required<BridgeClientOptions>;
  private readonly log: Logger;
  private readonly writeLock = new Mutex();
  private readonly pending = new Map<string, Pending>();
  private proc: BridgeProcess | null = null;
  private readyPromise: Promise<void> | null = null;
  private nextId = 1;
  private crashTimes: number[] = [];
  private failedUntil = 0;
  private lastError: string | null = null;
  private restarts = 0;
  private bridgePid: number | null = null;
  private bridgeVersion: string | null = null;
  private stopping = false;
  private _state: BridgeState = "stopped";

  constructor(options: BridgeClientOptions) {
    this.opts = { maxRequestBytes: 1024 * 1024, hardTimeoutGraceMs: 3_000, ...options };
    this.log = options.logger.child("bridge-client");
  }

  get state(): BridgeState {
    return this._state;
  }

  status(): Record<string, unknown> {
    return {
      state: this._state,
      bridge_pid: this.bridgePid,
      bridge_version: this.bridgeVersion,
      requests_in_flight: this.pending.size,
      restarts: this.restarts,
      last_error: this.lastError,
    };
  }

  async request<T = unknown>(method: string, params: Record<string, unknown> = {}, options: RequestOptions = {}): Promise<T> {
    if (options.write) {
      return this.writeLock.runExclusive(() => this.send<T>(method, params, options));
    }
    return this.send<T>(method, params, options);
  }

  async stop(): Promise<void> {
    this.stopping = true;
    const proc = this.proc;
    if (!proc) {
      return;
    }
    await new Promise<void>((resolve) => {
      const timer = setTimeout(() => {
        proc.kill();
        resolve();
      }, 5_000);
      proc.on("exit", () => {
        clearTimeout(timer);
        resolve();
      });
      proc.stdin?.end(); // EOF → the bridge finishes in-flight requests and exits
    });
    this.proc = null;
    this._state = "stopped";
  }

  private async send<T>(method: string, params: Record<string, unknown>, options: RequestOptions): Promise<T> {
    await this.ensureStarted();
    if (this.pending.size >= this.opts.maxInFlight) {
      throw new ToolError(ErrorCode.BridgeBusy, `Too many requests in flight (${this.pending.size}). Retry later.`);
    }
    const timeoutMs = options.timeoutMs ?? (options.write ? this.opts.writeTimeoutMs : this.opts.defaultTimeoutMs);
    const id = String(this.nextId++);
    const request: BridgeRequest = { v: PROTOCOL_VERSION, id, method, params, timeout_ms: timeoutMs };
    const line = JSON.stringify(request) + "\n";
    if (Buffer.byteLength(line, "utf8") > this.opts.maxRequestBytes) {
      throw new ToolError(ErrorCode.LimitExceeded, `Request is larger than ${this.opts.maxRequestBytes} bytes. Split it into smaller batches.`);
    }
    const proc = this.proc;
    if (!proc?.stdin || this._state !== "ready") {
      throw new ToolError(ErrorCode.BridgeUnavailable, "The bridge process is not running.");
    }

    return new Promise<T>((resolve, reject) => {
      const timer = setTimeout(() => this.onHardTimeout(id), timeoutMs + this.opts.hardTimeoutGraceMs);
      this.pending.set(id, { method, resolve: resolve as (v: unknown) => void, reject, timer, started: Date.now() });
      proc.stdin!.write(line, (err) => {
        if (err) {
          this.settle(id, new ToolError(ErrorCode.BridgeUnavailable, "Could not send the request to the bridge: " + err.message));
        }
      });
    });
  }

  private ensureStarted(): Promise<void> {
    if (this._state === "ready" && this.proc) {
      return Promise.resolve();
    }
    if (this.readyPromise) {
      return this.readyPromise;
    }
    if (Date.now() < this.failedUntil) {
      return Promise.reject(
        new ToolError(ErrorCode.BridgeUnavailable, "The bridge crashed repeatedly and is paused for a short time. " + (this.lastError ?? ""), {
          retry_after_ms: this.failedUntil - Date.now(),
        }),
      );
    }
    this.readyPromise = this.start().finally(() => {
      this.readyPromise = null;
    });
    return this.readyPromise;
  }

  private start(): Promise<void> {
    this._state = "starting";
    this.stopping = false;
    return new Promise<void>((resolve, reject) => {
      let settled = false;
      const fail = (message: string): void => {
        if (settled) {
          return;
        }
        settled = true;
        clearTimeout(startupTimer);
        this.lastError = message;
        this._state = "failed";
        try {
          proc?.kill();
        } catch {
          /* already gone */
        }
        this.proc = null;
        reject(new ToolError(ErrorCode.BridgeUnavailable, message));
      };

      let proc: BridgeProcess | null = null;
      try {
        proc = this.opts.spawn();
      } catch (e) {
        fail("Failed to start the bridge: " + (e as Error).message);
        return;
      }
      this.proc = proc;

      const startupTimer = setTimeout(
        () => fail(`The bridge did not report readiness within ${this.opts.startupTimeoutMs} ms.`),
        this.opts.startupTimeoutMs,
      );

      const splitter = new LineSplitter(
        this.opts.maxMessageBytes,
        (line) => {
          const msg = parseBridgeLine(line);
          if (msg.kind === "event") {
            if (msg.message.event === "ready" && !settled) {
              settled = true;
              clearTimeout(startupTimer);
              this._state = "ready";
              this.bridgePid = typeof msg.message.pid === "number" ? msg.message.pid : (proc?.pid ?? null);
              this.bridgeVersion = typeof msg.message.bridge_version === "string" ? msg.message.bridge_version : null;
              this.log.info("Bridge ready", { pid: this.bridgePid, version: this.bridgeVersion });
              resolve();
            }
            return;
          }
          if (msg.kind === "invalid") {
            this.log.warn("Ignoring invalid line from bridge", { reason: msg.reason, line: msg.line });
            return;
          }
          this.onResponse(msg.message);
        },
        (bytes) => this.log.warn("Dropped oversized line from bridge", { bytes }),
      );
      proc.stdout?.on("data", (d: Buffer) => splitter.push(d));
      const errSplitter = new LineSplitter(64 * 1024, (line) => this.log.raw(line), () => undefined);
      proc.stderr?.on("data", (d: Buffer) => errSplitter.push(d));
      proc.stdin?.on("error", (err) => this.log.warn("Bridge stdin error", { error: err.message }));

      proc.on("error", (err) => {
        fail("Failed to start the bridge process: " + err.message);
        this.onExit(proc!, null, null, err.message);
      });
      proc.on("exit", (code, signal) => {
        if (!settled) {
          fail(`The bridge exited during startup (code ${String(code)}, signal ${String(signal)}).`);
        }
        this.onExit(proc!, code, signal);
      });
    });
  }

  private onResponse(response: BridgeResponse): void {
    if (response.id === null) {
      this.log.warn("Bridge reported an error for an unidentifiable request", { error: response.error });
      return;
    }
    const pending = this.pending.get(response.id);
    if (!pending) {
      this.log.debug("Response for unknown or expired request", { id: response.id });
      return;
    }
    if (response.ok) {
      this.settle(response.id, null, response.result);
    } else {
      const e = response.error!;
      this.settle(response.id, new ToolError(e.code, e.message, e.details));
    }
  }

  private settle(id: string, error: ToolError | null, result?: unknown): void {
    const pending = this.pending.get(id);
    if (!pending) {
      return;
    }
    clearTimeout(pending.timer);
    this.pending.delete(id);
    const durationMs = Date.now() - pending.started;
    if (error) {
      this.log.debug("Bridge request failed", { id, method: pending.method, code: error.code, duration_ms: durationMs });
      pending.reject(error);
    } else {
      this.log.debug("Bridge request done", { id, method: pending.method, duration_ms: durationMs });
      pending.resolve(result);
    }
  }

  /** The bridge did not even send its own TIMEOUT: treat it as hung and restart it. */
  private onHardTimeout(id: string): void {
    const pending = this.pending.get(id);
    if (!pending) {
      return;
    }
    this.log.error("Bridge did not answer; restarting it", { id, method: pending.method });
    this.settle(id, new ToolError(ErrorCode.Timeout, "The bridge did not answer in time and will be restarted."));
    const proc = this.proc;
    if (proc) {
      this.proc = null;
      this._state = "stopped";
      proc.kill();
    }
  }

  private onExit(proc: BridgeProcess, code: number | null, signal: NodeJS.Signals | null, error?: string): void {
    if (this.proc === proc) {
      this.proc = null;
      this._state = this.stopping ? "stopped" : "failed";
    }
    if (!this.stopping) {
      this.restarts++;
      this.lastError = error ?? `Bridge exited (code ${String(code)}, signal ${String(signal)}).`;
      this.log.warn("Bridge process exited", { code, signal });
      const now = Date.now();
      this.crashTimes = [...this.crashTimes.filter((t) => now - t < 60_000), now];
      if (this.crashTimes.length >= 3) {
        this.failedUntil = now + 30_000;
        this.crashTimes = [];
      }
    }
    for (const id of [...this.pending.keys()]) {
      this.settle(id, new ToolError(ErrorCode.BridgeUnavailable, "The bridge process exited before answering. " + (this.lastError ?? "")));
    }
  }
}

/** Spawns the real bridge executable. */
export function createSpawner(command: string, args: string[], env: Record<string, string>): SpawnBridge {
  return () =>
    nodeSpawn(command, args, {
      stdio: ["pipe", "pipe", "pipe"],
      windowsHide: true,
      env: { ...process.env, ...env },
    });
}
