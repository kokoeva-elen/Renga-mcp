import assert from "node:assert/strict";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { describe, it } from "node:test";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { allTools } from "../src/tools/index.js";
import { annotationsFor, registerTools, runTool, successResult, type ToolDefinition } from "../src/tools/framework.js";
import { FakeBridge, toolContext } from "./helpers.js";

const tool = (name: string): ToolDefinition => {
  const t = allTools.find((x) => x.name === name);
  assert.ok(t, "tool " + name);
  return t;
};

type Structured = Record<string, unknown> & { error?: { code: string; message: string; hint?: string } };
const structured = (r: Awaited<ReturnType<typeof runTool>>): Structured => r.structuredContent as Structured;

describe("tool catalogue", () => {
  it("exposes the required tools with unique names and descriptions", () => {
    const names = allTools.map((t) => t.name);
    assert.equal(new Set(names).size, names.length);
    for (const required of [
      "renga_get_connection_status", "renga_get_application_info", "renga_get_project_info", "renga_get_model_summary",
      "renga_get_active_selection", "renga_get_elements", "renga_get_element_by_id", "renga_get_element_properties",
      "renga_get_element_parameters", "renga_get_element_quantities", "renga_get_element_materials", "renga_get_element_geometry",
      "renga_get_levels", "renga_get_spaces", "renga_get_categories", "renga_get_object_types", "renga_get_materials",
      "renga_get_project_properties", "renga_get_model_statistics", "renga_search_elements",
      "renga_set_element_property", "renga_set_element_properties", "renga_create_element", "renga_delete_element",
      "renga_create_custom_property", "renga_assign_property", "renga_update_element", "renga_save_project", "renga_export_data",
      "renga_audit_missing_properties", "renga_audit_duplicate_values", "renga_audit_element_classification",
      "renga_audit_materials", "renga_audit_model_consistency", "renga_run_custom_audit", "renga_export_ifc",
      "renga_inspect_element", "renga_move_elements", "renga_get_ports", "renga_connect_mep_system", "renga_set_roof_slopes", "renga_set_element_style", "renga_create_style", "renga_get_style_parameters", "renga_set_style_parameters",
    ]) {
      assert.ok(names.includes(required), "missing " + required);
    }
    for (const t of allTools) {
      assert.match(t.name, /^renga_[a-z_]+$/);
      assert.ok(t.description.length > 40, t.name + " needs a description");
    }
  });

  it("marks read tools read-only and the delete tool destructive", () => {
    assert.equal(annotationsFor(tool("renga_get_elements")).readOnlyHint, true);
    assert.equal(annotationsFor(tool("renga_delete_element")).destructiveHint, true);
    assert.equal(annotationsFor(tool("renga_set_element_property")).readOnlyHint, false);
  });

  it("does not register write tools when writes are disabled", () => {
    const server = new McpServer({ name: "t", version: "0" });
    const readOnly = registerTools(server, allTools, toolContext(new FakeBridge(), { allowWrites: false }));
    assert.ok(!readOnly.includes("renga_delete_element"));
    assert.ok(readOnly.includes("renga_get_elements"));
    assert.ok(readOnly.includes("renga_export_data"));
    assert.ok(readOnly.includes("renga_export_ifc"), "IFC export does not change the model");
    assert.ok(readOnly.includes("renga_inspect_element"));
    assert.ok(!readOnly.includes("renga_move_elements"));
    assert.ok(readOnly.includes("renga_get_ports"));
    assert.ok(!readOnly.includes("renga_connect_mep_system"), "preview runs an operation in Renga, so it needs writes enabled");
    assert.ok(!readOnly.includes("renga_set_roof_slopes"));
    assert.equal(readOnly.length, 31);
    assert.equal(allTools.length, 45);
    const server2 = new McpServer({ name: "t", version: "0" });
    const all = registerTools(server2, allTools, toolContext(new FakeBridge(), { allowWrites: true }));
    assert.equal(all.length, allTools.length);
  });
});

