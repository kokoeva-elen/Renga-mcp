import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { evaluateCondition, readField, safeRegex } from "../src/audit/conditions.js";
import { runAudit, snapshotRequestFor } from "../src/audit/engine.js";
import { ruleSchema, type Rule, type SnapshotElement } from "../src/audit/types.js";
import { allTools } from "../src/tools/index.js";
import { runTool } from "../src/tools/framework.js";
import { FakeBridge, toolContext } from "./helpers.js";

const rule = (r: Record<string, unknown>): Rule => ruleSchema.parse(r);

function el(id: number, over: Partial<SnapshotElement> = {}): SnapshotElement {
  return { id, unique_id: "u" + id, type_id: "type", type_name: "Wall", name: "Стена", level_id: 1, level_name: "Этаж 1", mark: null, ...over };
}

const prop = (value: unknown, exists = true) => (exists ? { exists: true, has_value: value !== null, value } : { exists: false });

describe("audit conditions", () => {
  it("reads fields from snapshot rows", () => {
    const e = el(1, { mark: "НС-1", properties: { Код: prop("A") }, parameters: { WallHeight: prop(3000) }, quantities: { NetVolume: prop(null) } });
    assert.deepEqual(readField(e, { field: "mark" }), { exists: true, value: "НС-1" });
    assert.deepEqual(readField(e, { field: "property", key: "Код" }), { exists: true, value: "A" });
    assert.deepEqual(readField(e, { field: "property", key: "Нет" }), { exists: false, value: null });
    assert.deepEqual(readField(e, { field: "quantity", key: "NetVolume" }), { exists: true, value: null });
    assert.deepEqual(readField(el(2, { level_name: null }), { field: "level" }), { exists: false, value: null });
  });

  it("matches the bridge operator semantics", () => {
    const v = (value: unknown, exists = true) => ({ exists, value });
    assert.equal(evaluateCondition("equals", v("стена"), "СТЕНА"), true);
    assert.equal(evaluateCondition("equals", v("стена"), "СТЕНА", true), false);
    assert.equal(evaluateCondition("equals", v(0.1 + 0.2), 0.3), true);
    assert.equal(evaluateCondition("gt", v("3000"), 2999), true);
    assert.equal(evaluateCondition("lt", v("abc"), 5), false);
    assert.equal(evaluateCondition("in", v("B"), ["a", "b"]), true);
    assert.equal(evaluateCondition("not_equals", v(null, false), "x"), true);
    assert.equal(evaluateCondition("equals", v(null, false), "x"), false);
    assert.equal(evaluateCondition("empty", v("  "), undefined), true);
    assert.equal(evaluateCondition("regex", v("НС-01"), "^нс-\\d+$"), true);
    assert.throws(() => evaluateCondition("equals", v("x"), undefined));
    assert.throws(() => evaluateCondition("gt", v(1), "a"));
  });

  it("rejects dangerous regular expressions", () => {
    assert.throws(() => safeRegex("(a+)+$", "u"), /nested quantifiers/);
    assert.throws(() => safeRegex("(", "u"), /Invalid regular expression/);
    assert.throws(() => safeRegex("a".repeat(501), "u"), /too long/);
    assert.ok(safeRegex("^[А-Я]{2}-\\d+$", "u").test("НС-1"));
  });
});

