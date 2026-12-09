import { readFile } from "node:fs/promises";
import { basename, join } from "node:path";
import { z } from "zod";
import { runAudit, snapshotRequestFor } from "../audit/engine.js";
import { loadSnapshot } from "../audit/snapshot.js";
import { fieldRefSchema, ruleSchema, ruleSetSchema, severitySchema, type Rule } from "../audit/types.js";
import { ErrorCode, ToolError } from "../errors/codes.js";
import { conditionSchema, levelIds, objectTypes } from "../schemas/common.js";
import { defineTool, type ToolContext } from "./framework.js";

/** Default object types checked for materials (building elements that carry materials in Renga). */
export const DEFAULT_MATERIAL_TYPES = ["Wall", "Floor", "Roof", "Column", "Beam", "Plate", "Stair", "Ramp", "IsolatedFoundation", "WallFoundation"];

const commonAuditInput = {
  level_ids: levelIds.optional(),
  max_findings: z.number().int().min(1).max(5000).default(500).describe("Maximum number of findings returned (the summary counts all)."),
};

const DISCLAIMER =
  "Built-in checks are expert checks, not normative requirements. A finding is normative only when its rule has normative=true and a reference to the source document.";

async function execute(
  ctx: ToolContext,
  auditName: string,
  rules: Rule[],
  args: { level_ids?: number[] | undefined; max_findings: number },
): Promise<Record<string, unknown>> {
  const parsedRules = rules.map((r) => ruleSchema.parse(r));
  const request = snapshotRequestFor(parsedRules);
  const snapshot = await loadSnapshot(ctx.bridge, request, { types: request.types ?? undefined, level_ids: args.level_ids }, ctx.config.maxAuditElements);
  let result;
  try {
    result = runAudit(parsedRules, snapshot.elements);
  } catch (e) {
    throw new ToolError(ErrorCode.InvalidArgument, "Audit rule error: " + (e as Error).message);
  }
  return {
    audit: auditName,
    rules: parsedRules.map((r) => ({ id: r.id, kind: r.kind, severity: r.severity, normative: r.normative, reference: r.reference ?? null, description: r.description ?? null })),
    elements_checked: snapshot.elements.length,
    elements_matching_filters: snapshot.total_matched,
    truncated: snapshot.truncated,
    summary: result.summary,
    findings: result.findings.slice(0, args.max_findings),
    findings_truncated: result.findings.length > args.max_findings,
    units: snapshot.units,
    note: DISCLAIMER + (snapshot.truncated ? ` Only the first ${snapshot.elements.length} objects were checked (RENGA_MCP_MAX_AUDIT_ELEMENTS).` : ""),
  };
}