describe("argument validation and mapping", () => {
  it("rejects invalid arguments with INVALID_ARGUMENT", async () => {
    const ctx = toolContext(new FakeBridge());
    const r = await runTool(tool("renga_get_element_properties"), { element_ids: [] }, ctx);
    assert.equal(r.isError, true);
    assert.equal(structured(r).error?.code, "INVALID_ARGUMENT");
    const r2 = await runTool(tool("renga_get_elements"), { limit: 5000 }, ctx);
    assert.equal(structured(r2).error?.code, "INVALID_ARGUMENT");
    const r3 = await runTool(tool("renga_get_element_by_id"), { element_id: -3 }, ctx);
    assert.equal(structured(r3).error?.code, "INVALID_ARGUMENT");
  });

  it("requires exactly one of element_id / unique_id", async () => {
    const ctx = toolContext(new FakeBridge().on("elements.get", () => ({})));
    const none = await runTool(tool("renga_get_element_by_id"), {}, ctx);
    assert.equal(structured(none).error?.code, "INVALID_ARGUMENT");
    const both = await runTool(tool("renga_get_element_by_id"), { element_id: 1, unique_id: "f1a805ff-573d-f46b-ffba-57f4bccaa6ed" }, ctx);
    assert.equal(structured(both).error?.code, "INVALID_ARGUMENT");
    const ok = await runTool(tool("renga_get_element_by_id"), { unique_id: "{F1A805FF-573D-F46B-FFBA-57F4BCCAA6ED}" }, ctx);
    assert.equal(ok.isError, undefined);
  });

  it("maps list arguments to the bridge with defaults applied", async () => {
    const bridge = new FakeBridge().on("elements.list", () => ({ total_matched: 0, elements: [] }));
    const r = await runTool(tool("renga_get_elements"), { types: ["Wall"] }, toolContext(bridge));
    assert.equal(r.isError, undefined);
    assert.deepEqual(bridge.last().params, { types: ["Wall"], offset: 0, limit: 100, count_total: true });
    assert.equal((r.content[0] as { text: string }).text, JSON.stringify({ total_matched: 0, elements: [] }));
  });

  it("validates search conditions", async () => {
    const bridge = new FakeBridge().on("elements.search", (p) => p);
    const ok = await runTool(tool("renga_search_elements"), { conditions: [{ field: "property", key: "Марка", op: "empty" }] }, toolContext(bridge));
    assert.equal(ok.isError, undefined);
    const bad = await runTool(tool("renga_search_elements"), { conditions: [{ field: "color", op: "equals", value: 1 }] }, toolContext(bridge));
    assert.equal(structured(bad).error?.code, "INVALID_ARGUMENT");
  });

  it("returns an empty result as a normal success", async () => {
    const bridge = new FakeBridge().on("levels.list", () => ({ count: 0, levels: [] }));
    const r = await runTool(tool("renga_get_levels"), {}, toolContext(bridge));
    assert.deepEqual(structured(r), { count: 0, levels: [] });
  });

  it("converts bridge errors into tool errors with hints", async () => {
    const { ToolError } = await import("../src/errors/codes.js");
    const bridge = new FakeBridge().on("project.info", () => {
      throw new ToolError("NO_PROJECT", "No project is open in Renga.");
    });
    const r = await runTool(tool("renga_get_project_info"), {}, toolContext(bridge));
    assert.equal(r.isError, true);
    assert.equal(structured(r).error?.code, "NO_PROJECT");
    assert.match(structured(r).error?.hint ?? "", /Open a project/);
    assert.match((r.content[0] as { text: string }).text, /^NO_PROJECT: /);
  });

  it("reports unexpected exceptions as INTERNAL_ERROR", async () => {
    const bridge = new FakeBridge().on("model.summary", () => {
      throw new TypeError("boom");
    });
    const r = await runTool(tool("renga_get_model_summary"), {}, toolContext(bridge));
    assert.equal(structured(r).error?.code, "INTERNAL_ERROR");
  });

  it("connection status degrades gracefully when the bridge is unavailable", async () => {
    const { ToolError } = await import("../src/errors/codes.js");
    const bridge = new FakeBridge().on("connection.status", () => {
      throw new ToolError("BRIDGE_UNAVAILABLE", "not built");
    });
    const r = await runTool(tool("renga_get_connection_status"), {}, toolContext(bridge));
    assert.equal(r.isError, undefined);
    assert.equal(structured(r).connected, false);
    assert.match(String(structured(r).last_error), /BRIDGE_UNAVAILABLE/);
  });

  it("refuses oversized results", () => {
    const r = successResult({ data: "x".repeat(2000) }, 100);
    assert.equal(r.isError, true);
    assert.equal((r.structuredContent as Structured).error?.code, "LIMIT_EXCEEDED");
  });
});