describe("audit engine", () => {
  it("reports missing and empty required fields", () => {
    const r = runAudit(
      [rule({ kind: "required", id: "req", fields: [{ field: "property", key: "Код" }, { field: "mark" }] })],
      // mark "" = supported but empty; mark null = the object type has no mark (IObjectWithMark not supported)
      [el(1, { mark: "A", properties: { Код: prop("X") } }), el(2, { mark: "", properties: { Код: prop(null) } }), el(3, { mark: null, properties: {} })],
    );
    const codes = r.findings.map((f) => `${f.element_id}:${f.rule_code}:${f.field}`);
    assert.deepEqual(codes.sort(), ["2:EMPTY_VALUE:mark", "2:EMPTY_VALUE:property:Код", "3:MISSING_FIELD:mark", "3:MISSING_FIELD:property:Код"].sort());
    assert.equal(r.summary.elements_checked, 3);
    assert.equal(r.findings[0]!.normative, false);
  });

  it("finds duplicates per scope and ignores empty values", () => {
    const rows = [el(1, { mark: "Д-1" }), el(2, { mark: "д-1" }), el(3, { mark: "Д-1", level_id: 2 }), el(4, { mark: null }), el(5, { mark: null })];
    const model = runAudit([rule({ kind: "unique", id: "u", field: { field: "mark" } })], rows);
    assert.deepEqual(model.findings.map((f) => f.element_id), [1, 2, 3]);
    const perLevel = runAudit([rule({ kind: "unique", id: "u", field: { field: "mark" }, scope: "level" })], rows);
    assert.deepEqual(perLevel.findings.map((f) => f.element_id), [1, 2]);
  });

  it("checks patterns and allowed values", () => {
    const rows = [el(1, { properties: { К: prop("21.10.10") } }), el(2, { properties: { К: prop("abc") } }), el(3, { properties: { К: prop(null) } })];
    const pattern = runAudit([rule({ kind: "pattern", id: "p", field: { field: "property", key: "К" }, pattern: "^\\d{2}(\\.\\d{2})+$" })], rows);
    assert.deepEqual(pattern.findings.map((f) => `${f.element_id}:${f.rule_code}`), ["2:PATTERN_MISMATCH"]);
    const strict = runAudit([rule({ kind: "pattern", id: "p", field: { field: "property", key: "К" }, pattern: ".+", allow_empty: false })], rows);
    assert.deepEqual(strict.findings.map((f) => `${f.element_id}:${f.rule_code}`), ["3:EMPTY_VALUE"]);
    const allowed = runAudit([rule({ kind: "allowed_values", id: "a", field: { field: "property", key: "К" }, values: ["21.10.10"] })], rows);
    assert.deepEqual(allowed.findings.map((f) => f.element_id), [2]);
  });

  it("finds inconsistent dependent values, using the majority as expected", () => {
    const rows = [
      el(1, { name: "Дверь ДГ-1", properties: { Код: prop("A") } }),
      el(2, { name: "Дверь ДГ-1", properties: { Код: prop("A") } }),
      el(3, { name: "дверь дг-1", properties: { Код: prop("B") } }),
      el(4, { name: "Дверь ДГ-2", properties: { Код: prop("C") } }),
    ];
    const r = runAudit([rule({ kind: "consistency", id: "c", key_field: { field: "name" }, dependent_field: { field: "property", key: "Код" } })], rows);
    assert.equal(r.findings.length, 1);
    assert.equal(r.findings[0]!.element_id, 3);
    assert.equal(r.findings[0]!.expected, "A");
  });

  it("checks materials only on objects that support them", () => {
    const m = (supports: boolean, has: boolean, layeredSupport = false, layered = false) => ({
      supports_material: supports, has_material: has, supports_layered_material: layeredSupport, has_layered_material: layered,
    });
    const rows = [el(1, { material: m(true, true) }), el(2, { material: m(true, false) }), el(3, { material: m(false, false) }), el(4, { material: m(false, false, true, true) })];
    const r = runAudit([rule({ kind: "material", id: "m" })], rows);
    assert.deepEqual(r.findings.map((f) => f.element_id), [2]);
    const layered = runAudit([rule({ kind: "material", id: "m", require: "layered" })], rows);
    assert.deepEqual(layered.findings.map((f) => f.element_id), []);
  });

  it("evaluates when/require condition rules", () => {
    const rows = [el(1, { type_name: "Door", properties: { Огнестойкость: prop("EI30") } }), el(2, { type_name: "Door", properties: { Огнестойкость: prop("") } }), el(3, { type_name: "Wall" })];
    const r = runAudit(
      [rule({ kind: "condition", id: "fire", when: [{ field: "type", op: "equals", value: "Door" }], require: [{ field: "property", key: "Огнестойкость", op: "not_empty" }], severity: "error" })],
      rows,
    );
    assert.deepEqual(r.findings.map((f) => f.element_id), [2]);
    assert.equal(r.summary.by_severity.error, 1);
  });

  it("filters by object type names or GUIDs and sorts by severity", () => {
    const rows = [el(1, { type_name: "Door", type_id: "1cfba99c-01e7-4078-ae1a-3e2ff0673599" }), el(2)];
    const r = runAudit(
      [
        rule({ kind: "required", id: "w", types: ["wall"], fields: [{ field: "mark" }], severity: "info" }),
        rule({ kind: "required", id: "d", types: ["{1CFBA99C-01E7-4078-AE1A-3E2FF0673599}"], fields: [{ field: "mark" }], severity: "error" }),
      ],
      rows,
    );
    assert.deepEqual(r.findings.map((f) => `${f.rule_id}:${f.element_id}`), ["d:1", "w:2"]);
  });

  it("computes the snapshot request from rules", () => {
    const req = snapshotRequestFor([
      rule({ kind: "required", id: "a", types: ["Wall"], fields: [{ field: "property", key: "Код" }, { field: "mark" }] }),
      rule({ kind: "condition", id: "b", types: ["Door"], when: [], require: [{ field: "parameter", key: "DoorWidth", op: "gt", value: 800 }] }),
      rule({ kind: "material", id: "c", types: ["Wall"] }),
    ]);
    assert.deepEqual(req.types?.sort(), ["Door", "Wall"]);
    assert.deepEqual(req.properties, ["Код"]);
    assert.deepEqual(req.parameters, ["DoorWidth"]);
    assert.equal(req.include_materials, true);
    assert.equal(req.include_mark, true);
    assert.equal(snapshotRequestFor([rule({ kind: "required", id: "x", fields: [{ field: "name" }] })]).types, null);
  });

  it("requires a reference for normative rules", () => {
    assert.throws(() => rule({ kind: "required", id: "n", normative: true, fields: [{ field: "mark" }] }));
    const ok = rule({ kind: "required", id: "n", normative: true, reference: "СП 1.13130.2020, п. 4.2.5", fields: [{ field: "mark" }] });
    assert.equal(runAudit([ok], [el(1)]).findings[0]!.reference, "СП 1.13130.2020, п. 4.2.5");
  });
});

