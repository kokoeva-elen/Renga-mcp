import { existsSync } from "node:fs";
import { homedir } from "node:os";
import { basename, dirname, isAbsolute, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { parseLogLevel, type LogLevel } from "../logging/logger.js";

/** Server configuration, read from environment variables (see docs/installation.md). */
export interface ServerConfig {
  /** Command used to start the bridge (exe path, or "dotnet" for a framework-dependent DLL). */
  bridgeCommand: string;
  /** Arguments for the bridge command (e.g. the DLL path when the command is "dotnet"). */
  bridgeArgs: string[];
  /** True when a bridge binary was found at the configured/default location. */
  bridgeFound: boolean;
  /** Default timeout of read requests, ms. */
  timeoutMs: number;
  /** Timeout of write requests, ms. */
  writeTimeoutMs: number;
  /** Time allowed for the bridge to start and report "ready", ms. */
  startupTimeoutMs: number;
  /** Maximum number of requests in flight towards the bridge. */
  maxInFlight: number;
  /** Maximum size of one line received from the bridge, bytes. */
  maxBridgeMessageBytes: number;
  /** Maximum size of a serialized tool result, characters. */
  maxResultChars: number;
  /** When false, tools that modify the model are not registered at all. */
  allowWrites: boolean;
  /** Number of items above which batch writes require confirm=true. */
  confirmBatchAbove: number;
  /** Directory for file exports; null disables file export. */
  exportDir: string | null;
  /** Directory with audit rule files; null disables loading rules from files. */
  rulesDir: string | null;
  /** Directory with Renga IFC mapping files (parameter / type / layer mapping); null disables them. */
  ifcMappingDir: string | null;
  /** Timeout of IFC export requests, ms (Renga's exporter can take minutes on large models). */
  ifcExportTimeoutMs: number;
  /** JSON-lines journal of applied model changes; null disables it. */
  journalPath: string | null;
  /** Upper bound of elements loaded for audits / exports. */
  maxAuditElements: number;
  logLevel: LogLevel;
  /** Extra environment passed to the bridge process. */
  bridgeEnv: Record<string, string>;
}

type Env = Record<string, string | undefined>;

function int(env: Env, name: string, def: number, min: number, max: number): number {
  const raw = env[name];
  if (raw === undefined || raw.trim() === "") {
    return def;
  }
  const n = Number(raw);
  if (!Number.isInteger(n) || n < min || n > max) {
    throw new Error(`Invalid ${name}=${raw}: expected an integer between ${min} and ${max}.`);
  }
  return n;
}

function bool(env: Env, name: string, def: boolean): boolean {
  const raw = env[name]?.trim().toLowerCase();
  if (raw === undefined || raw === "") {
    return def;
  }
  if (["1", "true", "yes", "on"].includes(raw)) {
    return true;
  }
  if (["0", "false", "no", "off"].includes(raw)) {
    return false;
  }
  throw new Error(`Invalid ${name}=${env[name]}: expected true/false.`);
}

function optionalDir(env: Env, name: string): string | null {
  const raw = env[name]?.trim();
  if (!raw) {
    return null;
  }
  if (!isAbsolute(raw)) {
    throw new Error(`${name} must be an absolute path.`);
  }
  return resolve(raw);
}

/** Default bridge locations, in order of preference (local build first, then the prebuilt package). */
export function defaultBridgeCandidates(serverRoot: string): string[] {
  const repoRoot = resolve(serverRoot, "..");
  return [
    join(repoRoot, "bridge", "bin", "RengaMcp.Bridge.exe"),
    join(repoRoot, "bridge", "bin", "RengaMcp.Bridge.dll"),
    join(repoRoot, "bridge", "src", "RengaMcp.Bridge", "bin", "Release", "net8.0", "RengaMcp.Bridge.exe"),
    join(repoRoot, "bridge", "src", "RengaMcp.Bridge", "bin", "Release", "net8.0", "RengaMcp.Bridge.dll"),
    join(repoRoot, "release", "bridge", "RengaMcp.Bridge.exe"),
    join(repoRoot, "release", "bridge", "RengaMcp.Bridge.dll"),
  ];
}

/**
 * Directory of the server package. Compiled: <repo>/server/dist/config/config.js → <repo>/server.
 * Bundled (release/server/renga-mcp-server.mjs): <repo>/release/server → <repo>/server.
 */
export function detectServerRoot(moduleUrl: string = import.meta.url): string {
  const moduleDir = dirname(fileURLToPath(moduleUrl));
  if (basename(moduleDir) === "config") {
    return resolve(moduleDir, "..", "..");
  }
  return resolve(moduleDir, "..", "..", "server");
}

export function resolveBridgeCommand(path: string): { command: string; args: string[] } {
  return path.toLowerCase().endsWith(".dll") ? { command: "dotnet", args: [path] } : { command: path, args: [] };
}

export function defaultJournalPath(env: Env, platform: NodeJS.Platform = process.platform): string {
  if (platform === "win32" && env.LOCALAPPDATA) {
    return join(env.LOCALAPPDATA, "RengaMcp", "changes.jsonl");
  }
  return join(homedir(), ".renga-mcp", "changes.jsonl");
}

export function loadConfig(env: Env = process.env, serverRoot?: string): ServerConfig {
  const root = serverRoot ?? detectServerRoot();
  const explicit = env.RENGA_MCP_BRIDGE_PATH?.trim();
  let bridgePath: string;
  let found: boolean;
  if (explicit) {
    bridgePath = resolve(explicit);
    found = existsSync(bridgePath);
  } else {
    const candidates = defaultBridgeCandidates(root);
    bridgePath = candidates.find((c) => existsSync(c)) ?? candidates[0]!;
    found = existsSync(bridgePath);
  }
  const { command, args } = resolveBridgeCommand(bridgePath);

  const journalRaw = env.RENGA_MCP_JOURNAL?.trim();
  const journalPath = journalRaw === "off" ? null : journalRaw ? resolve(journalRaw) : defaultJournalPath(env);

  const bridgeEnv: Record<string, string> = {};
  for (const key of [
    "RENGA_MCP_RENGA_PID",
    "RENGA_MCP_BUSY_RETRY_MS",
    "RENGA_MCP_MAX_PAGE_SIZE",
    "RENGA_MCP_MAX_BATCH",
    "RENGA_MCP_MAX_DELETE",
  ]) {
    const v = env[key];
    if (v !== undefined && v.trim() !== "") {
      bridgeEnv[key] = v.trim();
    }
  }

  const timeoutMs = int(env, "RENGA_MCP_TIMEOUT_MS", 60_000, 1_000, 3_600_000);
  const logLevel = parseLogLevel(env.RENGA_MCP_LOG_LEVEL);
  bridgeEnv.RENGA_MCP_LOG_LEVEL = logLevel;
  bridgeEnv.RENGA_MCP_DEFAULT_TIMEOUT_MS = String(timeoutMs);

  return {
    bridgeCommand: command,
    bridgeArgs: args,
    bridgeFound: found,
    timeoutMs,
    writeTimeoutMs: int(env, "RENGA_MCP_WRITE_TIMEOUT_MS", 120_000, 1_000, 3_600_000),
    startupTimeoutMs: int(env, "RENGA_MCP_STARTUP_TIMEOUT_MS", 15_000, 1_000, 120_000),
    maxInFlight: int(env, "RENGA_MCP_MAX_IN_FLIGHT", 8, 1, 64),
    maxBridgeMessageBytes: int(env, "RENGA_MCP_MAX_BRIDGE_MESSAGE_BYTES", 32 * 1024 * 1024, 64 * 1024, 512 * 1024 * 1024),
    maxResultChars: int(env, "RENGA_MCP_MAX_RESULT_CHARS", 400_000, 10_000, 50_000_000),
    allowWrites: bool(env, "RENGA_MCP_ALLOW_WRITES", false),
    confirmBatchAbove: int(env, "RENGA_MCP_CONFIRM_BATCH_ABOVE", 20, 1, 10_000),
    exportDir: optionalDir(env, "RENGA_MCP_EXPORT_DIR"),
    rulesDir: optionalDir(env, "RENGA_MCP_RULES_DIR"),
    ifcMappingDir: optionalDir(env, "RENGA_MCP_IFC_MAPPING_DIR"),
    ifcExportTimeoutMs: int(env, "RENGA_MCP_IFC_EXPORT_TIMEOUT_MS", 600_000, 10_000, 3_600_000),
    journalPath,
    maxAuditElements: int(env, "RENGA_MCP_MAX_AUDIT_ELEMENTS", 20_000, 1, 1_000_000),
    logLevel,
    bridgeEnv,
  };
}