describe("write tools", () => {
  const okWrite = (p: Record<string, unknown>) => ({ dry_run: p.dry_run, status: p.dry_run ? "valid" : "applied", items: p.items ?? [] });

  it("sends a single property change as an atomic batch marked as write", async () => {
    const bridge = new FakeBridge().on("properties.set", okWrite);
    const r = await runTool(tool("renga_set_element_property"), { element_id: 10, property: "Код", value: "A-1" }, toolContext(bridge));
    assert.equal(r.isError, undefined);
    assert.deepEqual(bridge.last().params, { mode: "atomic", items: [{ element_id: 10, property: "Код", value: "A-1", reset: false }], dry_run: false });
    assert.deepEqual(bridge.last().options, { write: true });
  });

  it("dry runs are not marked as writes", async () => {
    const bridge = new FakeBridge().on("properties.set", okWrite);
    await runTool(tool("renga_set_element_property"), { element_id: 10, property: "Код", value: 1, dry_run: true }, toolContext(bridge));
    assert.deepEqual(bridge.last().options, { write: false });
  });

  it("requires value or reset", async () => {
    const r = await runTool(tool("renga_set_element_property"), { element_id: 10, property: "Код" }, toolContext(new FakeBridge()));
    assert.equal(structured(r).error?.code, "INVALID_ARGUMENT");
  });

  it("requires confirmation for large batches, deletes and saves", async () => {
    const bridge = new FakeBridge().on("properties.set", okWrite).on("elements.delete", okWrite).on("project.save", okWrite);
    const ctx = toolContext(bridge, { confirmBatchAbove: 2 });
    const items = [1, 2, 3].map((i) => ({ element_id: i, property: "Код", value: "x" }));
    const big = await runTool(tool("renga_set_element_properties"), { items }, ctx);
    assert.equal(structured(big).error?.code, "CONFIRMATION_REQUIRED");
    const dry = await runTool(tool("renga_set_element_properties"), { items, dry_run: true }, ctx);
    assert.equal(dry.isError, undefined);
    const confirmed = await runTool(tool("renga_set_element_properties"), { items, confirm: true }, ctx);
    assert.equal(confirmed.isError, undefined);

    const delDefault = await runTool(tool("renga_delete_element"), { element_ids: [5] }, ctx);
    assert.equal(structured(delDefault).dry_run, true, "delete defaults to dry run");
    const delNoConfirm = await runTool(tool("renga_delete_element"), { element_ids: [5], dry_run: false }, ctx);
    assert.equal(structured(delNoConfirm).error?.code, "CONFIRMATION_REQUIRED");
    const save = await runTool(tool("renga_save_project"), {}, ctx);
    assert.equal(structured(save).error?.code, "CONFIRMATION_REQUIRED");
  });

  it("passes coordinates to create and guards moves with dry run and confirm", async () => {
    const seen: Record<string, unknown>[] = [];
    const bridge = new FakeBridge()
      .on("elements.create", (p) => {
        seen.push(p);
        return { dry_run: p.dry_run, status: "valid" };
      })
      .on("elements.move", (p) => {
        seen.push(p);
        return { dry_run: p.dry_run, status: p.dry_run ? "valid" : "applied" };
      });
    const ctx = toolContext(bridge);
    const wall = await runTool(
      tool("renga_create_element"),
      { type: "Wall", host_object_id: 3, baseline: { start: { x: 0, y: 0 }, end: { x: 6000, y: 0 } }, dry_run: true },
      ctx,
    );
    assert.equal(wall.isError, undefined);
    assert.deepEqual(seen[0]?.baseline, { start: { x: 0, y: 0 }, end: { x: 6000, y: 0 } });
    await runTool(tool("renga_create_element"), { type: "Column", host_object_id: 3, placement: { x: 100, y: 200 }, dry_run: true }, ctx);
    assert.deepEqual(seen[1]?.placement, { x: 100, y: 200, z: 0, rotation_deg: 0 });
    const tooFar = await runTool(tool("renga_create_element"), { type: "Column", placement: { x: 1e9, y: 0 } }, ctx);
    assert.equal(structured(tooFar).error?.code, "INVALID_ARGUMENT");

    const moveDefault = await runTool(tool("renga_move_elements"), { element_ids: [5], dx: 1000 }, ctx);
    assert.equal(structured(moveDefault).dry_run, true, "move defaults to dry run");
    assert.deepEqual(seen[2], { element_ids: [5], dx: 1000, dy: 0, dz: 0, dry_run: true });
    const moveNoConfirm = await runTool(tool("renga_move_elements"), { element_ids: [5], dx: 1000, dry_run: false }, ctx);
    assert.equal(structured(moveNoConfirm).error?.code, "CONFIRMATION_REQUIRED");
    const moved = await runTool(tool("renga_move_elements"), { element_ids: [5], dx: 1000, dry_run: false, confirm: true }, ctx);
    assert.equal(structured(moved).status, "applied");
  });

  it("guards MEP connections and roof slopes with dry run, preview and confirm", async () => {
    const seen: Record<string, unknown>[] = [];
    const bridge = new FakeBridge()
      .on("mep.connect", (p) => {
        seen.push(p);
        return { dry_run: p.dry_run, status: p.preview ? "preview_succeeded" : p.dry_run ? "valid" : "applied" };
      })
      .on("roof.set_slopes", (p) => {
        seen.push(p);
        return { dry_run: p.dry_run, status: p.dry_run ? "valid" : "applied" };
      });
    const ctx = toolContext(bridge);
    const base = { system_category: "DomesticColdWater", source: { element_id: 71, port: 0 }, target: { element_id: 70, port: 0 }, styles_main: [5] };
    const dry = await runTool(tool("renga_connect_mep_system"), base, ctx);
    assert.equal(structured(dry).status, "valid");
    assert.deepEqual(seen[0], { ...base, dry_run: true });
    const preview = await runTool(tool("renga_connect_mep_system"), { ...base, preview: true }, ctx);
    assert.equal(structured(preview).status, "preview_succeeded");
    assert.equal(seen[1]?.preview, true);
    assert.equal(seen[1]?.dry_run, true);
    const noConfirm = await runTool(tool("renga_connect_mep_system"), { ...base, dry_run: false }, ctx);
    assert.equal(structured(noConfirm).error?.code, "CONFIRMATION_REQUIRED");
    const applied = await runTool(tool("renga_connect_mep_system"), { ...base, dry_run: false, confirm: true }, ctx);
    assert.equal(structured(applied).status, "applied");
    const badCategory = await runTool(tool("renga_connect_mep_system"), { ...base, system_category: "Steam" }, ctx);
    assert.equal(structured(badCategory).error?.code, "INVALID_ARGUMENT");
    const badPort = await runTool(tool("renga_connect_mep_system"), { ...base, source: { element_id: 71, port: -2 } }, ctx);
    assert.equal(structured(badPort).error?.code, "INVALID_ARGUMENT");

    const edges = [{ index: 1, shape: "gable" }, { index: 0, slope_angle: 35 }];
    const roofDry = await runTool(tool("renga_set_roof_slopes"), { element_id: 80, edges }, ctx);
    assert.equal(structured(roofDry).dry_run, true, "roof slopes default to dry run");
    const roofNoConfirm = await runTool(tool("renga_set_roof_slopes"), { element_id: 80, edges, dry_run: false }, ctx);
    assert.equal(structured(roofNoConfirm).error?.code, "CONFIRMATION_REQUIRED");
    const roofSteep = await runTool(tool("renga_set_roof_slopes"), { element_id: 80, edges: [{ index: 0, slope_angle: 95 }] }, ctx);
    assert.equal(structured(roofSteep).error?.code, "INVALID_ARGUMENT");
  });

  it("passes style choices and guards style changes with confirm", async () => {
    const seen: Record<string, unknown>[] = [];
    const bridge = new FakeBridge()
      .on("elements.create", (p) => { seen.push(p); return { dry_run: p.dry_run, status: "valid" }; })
      .on("styles.assign", (p) => { seen.push(p); return { dry_run: p.dry_run, status: p.dry_run ? "valid" : "applied" }; })
      .on("styles.create", (p) => { seen.push(p); return { dry_run: p.dry_run, status: p.dry_run ? "valid" : "applied" }; });
    const ctx = toolContext(bridge);
    await runTool(tool("renga_create_element"), { type: "Door", host_object_id: 10, style: "Двупольная", dry_run: true }, ctx);
    assert.equal(seen[0]?.style, "Двупольная");
    const assignDry = await runTool(tool("renga_set_element_style"), { element_ids: [20], style: 502 }, ctx);
    assert.equal(structured(assignDry).status, "valid");
    const assignNoConfirm = await runTool(tool("renga_set_element_style"), { element_ids: [20], style: "none", dry_run: false }, ctx);
    assert.equal(structured(assignNoConfirm).error?.code, "CONFIRMATION_REQUIRED");
    const created = await runTool(tool("renga_create_style"), { collection: "DoorStyles", name: "Входная", experimental: true, dry_run: false, confirm: true }, ctx);
    assert.equal(structured(created).status, "applied");
    assert.equal(seen[2]?.experimental, true);
    const badCollection = await runTool(tool("renga_create_style"), { collection: "SystemStyles", name: "X" }, ctx);
    assert.equal(structured(badCollection).error?.code, "INVALID_ARGUMENT");
  });

  it("limits delete batches to 50 objects", async () => {
    const r = await runTool(tool("renga_delete_element"), { element_ids: Array.from({ length: 51 }, (_, i) => i + 1) }, toolContext(new FakeBridge()));
    assert.equal(structured(r).error?.code, "INVALID_ARGUMENT");
  });

  it("refuses a repeated request_id and journals applied changes", async () => {
    const dir = mkdtempSync(join(tmpdir(), "renga-journal-"));
    const journal = join(dir, "changes.jsonl");
    const bridge = new FakeBridge().on("properties.set", okWrite);
    const ctx = toolContext(bridge, { journalPath: journal });
    const args = { element_id: 10, property: "Код", value: "A", request_id: "req-00000001" };
    const first = await runTool(tool("renga_set_element_property"), args, ctx);
    assert.equal(structured(first).journal, journal);
    const second = await runTool(tool("renga_set_element_property"), args, ctx);
    assert.equal(structured(second).error?.code, "DUPLICATE_REQUEST");
    assert.equal(bridge.calls.length, 1);
    const lines = readFileSync(journal, "utf8").trim().split("\n");
    assert.equal(lines.length, 1);
    const entry = JSON.parse(lines[0]!);
    assert.equal(entry.tool, "renga_set_element_property");
    assert.equal(entry.request_id, "req-00000001");
    assert.equal(entry.status, "applied");
  });

  it("keeps the request_id after a timeout so a blind retry is refused", async () => {
    const { ToolError } = await import("../src/errors/codes.js");
    const bridge = new FakeBridge().on("elements.delete", () => {
      throw new ToolError("TIMEOUT", "late");
    });
    const ctx = toolContext(bridge);
    const args = { element_ids: [5], dry_run: false, confirm: true, request_id: "req-timeout-1" };
    assert.equal(structured(await runTool(tool("renga_delete_element"), args, ctx)).error?.code, "TIMEOUT");
    assert.equal(structured(await runTool(tool("renga_delete_element"), args, ctx)).error?.code, "DUPLICATE_REQUEST");
  });

  it("releases the request_id after a definite failure", async () => {
    const { ToolError } = await import("../src/errors/codes.js");
    let fail = true;
    const bridge = new FakeBridge().on("properties.assign", (p) => {
      if (fail) {
        throw new ToolError("NOT_FOUND", "no property");
      }
      return okWrite(p);
    });
    const ctx = toolContext(bridge);
    const args = { property: "Код", types: ["Wall"], request_id: "req-assign-1" };
    assert.equal(structured(await runTool(tool("renga_assign_property"), args, ctx)).error?.code, "NOT_FOUND");
    fail = false;
    assert.equal((await runTool(tool("renga_assign_property"), args, ctx)).isError, undefined);
  });

  it("maps update_element parameters to parameters.set items", async () => {
    const bridge = new FakeBridge().on("parameters.set", okWrite);
    await runTool(tool("renga_update_element"), { element_id: 7, parameters: [{ parameter: "WallHeight", value: 3200 }] }, toolContext(bridge));
    assert.deepEqual(bridge.last().params.items, [{ element_id: 7, parameter: "WallHeight", value: 3200 }]);
  });

  it("refuses to run write tools when writes are disabled", async () => {
    const r = await runTool(tool("renga_create_element"), { type: "Column" }, toolContext(new FakeBridge(), { allowWrites: false }));
    assert.equal(structured(r).error?.code, "WRITES_DISABLED");
  });
});

