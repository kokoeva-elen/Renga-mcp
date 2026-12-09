/**
 * End-to-end tests WITHOUT Renga:
 *  1. MCP client ↔ MCP server (in-memory transport) ↔ real bridge PROCESS serving the fake
 *     project from the bridge test assembly ("--serve-fake", test-only mode).
 *  2. MCP client ↔ compiled server over STDIO ↔ real bridge binary. On non-Windows the bridge
 *     reports PLATFORM_NOT_SUPPORTED; the test verifies the stdio transport and that nothing but
 *     JSON-RPC is written to stdout.
 * Tests are skipped (not failed) when the .NET builds are missing; the reason is printed.
 */
import assert from "node:assert/strict";
import { spawnSync, spawn } from "node:child_process";
import { existsSync, mkdtempSync, statSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { after, before, describe, it } from "node:test";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { BridgeClient } from "../src/bridge/BridgeClient.js";
import { createServer } from "../src/server.js";
import { quietLogger, serverRoot, testConfig } from "./helpers.js";

const repoRoot = join(serverRoot, "..");
const testsDll = join(repoRoot, "bridge", "tests", "RengaMcp.Bridge.Tests", "bin", "Release", "net8.0", "RengaMcp.Bridge.Tests.dll");
const bridgeDll = join(repoRoot, "bridge", "src", "RengaMcp.Bridge", "bin", "Release", "net8.0", "RengaMcp.Bridge.dll");
const serverEntry = join(serverRoot, "dist", "index.js");
const dotnetAvailable = spawnSync("dotnet", ["--version"], { encoding: "utf8" }).status === 0;

type ToolResult = { isError?: boolean; structuredContent?: Record<string, unknown>; content: { type: string; text?: string }[] };

describe("e2e: MCP client → server → bridge process (fake project)", { skip: !dotnetAvailable || !existsSync(testsDll) ? "requires dotnet and a built bridge test assembly (dotnet build bridge/tests -c Release)" : false }, () => {
  let client: Client;
  let bridge: BridgeClient;
  const exportDir = mkdtempSync(join(tmpdir(), "renga-e2e-export-"));

  before(async () => {
    bridge = new BridgeClient({
      spawn: () => spawn("dotnet", [testsDll, "--serve-fake"], { stdio: ["pipe", "pipe", "pipe"] }),
      logger: quietLogger(),
      startupTimeoutMs: 20_000,
      defaultTimeoutMs: 10_000,
      writeTimeoutMs: 10_000,
      maxInFlight: 8,
      maxMessageBytes: 8 * 1024 * 1024,
    });
    const { server } = createServer(testConfig({ allowWrites: true, exportDir }), bridge, quietLogger());
    const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
    await server.connect(serverTransport);
    client = new Client({ name: "e2e", version: "1.0.0" });
    await client.connect(clientTransport);
  });

  after(async () => {
    await client?.close();
    await bridge?.stop();
  });

  const call = async (name: string, args: Record<string, unknown> = {}): Promise<ToolResult> => (await client.callTool({ name, arguments: args })) as ToolResult;

  it("exports IFC through the bridge with Renga's exporter settings", async () => {
    const dry = await call("renga_export_ifc", { file_name: "e2e", dry_run: true });
    assert.equal(dry.isError, undefined, JSON.stringify(dry.structuredContent));
    assert.equal(dry.structuredContent?.status, "valid");
    const r = await call("renga_export_ifc", { file_name: "e2e", approximate_curves: false });
    assert.equal(r.structuredContent?.status, "exported", JSON.stringify(r.structuredContent));
    assert.ok(statSync(join(exportDir, "e2e.ifc")).size > 0);
    const again = await call("renga_export_ifc", { file_name: "e2e" });
    assert.equal(again.isError, true);
    assert.equal((again.structuredContent?.error as { code?: string } | undefined)?.code, "INVALID_ARGUMENT");
  });

  it("lists tools with input schemas", async () => {
    const { tools } = await client.listTools();
    assert.ok(tools.length >= 36);
    const list = tools.find((t) => t.name === "renga_get_elements");
    assert.ok(list?.inputSchema.properties && "types" in list.inputSchema.properties);
    assert.equal(tools.find((t) => t.name === "renga_delete_element")?.annotations?.destructiveHint, true);
  });

  it("reports connection status through the real bridge", async () => {
    const r = await call("renga_get_connection_status");
    assert.equal(r.isError, undefined);
    assert.equal(r.structuredContent?.connected, true);
    assert.equal((r.structuredContent?.bridge as { state: string }).state, "ready");
  });

  it("smoke flow: project info → elements → properties", async () => {
    const info = await call("renga_get_project_info");
    assert.equal(info.structuredContent?.project_type, "Project");
    const list = await call("renga_get_elements", { types: ["Wall"] });
    const elements = list.structuredContent?.elements as { id: number; name: string; level_name: string }[];
    assert.equal(elements.length, 2);
    assert.equal(elements[0]!.name, "Стена");
    const props = await call("renga_get_element_properties", { element_ids: [elements[0]!.id] });
    const items = props.structuredContent?.items as { properties: { name: string; unit: string | null; value: unknown }[] }[];
    const length = items[0]!.properties.find((p) => p.name === "Длина проектная");
    assert.equal(length?.unit, "mm");
    assert.equal(length?.value, 6000);
    // text content mirrors structured content
    assert.deepEqual(JSON.parse(props.content[0]!.text!), props.structuredContent);
  });

  it("dry run, apply and audit a property change end to end", async () => {
    const dry = await call("renga_set_element_properties", { items: [{ element_id: 11, property: "Код", value: "W-02" }], dry_run: true });
    assert.equal(dry.structuredContent?.status, "valid");
    const applied = await call("renga_set_element_property", { element_id: 11, property: "Код", value: "W-02" });
    assert.equal(applied.structuredContent?.status, "applied");
    const audit = await call("renga_audit_missing_properties", { properties: ["Код"], types: ["Wall"] });
    assert.equal((audit.structuredContent?.summary as { findings_total: number }).findings_total, 0);
    const dup = await call("renga_audit_duplicate_values", { field: { field: "mark" } });
    assert.equal((dup.structuredContent?.summary as { findings_total: number }).findings_total, 0);
  });

  it("returns structured errors from the bridge", async () => {
    const r = await call("renga_get_element_by_id", { element_id: 99999 });
    assert.equal(r.isError, true);
    assert.equal((r.structuredContent?.error as { code: string }).code, "NOT_FOUND");
    const bad = await call("renga_set_element_property", { element_id: 10, property: "Статус", value: "Нет такого", dry_run: true });
    const items = bad.structuredContent?.items as { error_code: string }[];
    assert.equal(items[0]!.error_code, "INVALID_ARGUMENT");
  });

  it("exports CSV inline", async () => {
    const r = await call("renga_export_data", { types: ["Wall"], quantities: ["NetVolume"] });
    const content = String(r.structuredContent?.content);
    assert.match(content, /quantity:NetVolume \[m3\]/);
    assert.equal(r.structuredContent?.rows, 2);
  });
});

describe("e2e: stdio transport with the real bridge binary", { skip: !dotnetAvailable || !existsSync(bridgeDll) || !existsSync(serverEntry) ? "requires dotnet, a built bridge (Release) and a built server (npm run build)" : false }, () => {
  it("speaks clean JSON-RPC over stdout and reports the platform status", async () => {
    const transport = new StdioClientTransport({
      command: process.execPath,
      args: [serverEntry],
      env: { ...process.env, RENGA_MCP_BRIDGE_PATH: bridgeDll, RENGA_MCP_LOG_LEVEL: "warn" } as Record<string, string>,
      stderr: "pipe",
    });
    const client = new Client({ name: "e2e-stdio", version: "1.0.0" });
    await client.connect(transport); // fails if anything but JSON-RPC reaches stdout before init
    try {
      const { tools } = await client.listTools();
      assert.ok(tools.some((t) => t.name === "renga_get_connection_status"));
      assert.ok(!tools.some((t) => t.name === "renga_delete_element"), "write tools are hidden by default");
      const r = (await client.callTool({ name: "renga_get_connection_status", arguments: {} })) as ToolResult;
      assert.equal(r.isError, undefined);
      if (process.platform === "win32") {
        assert.equal(r.structuredContent?.platform_supported, true);
      } else {
        assert.equal(r.structuredContent?.platform_supported, false);
        assert.equal(r.structuredContent?.connected, false);
        const p = (await client.callTool({ name: "renga_get_project_info", arguments: {} })) as ToolResult;
        assert.equal((p.structuredContent?.error as { code: string }).code, "PLATFORM_NOT_SUPPORTED");
      }
    } finally {
      await client.close();
    }
  });
});
