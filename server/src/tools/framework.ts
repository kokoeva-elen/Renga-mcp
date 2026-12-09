import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import type { CallToolResult, ToolAnnotations } from "@modelcontextprotocol/sdk/types.js";
import { z } from "zod";
import type { BridgeClient, RequestOptions } from "../bridge/BridgeClient.js";
import type { ServerConfig } from "../config/config.js";
import { ErrorCode, ErrorHints, ToolError, errorMessage } from "../errors/codes.js";
import type { ChangeJournal } from "../logging/changeJournal.js";
import type { Logger } from "../logging/logger.js";
import type { IdempotencyCache } from "../util/idempotency.js";

/** Minimal bridge interface used by tools (lets tests inject a fake). */
export interface BridgeLike {
  request<T = unknown>(method: string, params?: Record<string, unknown>, options?: RequestOptions): Promise<T>;
  status(): Record<string, unknown>;
}

export interface ToolContext {
  bridge: BridgeLike;
  config: ServerConfig;
  log: Logger;
  journal: ChangeJournal;
  idempotency: IdempotencyCache;
}

/**
 * read  – never changes the model;
 * write – changes the model or project file (registered only when writes are enabled);
 * local – reads the model and may write files inside the configured export directory.
 */
export type ToolKind = "read" | "write" | "local";

export interface ToolDefinition<S extends z.ZodRawShape = z.ZodRawShape> {
  name: string;
  title: string;
  description: string;
  kind: ToolKind;
  input: S;
  annotations?: ToolAnnotations;
  handler: (args: z.infer<z.ZodObject<S>>, ctx: ToolContext) => Promise<Record<string, unknown>>;
}

export function defineTool<S extends z.ZodRawShape>(def: ToolDefinition<S>): ToolDefinition<z.ZodRawShape> {
  return def as unknown as ToolDefinition<z.ZodRawShape>;
}

const READ_ANNOTATIONS: ToolAnnotations = { readOnlyHint: true, openWorldHint: false };

export function annotationsFor(tool: ToolDefinition): ToolAnnotations {
  if (tool.annotations) {
    return { openWorldHint: false, ...tool.annotations };
  }
  return tool.kind === "write" ? { readOnlyHint: false, destructiveHint: true, openWorldHint: false } : READ_ANNOTATIONS;
}

/** Registers the tools; write tools are skipped unless writes are enabled. Returns registered names. */
export function registerTools(server: McpServer, tools: ToolDefinition[], ctx: ToolContext): string[] {
  const names: string[] = [];
  const seen = new Set<string>();
  for (const tool of tools) {
    if (seen.has(tool.name)) {
      throw new Error("Duplicate tool name " + tool.name);
    }
    seen.add(tool.name);
    if (tool.kind === "write" && !ctx.config.allowWrites) {
      continue;
    }
    server.registerTool(
      tool.name,
      { title: tool.title, description: tool.description, inputSchema: tool.input, annotations: annotationsFor(tool) },
      async (args: Record<string, unknown>) => runTool(tool, args, ctx),
    );
    names.push(tool.name);
  }
  return names;
}

/** Runs a tool handler and converts the outcome into an MCP CallToolResult. */
export async function runTool(tool: ToolDefinition, rawArgs: unknown, ctx: ToolContext): Promise<CallToolResult> {
  const started = Date.now();
  const parsed = z.object(tool.input).safeParse(rawArgs ?? {});
  if (!parsed.success) {
    return errorResult(new ToolError(ErrorCode.InvalidArgument, "Invalid arguments: " + z.prettifyError(parsed.error)));
  }
  try {
    if (tool.kind === "write" && !ctx.config.allowWrites) {
      throw new ToolError(ErrorCode.WritesDisabled, "Model editing is disabled on this server.");
    }
    const result = await tool.handler(parsed.data, ctx);
    ctx.log.debug("Tool done", { tool: tool.name, duration_ms: Date.now() - started });
    return successResult(result, ctx.config.maxResultChars);
  } catch (e) {
    const err = e instanceof ToolError ? e : new ToolError(ErrorCode.Internal, errorMessage(e));
    if (!(e instanceof ToolError)) {
      ctx.log.error("Tool crashed", { tool: tool.name, error: errorMessage(e), stack: (e as Error)?.stack });
    } else {
      ctx.log.info("Tool failed", { tool: tool.name, code: err.code, duration_ms: Date.now() - started });
    }
    return errorResult(err);
  }
}

export function successResult(result: Record<string, unknown>, maxChars: number): CallToolResult {
  const text = JSON.stringify(result);
  if (text.length > maxChars) {
    return errorResult(
      new ToolError(ErrorCode.LimitExceeded, `The result has ${text.length} characters, above the limit of ${maxChars}. Use paging or narrower filters.`, {
        size_chars: text.length,
        limit_chars: maxChars,
      }),
    );
  }
  // Structured result plus the same JSON as text for clients without structured content support.
  return { content: [{ type: "text", text }], structuredContent: result };
}

export function errorResult(error: ToolError): CallToolResult {
  const hint = ErrorHints[error.code];
  const payload: Record<string, unknown> = { code: error.code, message: error.message };
  if (error.details !== undefined) {
    payload.details = error.details;
  }
  if (hint) {
    payload.hint = hint;
  }
  const text = `${error.code}: ${error.message}${hint ? `\nHint: ${hint}` : ""}${
    error.details !== undefined ? "\nDetails: " + JSON.stringify(error.details) : ""
  }`;
  return { isError: true, content: [{ type: "text", text }], structuredContent: { error: payload } };
}

/** Drops undefined values so that bridge defaults apply. */
export function compact(params: Record<string, unknown>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(params).filter(([, v]) => v !== undefined));
}

/**
 * Shared flow for model-changing tools: idempotency check → bridge call → journal.
 * Dry runs are never cached or journaled.
 */
export async function runWrite(
  ctx: ToolContext,
  tool: string,
  method: string,
  params: Record<string, unknown>,
  options: { dryRun: boolean; requestId?: string | undefined },
): Promise<Record<string, unknown>> {
  const { dryRun, requestId } = options;
  if (!dryRun && requestId) {
    const previous = ctx.idempotency.get(tool, requestId);
    if (previous !== undefined) {
      throw new ToolError(ErrorCode.DuplicateRequest, `A request with request_id '${requestId}' was already executed in this session; it was not applied again.`, {
        previous,
      });
    }
    ctx.idempotency.claim(tool, requestId);
  }

  let result: Record<string, unknown>;
  try {
    result = await ctx.bridge.request<Record<string, unknown>>(method, compact({ ...params, dry_run: dryRun }), { write: !dryRun });
  } catch (e) {
    if (!dryRun && requestId) {
      // A timeout may still have applied the change: keep the key so a blind retry is refused.
      if (e instanceof ToolError && e.code === ErrorCode.Timeout) {
        ctx.idempotency.update(tool, requestId, { status: "timeout", note: "Outcome unknown; check the model before retrying with a new request_id." });
      } else {
        ctx.idempotency.release(tool, requestId);
      }
    }
    throw e;
  }

  if (!dryRun) {
    const status = typeof result.status === "string" ? result.status : "done";
    if (requestId) {
      ctx.idempotency.update(tool, requestId, { status });
    }
    const journaled = await ctx.journal.append({ tool, request_id: requestId, arguments: params, status, result });
    return { ...result, journal: journaled ? ctx.journal.location : null };
  }
  return result;
}
