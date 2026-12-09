#!/usr/bin/env node
// Smoke test of the complete chain against a REAL Renga (Windows):
//   MCP client → renga-mcp-server (stdio) → bridge → Renga COM API.
// Prerequisites: Renga is running with a project open; the server and bridge are built.
// Steps: connect → connection status → project info → list elements → read properties of one
//        element (plus parameters and quantities) → close the session.
// Usage:  node scripts/smoke.mjs [--report smoke-report.json]
// Read-only: the smoke test never changes the model (write tools stay disabled).
import { existsSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const scriptDir = dirname(fileURLToPath(import.meta.url));
const serverRoot = resolve(scriptDir, "..");
const reportArg = process.argv.indexOf("--report");
const reportPath = reportArg > 0 ? resolve(process.argv[reportArg + 1]) : join(process.cwd(), `smoke-report-${new Date().toISOString().replace(/[:.]/g, "-")}.json`);

const steps = [];
const record = (name, ok, data) => {
  steps.push({ step: name, ok, ...data });
  const mark = ok ? "OK  " : "FAIL";
  process.stdout.write(`[${mark}] ${name}${data.summary ? " — " + data.summary : ""}\n`);
};

const env = { ...process.env, RENGA_MCP_ALLOW_WRITES: "0", RENGA_MCP_LOG_LEVEL: process.env.RENGA_MCP_LOG_LEVEL ?? "info" };
// Local build first, then the prebuilt single-file bundle.
// When this script itself runs as the bundled release/server/renga-mcp-smoke.mjs, the server bundle is its sibling.
const entry = [
  join(serverRoot, "dist", "index.js"),
  join(scriptDir, "renga-mcp-server.mjs"),
  join(serverRoot, "..", "release", "server", "renga-mcp-server.mjs"),
].find((p) => existsSync(p));
if (!entry) {
  process.stderr.write("Server is not built: run scripts\\build.ps1 (or use the prebuilt release folder).\n");
  process.exit(2);
}
const transport = new StdioClientTransport({ command: process.execPath, args: [entry], env, stderr: "pipe" });
const stderr = [];
transport.stderr?.on("data", (d) => stderr.push(String(d)));
const client = new Client({ name: "renga-mcp-smoke", version: "0.3.0" });

async function tool(name, args = {}) {
  const started = Date.now();
  const result = await client.callTool({ name, arguments: args });
  return { result, ms: Date.now() - started };
}

let exitCode = 0;
try {
  const t0 = Date.now();
  await client.connect(transport);
  const { tools } = await client.listTools();
  record("1-2. start server and connect (MCP initialize, tools/list)", true, { ms: Date.now() - t0, summary: `${tools.length} tools` });

  const status = await tool("renga_get_connection_status");
  const s = status.result.structuredContent ?? {};
  const statusOk = s.connected === true && s.has_project === true;
  record("3. connection status", statusOk, {
    ms: status.ms,
    summary: `connected=${s.connected} project=${s.has_project} api=${s.api_version} pid=${s.process_id}`,
    result: s,
  });
  if (!statusOk) {
    throw new Error("Renga is not connected or no project is open: " + (s.last_error ?? "see result"));
  }

  const app = await tool("renga_get_application_info");
  record("3a. application info", !app.result.isError, { ms: app.ms, summary: `${app.result.structuredContent?.product_name} ${app.result.structuredContent?.version}`, result: app.result.structuredContent });

  const project = await tool("renga_get_project_info");
  record("4. project info", !project.result.isError, { ms: project.ms, summary: String(project.result.structuredContent?.file_path ?? "(not saved)"), result: project.result.structuredContent });

  const list = await tool("renga_get_elements", { limit: 10 });
  const elements = list.result.structuredContent?.elements ?? [];
  record("5. list elements", !list.result.isError && elements.length > 0, {
    ms: list.ms,
    summary: `${list.result.structuredContent?.total_matched} objects, first: ${elements[0]?.type_name} #${elements[0]?.id}`,
    result: { total_matched: list.result.structuredContent?.total_matched, sample: elements.slice(0, 10) },
  });

  // Prefer an element placed on a level (exercises ILevelObject through GetInterfaceByName).
  const target = elements.find((e) => e.level_id !== null) ?? elements[0];
  if (target) {
    const props = await tool("renga_get_element_properties", { element_ids: [target.id], include_expressions: true });
    const p = props.result.structuredContent?.items?.[0]?.properties ?? [];
    record("6. element properties", !props.result.isError, { ms: props.ms, summary: `${p.length} properties of ${target.type_name} #${target.id}`, result: props.result.structuredContent });

    const pars = await tool("renga_get_element_parameters", { element_ids: [target.id], only_with_value: true });
    const pp = pars.result.structuredContent?.items?.[0]?.parameters ?? [];
    record("6a. element parameters", !pars.result.isError, { ms: pars.ms, summary: `${pp.length} parameters`, result: pars.result.structuredContent });

    const qty = await tool("renga_get_element_quantities", { element_ids: [target.id] });
    const q = qty.result.structuredContent?.items?.[0]?.quantities ?? [];
    record("6b. element quantities", !qty.result.isError, { ms: qty.ms, summary: `${q.length} quantities`, result: qty.result.structuredContent });

    const detail = await tool("renga_get_element_by_id", { element_id: target.id, include: ["materials", "geometry"] });
    record("6c. element details (materials, geometry)", !detail.result.isError, { ms: detail.ms, result: detail.result.structuredContent ?? detail.result.content });

    // 0.3.0: record calls through the vtable (baseline, mesh bounding box) and interface inspection.
    const geo = await tool("renga_get_element_geometry", { element_id: target.id, with_bounding_box: true, max_vertices: 20000 });
    const g = geo.result.structuredContent?.geometry;
    record("6e. geometry with baseline and mesh bounding box", !geo.result.isError, {
      ms: geo.ms,
      summary: `baseline: ${g?.baseline?.status ?? "none"}, bounding_box: ${g?.bounding_box?.status ?? "none"}`,
      result: geo.result.structuredContent,
    });
    const itf = await tool("renga_inspect_element", { element_id: target.id });
    record("6f. supported interfaces", !itf.result.isError, {
      ms: itf.ms,
      summary: `${itf.result.structuredContent?.supported_interfaces?.length ?? 0} interfaces`,
      result: itf.result.structuredContent,
    });
  }

  const levels = await tool("renga_get_levels", { count_objects: false });
  record("6d. levels (ILevel via GetInterfaceByName)", !levels.result.isError, { ms: levels.ms, summary: `${levels.result.structuredContent?.count} levels`, result: levels.result.structuredContent });
} catch (e) {
  exitCode = 1;
  record("error", false, { summary: e.message });
} finally {
  try {
    await client.close();
    record("7. close session", true, {});
  } catch (e) {
    record("7. close session", false, { summary: e.message });
  }
}

const failed = steps.filter((s) => !s.ok).length;
if (failed > 0) {
  exitCode = 1;
}
writeFileSync(reportPath, JSON.stringify({ date: new Date().toISOString(), node: process.version, steps, server_stderr_tail: stderr.join("").split("\n").slice(-60) }, null, 2), "utf8");
process.stdout.write(`\n${steps.length - failed}/${steps.length} steps passed. Report: ${reportPath}\n`);
process.exit(exitCode);