describe("IFC export tool", () => {
  const exported = (params: Record<string, unknown>) => ({ status: params.dry_run ? "valid" : "exported", file_path: params.file_path });

  it("requires RENGA_MCP_EXPORT_DIR", async () => {
    const r = await runTool(tool("renga_export_ifc"), { file_name: "model" }, toolContext(new FakeBridge().on("project.export_ifc", exported)));
    assert.equal(structured(r).error?.code, "EXPORT_NOT_CONFIGURED");
  });

  it("writes into the export directory, resolves mapping files by name and uses the IFC timeout", async () => {
    const exportDir = mkdtempSync(join(tmpdir(), "renga-ifc-out-"));
    const mappingDir = mkdtempSync(join(tmpdir(), "renga-ifc-map-"));
    writeFileSync(join(mappingDir, "export_attr_qto_pset.json"), "{}");
    const bridge = new FakeBridge().on("project.export_ifc", exported);
    const ctx = toolContext(bridge, { exportDir, ifcMappingDir: mappingDir, ifcExportTimeoutMs: 600_000 });
    const r = await runTool(
      tool("renga_export_ifc"),
      { file_name: "Корпус 1", parameter_mapping_file: "export_attr_qto_pset.json", voids_as_reference: true },
      ctx,
    );
    assert.equal(structured(r).status, "exported");
    const call = bridge.last();
    assert.equal(call.method, "project.export_ifc");
    assert.equal(call.params.file_path, join(exportDir, "Корпус 1.ifc"));
    assert.equal(call.params.parameter_mapping_file, join(mappingDir, "export_attr_qto_pset.json"));
    assert.equal(call.params.voids_as_reference, true);
    assert.equal(call.params.ifc_version, "IFC4");
    assert.ok(!("approximate_curves" in call.params), "options not given keep Renga's defaults");
    assert.equal((call.options as { timeoutMs?: number } | undefined)?.timeoutMs, 600_000);
  });

  it("rejects paths, missing mapping files and an unconfigured mapping directory", async () => {
    const exportDir = mkdtempSync(join(tmpdir(), "renga-ifc-out-"));
    const mappingDir = mkdtempSync(join(tmpdir(), "renga-ifc-map-"));
    const bridge = new FakeBridge().on("project.export_ifc", exported);
    const ctx = toolContext(bridge, { exportDir, ifcMappingDir: mappingDir });
    const traversal = await runTool(tool("renga_export_ifc"), { file_name: "m", type_mapping_file: "../secret.json" }, ctx);
    assert.equal(structured(traversal).error?.code, "INVALID_ARGUMENT");
    const missing = await runTool(tool("renga_export_ifc"), { file_name: "m", layer_mapping_file: "layers.json" }, ctx);
    assert.equal(structured(missing).error?.code, "NOT_FOUND");
    const badName = await runTool(tool("renga_export_ifc"), { file_name: "../m" }, ctx);
    assert.equal(structured(badName).error?.code, "INVALID_ARGUMENT");
    const noDir = await runTool(tool("renga_export_ifc"), { file_name: "m", parameter_mapping_file: "p.json" }, toolContext(bridge, { exportDir }));
    assert.equal(structured(noDir).error?.code, "EXPORT_NOT_CONFIGURED");
    assert.equal(bridge.calls.length, 0, "nothing reaches Renga when validation fails");
  });
});