describe("audit tools", () => {
  const audit = (name: string) => allTools.find((t) => t.name === name)!;
  const bridgeWith = (rows: SnapshotElement[]) =>
    new FakeBridge().on("model.snapshot", (p) => ({ total_matched: rows.length, has_more: false, elements: rows.slice(Number(p.offset), Number(p.offset) + Number(p.limit)), units: {} }));

  it("missing properties requests only the needed fields", async () => {
    const bridge = bridgeWith([el(1, { properties: { Марка: prop(null) } })]);
    const r = await runTool(audit("renga_audit_missing_properties"), { properties: ["Марка"], types: ["Wall"] }, toolContext(bridge));
    const s = r.structuredContent as { summary: { findings_total: number }; note: string };
    assert.equal(s.summary.findings_total, 1);
    assert.match(s.note, /not normative/);
    assert.deepEqual(bridge.last().params.properties, ["Марка"]);
    assert.deepEqual(bridge.last().params.types, ["Wall"]);
    const none = await runTool(audit("renga_audit_missing_properties"), {}, toolContext(bridge));
    assert.equal(none.isError, true);
  });

  it("classification audit combines filled, format and consistency checks", async () => {
    const rows = [
      el(1, { name: "ДГ-1", properties: { Код: prop("21.10") } }),
      el(2, { name: "ДГ-1", properties: { Код: prop("21.10") } }),
      el(3, { name: "ДГ-1", properties: { Код: prop("XX") } }),
      el(4, { name: "ДГ-2", properties: { Код: prop(null) } }),
    ];
    const r = await runTool(
      audit("renga_audit_element_classification"),
      { field: { field: "property", key: "Код" }, pattern: "^\\d{2}\\.\\d{2}$", consistent_with: { field: "name" }, reference: "Классификатор заказчика" },
      toolContext(bridgeWith(rows)),
    );
    const s = r.structuredContent as { findings: { rule_code: string; element_id: number; reference: string }[] };
    assert.deepEqual(s.findings.map((f) => `${f.element_id}:${f.rule_code}`).sort(), ["3:INCONSISTENT_VALUE", "3:PATTERN_MISMATCH", "4:EMPTY_VALUE"]);
    assert.equal(s.findings[0]!.reference, "Классификатор заказчика");
  });

  it("limits returned findings but counts all", async () => {
    const rows = Array.from({ length: 30 }, (_, i) => el(i + 1));
    const r = await runTool(audit("renga_audit_missing_properties"), { require_mark: true, max_findings: 5 }, toolContext(bridgeWith(rows)));
    const s = r.structuredContent as { findings: unknown[]; findings_truncated: boolean; summary: { findings_total: number } };
    assert.equal(s.findings.length, 5);
    assert.equal(s.findings_truncated, true);
    assert.equal(s.summary.findings_total, 30);
  });
});
