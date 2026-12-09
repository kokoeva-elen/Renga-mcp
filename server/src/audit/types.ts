import { z } from "zod";
import { conditionSchema, fieldKinds, objectTypes } from "../schemas/common.js";

export const severitySchema = z.enum(["info", "warning", "error"]);
export type Severity = z.infer<typeof severitySchema>;

export const fieldRefSchema = z.object({
  field: z.enum(fieldKinds),
  key: z.string().min(1).max(256).optional().describe("Property name/GUID, SDK parameter name/GUID or SDK quantity name."),
});
export type FieldRef = z.infer<typeof fieldRefSchema>;

/**
 * Common rule metadata. Rules are expert checks unless `normative` is true; a normative rule
 * MUST name its source document in `reference` (e.g. a clause of a standard) — the server does
 * not invent normative requirements.
 */
const ruleBase = {
  id: z.string().min(1).max(64).regex(/^[A-Za-z0-9_.-]+$/),
  description: z.string().max(500).optional(),
  types: objectTypes.optional().describe("Object types the rule applies to (default: all)."),
  severity: severitySchema.default("warning"),
  recommendation: z.string().max(500).optional(),
  normative: z.boolean().default(false),
  reference: z.string().max(300).optional().describe("Source document for normative rules."),
};

export const requiredRuleSchema = z.object({ ...ruleBase, kind: z.literal("required"), fields: z.array(fieldRefSchema).min(1).max(50) });
export const uniqueRuleSchema = z.object({
  ...ruleBase,
  kind: z.literal("unique"),
  field: fieldRefSchema,
  scope: z.enum(["model", "type", "level"]).default("model"),
  ignore_empty: z.boolean().default(true),
});
export const patternRuleSchema = z.object({
  ...ruleBase,
  kind: z.literal("pattern"),
  field: fieldRefSchema,
  pattern: z.string().min(1).max(500),
  case_sensitive: z.boolean().default(true),
  allow_empty: z.boolean().default(true),
});
export const allowedValuesRuleSchema = z.object({
  ...ruleBase,
  kind: z.literal("allowed_values"),
  field: fieldRefSchema,
  values: z.array(z.union([z.string().max(500), z.number()])).min(1).max(1000),
  allow_empty: z.boolean().default(true),
});
export const consistencyRuleSchema = z.object({
  ...ruleBase,
  kind: z.literal("consistency"),
  key_field: fieldRefSchema.describe("Objects with equal values of this field ..."),
  dependent_field: fieldRefSchema.describe("... must have equal values of this field."),
  ignore_empty_keys: z.boolean().default(true),
});
export const materialRuleSchema = z.object({
  ...ruleBase,
  kind: z.literal("material"),
  require: z.enum(["any", "single", "layered"]).default("any"),
});
export const conditionRuleSchema = z.object({
  ...ruleBase,
  kind: z.literal("condition"),
  when: z.array(conditionSchema).max(10).default([]).describe("The rule applies to objects matching ALL these conditions."),
  require: z.array(conditionSchema).min(1).max(10).describe("Applicable objects must satisfy ALL these conditions."),
  message: z.string().max(300).optional(),
});

export const ruleSchema = z
  .discriminatedUnion("kind", [
    requiredRuleSchema,
    uniqueRuleSchema,
    patternRuleSchema,
    allowedValuesRuleSchema,
    consistencyRuleSchema,
    materialRuleSchema,
    conditionRuleSchema,
  ])
  .refine((r) => !r.normative || (r.reference !== undefined && r.reference.trim().length > 0), {
    message: "Normative rules must specify 'reference' (the source document).",
  });

export type Rule = z.infer<typeof ruleSchema>;

export const ruleSetSchema = z.object({
  name: z.string().min(1).max(200),
  version: z.string().max(50).optional(),
  description: z.string().max(2000).optional(),
  rules: z.array(ruleSchema).min(1).max(200),
});
export type RuleSet = z.infer<typeof ruleSetSchema>;

/** One field value as returned by the bridge snapshot. */
export interface FieldCell {
  exists: boolean;
  has_value?: boolean;
  value?: unknown;
  unit?: string | null;
}

export interface MaterialCell {
  supports_material: boolean;
  has_material: boolean;
  material_name?: string | null;
  supports_layered_material: boolean;
  has_layered_material: boolean;
  layered_material_name?: string | null;
}

/** One row of the bridge method model.snapshot. */
export interface SnapshotElement {
  id: number;
  unique_id: string;
  type_id: string;
  type_name: string;
  name: string;
  level_id: number | null;
  level_name: string | null;
  mark?: string | null;
  properties?: Record<string, FieldCell | Record<string, unknown>>;
  parameters?: Record<string, FieldCell>;
  quantities?: Record<string, FieldCell>;
  material?: MaterialCell;
}

export interface Finding {
  rule_id: string;
  rule_code: string;
  message: string;
  element_id: number;
  unique_id: string;
  type_name: string;
  element_name: string;
  level_name: string | null;
  field: string | null;
  observed: unknown;
  expected: unknown;
  severity: Severity;
  recommendation: string | null;
  normative: boolean;
  reference: string | null;
}
