import { spawn } from "node:child_process";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { BridgeClient, type BridgeClientOptions } from "../src/bridge/BridgeClient.js";
import type { ServerConfig } from "../src/config/config.js";
import { ToolError } from "../src/errors/codes.js";
import { ChangeJournal } from "../src/logging/changeJournal.js";
import { Logger } from "../src/logging/logger.js";
import type { BridgeLike, ToolContext } from "../src/tools/framework.js";
import { IdempotencyCache } from "../src/util/idempotency.js";

const here = dirname(fileURLToPath(import.meta.url));
/** tests are compiled to dist-test/tests; fixtures stay in tests/fixtures. */
export const serverRoot = join(here, "..", "..");
export const fakeBridgeScript = join(serverRoot, "tests", "fixtures", "fake-bridge.mjs");

export class MemorySink {
  lines: string[] = [];
  write(chunk: string): boolean {
    this.lines.push(...chunk.split("\n").filter((l) => l.length > 0));
    return true;
  }
}

export function quietLogger(): Logger {
  return new Logger("error", new MemorySink());
}

export function testConfig(overrides: Partial<ServerConfig> = {}): ServerConfig {
  return {
    bridgeCommand: "none",
    bridgeArgs: [],
    bridgeFound: false,
    timeoutMs: 5_000,
    writeTimeoutMs: 5_000,
    startupTimeoutMs: 5_000,
    maxInFlight: 8,
    maxBridgeMessageBytes: 1024 * 1024,
    maxResultChars: 400_000,
    allowWrites: true,
    confirmBatchAbove: 20,
    exportDir: null,
    rulesDir: null,
    ifcMappingDir: null,
    ifcExportTimeoutMs: 5_000,
    journalPath: null,
    maxAuditElements: 20_000,
    logLevel: "error",
    bridgeEnv: {},
    ...overrides,
  };
}

export interface RecordedCall {
  method: string;
  params: Record<string, unknown>;
  options: unknown;
}

/** In-memory bridge: responds with handlers per method and records calls. */
export class FakeBridge implements BridgeLike {
  calls: RecordedCall[] = [];
  handlers = new Map<string, (params: Record<string, unknown>) => unknown>();

  on(method: string, handler: (params: Record<string, unknown>) => unknown): this {
    this.handlers.set(method, handler);
    return this;
  }

  async request<T>(method: string, params: Record<string, unknown> = {}, options?: unknown): Promise<T> {
    this.calls.push({ method, params, options });
    const h = this.handlers.get(method);
    if (!h) {
      throw new ToolError("UNKNOWN_METHOD", "fake bridge: " + method);
    }
    return (await h(params)) as T;
  }

  status(): Record<string, unknown> {
    return { state: "ready", fake: true };
  }

  last(): RecordedCall {
    const c = this.calls[this.calls.length - 1];
    if (!c) {
      throw new Error("no calls");
    }
    return c;
  }
}

export function toolContext(bridge: BridgeLike, config: Partial<ServerConfig> = {}): ToolContext {
  const log = quietLogger();
  const cfg = testConfig(config);
  return { bridge, config: cfg, log, journal: new ChangeJournal(cfg.journalPath, log), idempotency: new IdempotencyCache() };
}

export function fakeProcessClient(env: Record<string, string> = {}, options: Partial<BridgeClientOptions> = {}): BridgeClient {
  return new BridgeClient({
    spawn: () => spawn(process.execPath, [fakeBridgeScript], { stdio: ["pipe", "pipe", "pipe"], env: { ...process.env, ...env } }),
    logger: quietLogger(),
    startupTimeoutMs: 3_000,
    defaultTimeoutMs: 2_000,
    writeTimeoutMs: 2_000,
    maxInFlight: 8,
    maxMessageBytes: 64 * 1024,
    hardTimeoutGraceMs: 300,
    ...options,
  });
}

export function sleep(ms: number): Promise<void> {
  return new Promise((r) => setTimeout(r, ms));
}
