import { z } from "zod";

/**
 * Shared argument schemas. Units at the MCP boundary:
 *   length/elevation mm, area m2, volume m3, mass kg, angle degrees.
 * Parameters (IParameter) are raw API values (see each parameter's unit / unit_confirmed).
 */

/** GUID in 8-4-4-4-12 form, optionally braced. Renga type GUIDs are not always RFC 4122 compliant. */
export const guid = z
  .string()
  .regex(/^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$/, "Expected a GUID like 3f2504e0-4f89-11d3-9a0c-0305e82c3301");

export const elementId = z
  .number()
  .int()
  .positive()
  .describe("Local Renga object id (IModelObject.Id). Unique only within the currently open project session; use unique_id for references that must survive reopening.");

export const uniqueId = guid.describe("Universal unique id of the object (IModelObject.UniqueIdS).");

export const elementIds = (max = 200) => z.array(elementId).min(1).max(max);

export const objectTypes = z
  .array(z.string().min(1).max(64))
  .max(100)
  .describe("Object types: SDK names such as Wall, Floor, Roof, Column, Beam, Plate, Door, Window, Room, Stair, Ramp, Railing, Opening, Level, Pipe, Duct, Equipment, or type GUIDs.");

export const levelIds = z.array(z.number().int().positive()).max(1000).describe("Ids of Level objects (see renga_get_levels).");

export const filterShape = {
  types: objectTypes.optional(),
  level_ids: levelIds.optional(),
  ids: z.array(elementId).max(2000).optional().describe("Restrict to these object ids."),
  name_contains: z.string().min(1).max(256).optional().describe("Case-insensitive substring of the object name."),
  has_level: z.boolean().optional().describe("true: only objects placed on a level; false: only objects without a level."),
};

export const paginationShape = (defaultLimit = 100, max = 1000) => ({
  offset: z.number().int().min(0).default(0).describe("Number of matching objects to skip."),
  limit: z.number().int().min(1).max(max).default(defaultLimit).describe(`Maximum number of objects to return (max ${max}).`),
});

export const fieldKinds = ["name", "mark", "type", "level", "property", "parameter", "quantity"] as const;
export const operators = [
  "equals",
  "not_equals",
  "contains",
  "not_contains",
  "starts_with",
  "ends_with",
  "regex",
  "gt",
  "gte",
  "lt",
  "lte",
  "exists",
  "not_exists",
  "empty",
  "not_empty",
  "in",
] as const;

export const scalar = z.union([z.string().max(4000), z.number().finite(), z.boolean()]);

export const conditionSchema = z.object({
  field: z.enum(fieldKinds).describe("What to compare: name, mark (марка), type, level, property, parameter or quantity."),
  key: z
    .string()
    .min(1)
    .max(256)
    .optional()
    .describe("For property: property name or GUID. For parameter: SDK parameter name (e.g. WallHeight) or GUID. For quantity: SDK quantity name (e.g. NetVolume)."),
  op: z.enum(operators),
  value: z.union([scalar, z.array(z.union([z.string().max(4000), z.number().finite()])).max(500)]).optional().describe("Value to compare with (not needed for exists/not_exists/empty/not_empty). Numbers use MCP units (mm, m2, m3, kg, deg)."),
});

export type Condition = z.infer<typeof conditionSchema>;

export const dryRunField = (defaultValue: boolean) =>
  z
    .boolean()
    .default(defaultValue)
    .describe(defaultValue ? "Validate and preview only (default). Set false to apply the change." : "Set true to validate and preview without changing the model.");

export const requestIdField = z
  .string()
  .min(8)
  .max(64)
  .regex(/^[A-Za-z0-9_.:-]+$/)
  .optional()
  .describe("Optional idempotency key. A second call with the same key in this server session is refused instead of being applied twice.");

export const writeModeField = z
  .enum(["atomic", "best_effort"])
  .default("atomic")
  .describe("atomic: all changes in one Renga operation, any failure rolls everything back (one undo step). best_effort: each change separately; failures are reported, successes kept.");

export const quantityNames = z.array(z.string().min(1).max(64)).max(57).describe("SDK quantity names, e.g. NetVolume, NetArea, NetFloorArea, OverallLength, NetMass.");