export const auditTools = [
  defineTool({
    name: "renga_audit_missing_properties",
    title: "Audit: missing properties",
    description:
      "Finds objects where required properties/parameters are not available (not assigned to the object type) or empty. Example: properties ['Марка','Код классификатора'] for types ['Wall','Door'].",
    kind: "read",
    input: {
      properties: z.array(z.string().min(1).max(256)).max(50).default([]).describe("Required property names or GUIDs."),
      parameters: z.array(z.string().min(1).max(256)).max(50).default([]).describe("Required parameters (SDK names or GUIDs)."),
      require_mark: z.boolean().default(false).describe("Also require a non-empty mark (марка)."),
      types: objectTypes.optional(),
      severity: severitySchema.default("warning"),
      ...commonAuditInput,
    },
    handler: async (args, ctx) => {
      const fields = [
        ...args.properties.map((key) => ({ field: "property" as const, key })),
        ...args.parameters.map((key) => ({ field: "parameter" as const, key })),
        ...(args.require_mark ? [{ field: "mark" as const }] : []),
      ];
      if (fields.length === 0) {
        throw new ToolError(ErrorCode.InvalidArgument, "Specify at least one property, parameter or require_mark=true.");
      }
      return execute(ctx, "missing_properties", [{ kind: "required", id: "required-fields", types: args.types, severity: args.severity, fields, normative: false } as Rule], args);
    },
  }),

  defineTool({
    name: "renga_audit_duplicate_values",
    title: "Audit: duplicate values",
    description:
      "Finds objects sharing the same value of a field that should be unique (e.g. mark, a code property, room number) within the model, an object type or a level.",
    kind: "read",
    input: {
      field: fieldRefSchema.describe("Field to check, e.g. {field:'mark'} or {field:'property', key:'Код'}."),
      types: objectTypes.optional(),
      scope: z.enum(["model", "type", "level"]).default("model"),
      ignore_empty: z.boolean().default(true),
      severity: severitySchema.default("warning"),
      ...commonAuditInput,
    },
    handler: async (args, ctx) =>
      execute(ctx, "duplicate_values", [{ kind: "unique", id: "unique-" + args.field.field, types: args.types, field: args.field, scope: args.scope, ignore_empty: args.ignore_empty, severity: args.severity, normative: false } as Rule], args),
  }),

  defineTool({
    name: "renga_audit_element_classification",
    title: "Audit: classification",
    description:
      "Checks the classification field of objects: filled in, matching a format (regex) or a list of allowed codes, and consistent (objects with the same key field, e.g. the same style name, must have the same code). The classification system is defined by the caller; no classifier is assumed.",
    kind: "read",
    input: {
      field: fieldRefSchema.describe("Classification field, e.g. {field:'property', key:'Код классификатора'}."),
      types: objectTypes.optional(),
      pattern: z.string().min(1).max(500).optional().describe("Required format as a regular expression."),
      allowed_values: z.array(z.union([z.string().max(500), z.number()])).max(1000).optional(),
      consistent_with: fieldRefSchema.optional().describe("Objects with equal values of this field must have the same classification."),
      reference: z.string().max(300).optional().describe("Classifier / standard the codes come from (shown in findings)."),
      severity: severitySchema.default("warning"),
      ...commonAuditInput,
    },
    handler: async (args, ctx) => {
      const base = { types: args.types, severity: args.severity, normative: false, reference: args.reference };
      const rules: Rule[] = [{ ...base, kind: "required", id: "classification-filled", fields: [args.field] } as Rule];
      if (args.pattern) {
        rules.push({ ...base, kind: "pattern", id: "classification-format", field: args.field, pattern: args.pattern, case_sensitive: true, allow_empty: true } as Rule);
      }
      if (args.allowed_values) {
        rules.push({ ...base, kind: "allowed_values", id: "classification-allowed", field: args.field, values: args.allowed_values, allow_empty: true } as Rule);
      }
      if (args.consistent_with) {
        rules.push({ ...base, kind: "consistency", id: "classification-consistency", key_field: args.consistent_with, dependent_field: args.field, ignore_empty_keys: true } as Rule);
      }
      return execute(ctx, "element_classification", rules, args);
    },
  }),

  defineTool({
    name: "renga_audit_materials",
    title: "Audit: materials",
    description:
      "Finds objects that support materials but have none assigned (neither a material nor a layered material, or the specific kind requested). Default types: " +
      DEFAULT_MATERIAL_TYPES.join(", ") +
      ".",
    kind: "read",
    input: {
      types: objectTypes.optional(),
      require: z.enum(["any", "single", "layered"]).default("any"),
      severity: severitySchema.default("warning"),
      ...commonAuditInput,
    },
    handler: async (args, ctx) =>
      execute(ctx, "materials", [{ kind: "material", id: "material-assigned", types: args.types ?? DEFAULT_MATERIAL_TYPES, require: args.require, severity: args.severity, normative: false } as Rule], args),
  }),

  defineTool({
    name: "renga_audit_model_consistency",
    title: "Audit: consistency rules",
    description:
      "Checks user-defined consistency rules: for objects matching 'when' conditions, all 'require' conditions must hold. Example: when type is Door, the property 'Огнестойкость' must not be empty; when level is 'Этаж 1', parameter WallHeight must be ≤ 4200.",
    kind: "read",
    input: {
      rules: z
        .array(
          z.object({
            id: z.string().min(1).max(64).regex(/^[A-Za-z0-9_.-]+$/),
            description: z.string().max(500).optional(),
            types: objectTypes.optional(),
            when: z.array(conditionSchema).max(10).default([]),
            require: z.array(conditionSchema).min(1).max(10),
            severity: severitySchema.default("warning"),
            message: z.string().max(300).optional(),
            recommendation: z.string().max(500).optional(),
            normative: z.boolean().default(false),
            reference: z.string().max(300).optional(),
          }),
        )
        .min(1)
        .max(50),
      ...commonAuditInput,
    },
    handler: async (args, ctx) => execute(ctx, "model_consistency", args.rules.map((r) => ({ ...r, kind: "condition" }) as Rule), args),
  }),

  defineTool({
    name: "renga_run_custom_audit",
    title: "Audit: custom rule set",
    description:
      "Runs a configurable rule set (kinds: required, unique, pattern, allowed_values, consistency, material, condition), given inline or as a JSON file name from the server's rules directory (RENGA_MCP_RULES_DIR). See examples/audit-rules.example.json.",
    kind: "read",
    input: {
      rule_set: ruleSetSchema.optional(),
      rules_file: z.string().min(1).max(200).optional().describe("File name (not a path) inside RENGA_MCP_RULES_DIR."),
      ...commonAuditInput,
    },
    handler: async (args, ctx) => {
      if ((args.rule_set === undefined) === (args.rules_file === undefined)) {
        throw new ToolError(ErrorCode.InvalidArgument, "Pass exactly one of rule_set or rules_file.");
      }
      let ruleSet = args.rule_set;
      if (args.rules_file) {
        if (!ctx.config.rulesDir) {
          throw new ToolError(ErrorCode.NotSupported, "Loading rule files is disabled: RENGA_MCP_RULES_DIR is not set.");
        }
        const name = basename(args.rules_file);
        if (name !== args.rules_file || !name.toLowerCase().endsWith(".json")) {
          throw new ToolError(ErrorCode.InvalidArgument, "rules_file must be a .json file name without directories.");
        }
        let raw: string;
        try {
          raw = await readFile(join(ctx.config.rulesDir, name), "utf8");
        } catch (e) {
          throw new ToolError(ErrorCode.NotFound, `Rule file '${name}' could not be read: ${(e as Error).message}`);
        }
        let json: unknown;
        try {
          json = JSON.parse(raw.replace(/^﻿/, ""));
        } catch (e) {
          throw new ToolError(ErrorCode.InvalidArgument, `Rule file '${name}' is not valid JSON: ${(e as Error).message}`);
        }
        const parsed = ruleSetSchema.safeParse(json);
        if (!parsed.success) {
          throw new ToolError(ErrorCode.InvalidArgument, `Rule file '${name}' is invalid: ${z.prettifyError(parsed.error)}`);
        }
        ruleSet = parsed.data;
      }
      const result = await execute(ctx, ruleSet!.name, ruleSet!.rules, args);
      return { ...result, rule_set: { name: ruleSet!.name, version: ruleSet!.version ?? null } };
    },
  }),
];