describe("export tool", () => {
  const snapshot = () => ({
    total_matched: 2,
    has_more: false,
    units: { length: "mm" },
    elements: [
      { id: 10, unique_id: "u1", type_id: "t", type_name: "Wall", name: "Стена; наружная", level_id: 1, level_name: "Этаж 1", mark: "=SUM(A1)",
        properties: { Код: { exists: true, has_value: true, value: "W-01" } }, quantities: { NetVolume: { exists: true, has_value: true, value: 1.25, unit: "m3" } } },
      { id: 11, unique_id: "u2", type_id: "t", type_name: "Wall", name: "Стена", level_id: 2, level_name: "Этаж 2", mark: null,
        properties: { Код: { exists: true, has_value: false } }, quantities: { NetVolume: { exists: false } } },
    ],
  });

  it("exports CSV inline with BOM, units in headers and injection protection", async () => {
    const bridge = new FakeBridge().on("model.snapshot", snapshot);
    const r = await runTool(tool("renga_export_data"), { properties: ["Код"], quantities: ["NetVolume"], types: ["Wall"] }, toolContext(bridge));
    const content = String(structured(r).content);
    assert.ok(content.startsWith("﻿"));
    const lines = content.slice(1).trim().split("\r\n");
    assert.equal(lines[0], "id;unique_id;type_name;name;level_name;mark;property:Код;quantity:NetVolume [m3]");
    assert.equal(lines[1], '10;u1;Wall;"Стена; наружная";Этаж 1;\'=SUM(A1);W-01;1.25');
    assert.equal(lines[2], "11;u2;Wall;Стена;Этаж 2;;;");
    assert.deepEqual(bridge.last().params.types, ["Wall"]);
  });

  it("exports JSON rows", async () => {
    const bridge = new FakeBridge().on("model.snapshot", snapshot);
    const r = await runTool(tool("renga_export_data"), { format: "json", properties: ["Код"] }, toolContext(bridge));
    const parsed = JSON.parse(String(structured(r).content));
    assert.equal(parsed.rows, 2);
    assert.equal(parsed.elements[0]["property:Код"], "W-01");
  });

  it("writes files only inside the export directory and never overwrites by default", async () => {
    const dir = mkdtempSync(join(tmpdir(), "renga-export-"));
    const bridge = new FakeBridge().on("model.snapshot", snapshot);
    const ctx = toolContext(bridge, { exportDir: dir });
    const r = await runTool(tool("renga_export_data"), { destination: "file", file_name: "стены" }, ctx);
    assert.equal(structured(r).file_path, join(dir, "стены.csv"));
    const again = await runTool(tool("renga_export_data"), { destination: "file", file_name: "стены" }, ctx);
    assert.equal(structured(again).error?.code, "INVALID_ARGUMENT");
    const traversal = await runTool(tool("renga_export_data"), { destination: "file", file_name: "../evil" }, ctx);
    assert.equal(structured(traversal).error?.code, "INVALID_ARGUMENT");
    const noDir = await runTool(tool("renga_export_data"), { destination: "file" }, toolContext(bridge));
    assert.equal(structured(noDir).error?.code, "EXPORT_NOT_CONFIGURED");
  });

  it("pages through large snapshots", async () => {
    let calls = 0;
    const bridge = new FakeBridge().on("model.snapshot", (p) => {
      calls++;
      const offset = Number(p.offset);
      const rows = Array.from({ length: Math.min(Number(p.limit), 2500 - offset) }, (_, i) => ({
        id: offset + i + 1, unique_id: "u", type_id: "t", type_name: "Wall", name: "w", level_id: null, level_name: null,
      }));
      return { total_matched: 2500, has_more: offset + rows.length < 2500, elements: rows };
    });
    const r = await runTool(tool("renga_export_data"), { format: "json", max_elements: 2500 }, toolContext(bridge, { maxResultChars: 10_000_000 }));
    assert.equal(structured(r).rows, 2500);
    assert.equal(calls, 3);
  });
});

describe("custom audit rule files", () => {
  it("loads rule sets only by file name from the rules directory", async () => {
    const dir = mkdtempSync(join(tmpdir(), "renga-rules-"));
    writeFileSync(join(dir, "basic.json"), JSON.stringify({ name: "basic", rules: [{ kind: "required", id: "mark", fields: [{ field: "mark" }] }] }));
    writeFileSync(join(dir, "broken.json"), "{ not json");
    const bridge = new FakeBridge().on("model.snapshot", () => ({
      total_matched: 1, has_more: false, elements: [{ id: 1, unique_id: "u", type_id: "t", type_name: "Wall", name: "w", level_id: null, level_name: null, mark: null }],
    }));
    const ctx = toolContext(bridge, { rulesDir: dir });
    const r = await runTool(tool("renga_run_custom_audit"), { rules_file: "basic.json" }, ctx);
    assert.equal((structured(r).summary as { findings_total: number }).findings_total, 1);
    assert.equal(structured(await runTool(tool("renga_run_custom_audit"), { rules_file: "../basic.json" }, ctx)).error?.code, "INVALID_ARGUMENT");
    assert.equal(structured(await runTool(tool("renga_run_custom_audit"), { rules_file: "broken.json" }, ctx)).error?.code, "INVALID_ARGUMENT");
    assert.equal(structured(await runTool(tool("renga_run_custom_audit"), { rules_file: "missing.json" }, ctx)).error?.code, "NOT_FOUND");
    assert.equal(structured(await runTool(tool("renga_run_custom_audit"), { rules_file: "basic.json" }, toolContext(bridge))).error?.code, "NOT_SUPPORTED");
  });

  it("rejects normative rules without a reference", async () => {
    const r = await runTool(
      tool("renga_run_custom_audit"),
      { rule_set: { name: "x", rules: [{ kind: "required", id: "r", normative: true, fields: [{ field: "mark" }] }] } },
      toolContext(new FakeBridge()),
    );
    assert.equal(structured(r).error?.code, "INVALID_ARGUMENT");
  });
});
