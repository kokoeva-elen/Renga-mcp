import { z } from "zod";
import { ErrorCode, ToolError } from "../errors/codes.js";
import {
  conditionSchema,
  elementId,
  elementIds,
  filterShape,
  levelIds,
  paginationShape,
  quantityNames,
  uniqueId,
} from "../schemas/common.js";
import { compact, defineTool, type ToolContext } from "./framework.js";

const UNITS_NOTE = "Units: length/elevation mm, area m2, volume m3, mass kg, angle degrees (converted by Renga).";

/** Builds element_id / unique_id params, requiring exactly one. */
function target(args: { element_id?: number | undefined; unique_id?: string | undefined }): Record<string, unknown> {
  if ((args.element_id === undefined) === (args.unique_id === undefined)) {
    throw new ToolError(ErrorCode.InvalidArgument, "Pass exactly one of element_id or unique_id.");
  }
  return compact({ element_id: args.element_id, unique_id: args.unique_id });
}

const call = (ctx: ToolContext, method: string, params: Record<string, unknown> = {}) =>
  ctx.bridge.request<Record<string, unknown>>(method, compact(params));

export const readTools = [
  defineTool({
    name: "renga_get_connection_status",
    title: "Renga connection status",
    description:
      "Checks whether Renga is running, whether this server is connected to it, whether a project is open and whether requests can be executed. Never fails because Renga is closed: inspect the fields instead. Also reports the state of the bridge process.",
    kind: "read",
    input: {
      connect: z.boolean().default(true).describe("Try to connect when Renga is running but not yet connected."),
    },
    handler: async (args, ctx) => {
      let renga: Record<string, unknown>;
      try {
        renga = await call(ctx, "connection.status", { connect: args.connect });
      } catch (e) {
        if (e instanceof ToolError) {
          renga = { connected: false, can_execute_requests: false, last_error: `${e.code}: ${e.message}` };
        } else {
          throw e;
        }
      }
      return { ...renga, bridge: ctx.bridge.status(), writes_enabled: ctx.config.allowWrites };
    },
  }),

  defineTool({
    name: "renga_get_application_info",
    title: "Renga application info",
    description: "Returns the Renga product name, version (IApplication.VersionS), API version from the Running Object Table, UI locale, visibility and whether a project is open.",
    kind: "read",
    input: {},
    handler: async (_args, ctx) => call(ctx, "application.info"),
  }),

  defineTool({
    name: "renga_get_project_info",
    title: "Project info",
    description:
      "Returns general information about the open project: file path, project type, unsaved changes, active operation, project/building/site attributes (IProjectInfo, IBuildingInfo, ISiteInfo) and postal addresses.",
    kind: "read",
    input: {},
    handler: async (_args, ctx) => call(ctx, "project.info"),
  }),

  defineTool({
    name: "renga_get_model_summary",
    title: "Model summary",
    description: "Counts model objects by object type and by level, and lists levels with elevations (mm). Scans the whole model once. model_bounding_box (IModel.GetBoundingBox) is unverified until confirmed on a live Renga.",
    kind: "read",
    input: {
      count_by_level: z.boolean().default(true).describe("Also count objects per level (slower on large models)."),
    },
    handler: async (args, ctx) => call(ctx, "model.summary", args),
  }),

  defineTool({
    name: "renga_get_active_selection",
    title: "Selected objects",
    description: "Returns the objects currently selected by the user in Renga (ISelection.GetSelectedObjects).",
    kind: "read",
    input: { limit: z.number().int().min(1).max(1000).default(200) },
    handler: async (args, ctx) => call(ctx, "selection.get", args),
  }),

  defineTool({
    name: "renga_get_elements",
    title: "List model objects",
    description:
      "Lists model objects with filters (object types, levels, ids, name substring) and paging. Returns id, unique_id, object type, name and level for each object. Use renga_get_element_by_id for details.",
    kind: "read",
    input: {
      ...filterShape,
      ...paginationShape(100, 1000),
      count_total: z.boolean().default(true).describe("Count all matches (scans the full model). false stops after one page."),
    },
    handler: async (args, ctx) => call(ctx, "elements.list", args),
  }),

  defineTool({
    name: "renga_get_element_by_id",
    title: "Object details",
    description:
      "Returns details of one object by element_id or unique_id: type, level, mark, supported interfaces and, optionally, properties, parameters, quantities, materials and geometry. " +
      UNITS_NOTE,
    kind: "read",
    input: {
      element_id: elementId.optional(),
      unique_id: uniqueId.optional(),
      include: z
        .array(z.enum(["properties", "parameters", "quantities", "materials", "geometry"]))
        .max(5)
        .default(["properties"])
        .describe("Sections to include."),
    },
    handler: async (args, ctx) => call(ctx, "elements.get", { ...target(args), include: args.include }),
  }),

  defineTool({
    name: "renga_get_element_properties",
    title: "Object properties",
    description:
      "Returns the properties (IProperty) of one or more objects: id (GUID), name, type, value, unit, enumeration items and, with include_expressions, whether the value is computed (read-only). Properties are project-defined attributes assigned to object types. " +
      UNITS_NOTE,
    kind: "read",
    input: {
      element_ids: elementIds(200),
      include_expressions: z.boolean().default(false).describe("Detect computed properties via IPropertyManager.GetExpressionS (slower)."),
    },
    handler: async (args, ctx) => call(ctx, "elements.properties", args),
  }),

  defineTool({
    name: "renga_get_element_parameters",
    title: "Object parameters",
    description:
      "Returns the built-in parameters (IParameter) of objects: GUID, SDK name (e.g. WallHeight), display name, group, parameter type, raw value, read-only flag. Parameter values are raw API values: only Length parameters are documented as millimetres (unit_confirmed=true); other units are reported as unknown.",
    kind: "read",
    input: {
      element_ids: elementIds(200),
      only_with_value: z.boolean().default(false),
    },
    handler: async (args, ctx) => call(ctx, "elements.parameters", args),
  }),

  defineTool({
    name: "renga_get_element_quantities",
    title: "Object quantities",
    description:
      "Returns calculated quantities (IQuantity) of objects such as NetVolume, NetArea, OverallLength, NetMass. Values are converted by Renga to explicit units. Quantities that Renga cannot calculate have has_value=false. " +
      UNITS_NOTE,
    kind: "read",
    input: {
      element_ids: elementIds(200),
      quantities: quantityNames.optional().describe("Only these SDK quantities (default: the quantities the Renga SDK documents for each object type)."),
      probe_all: z.boolean().default(false).describe("Probe all 57 SDK quantities instead of the documented ones for the object type (slower)."),
    },
    handler: async (args, ctx) => call(ctx, "elements.quantities", args),
  }),

  defineTool({
    name: "renga_get_element_materials",
    title: "Object materials",
    description:
      "Returns the material (IObjectWithMaterial) or layered material (IObjectWithLayeredMaterial) of objects, with layers, layer materials and per-layer quantities. Density and layer thickness are raw API values (units not documented).",
    kind: "read",
    input: { element_ids: elementIds(100) },
    handler: async (args, ctx) => call(ctx, "elements.materials", args),
  }),

  defineTool({
    name: "renga_get_element_geometry",
    title: "Object geometry",
    description:
      "Returns geometric characteristics available through the API: parent level and its elevation (mm), ILevelObject elevations (placement elevation, vertical offset, elevation above level; mm), dimension quantities (mm, m2, m3) and dependent objects. vertical_extent gives the bottom and top of the object from the project zero (mm): level elevation + vertical offset ('Смещение по вертикали'), plus OverallHeight for the top. placement.placement_3d gives the insertion point (x, y in mm from the project origin; z relative to the level, WITHOUT the vertical offset) and axes of the object's local coordinate system, read through ITransform3D (verified on Renga 9.3 when status is 'verified'). baseline gives the start and end of linear objects (walls...); with_bounding_box adds min/max/size of the object's exported 3D mesh. baseline (2D) and bounding_box are read through vtable record calls and were verified on Renga 9.3 (plan coordinates in mm from the project origin; mesh z from ±0.000). Meshes themselves are not returned.",
    kind: "read",
    input: {
      element_id: elementId.optional(),
      unique_id: uniqueId.optional(),
      with_bounding_box: z
        .boolean()
        .default(false)
        .describe("Also compute the bounding box from the object's exported 3D mesh (slower: one call per vertex)."),
      max_vertices: z.number().int().min(100).max(1_000_000).default(50_000),
    },
    handler: async (args, ctx) =>
      call(ctx, "elements.geometry", { ...target(args), with_bounding_box: args.with_bounding_box, max_vertices: args.max_vertices }),
  }),

  defineTool({
    name: "renga_inspect_element",
    title: "Supported API interfaces of an object",
    description:
      "Diagnostic: lists the Renga API interfaces an object supports (IModelObject.GetInterfaceByName for every interface of the type library; no other member is called). Use it to find what the API offers for an object, e.g. the one selected in Renga (renga_get_active_selection).",
    kind: "read",
    input: { element_id: elementId.optional(), unique_id: uniqueId.optional() },
    handler: async (args, ctx) => call(ctx, "elements.interfaces", target(args)),
  }),

  defineTool({
    name: "renga_get_ports",
    title: "Engineering ports of an object",
    description:
      "Lists the engineering ports of an object (IEntityWithPorts / IPort): plumbing fixtures, equipment, mechanical equipment, electrical devices, fittings, routes. For each port: index (used by renga_connect_mep_system), name, flow direction, role, allowed system categories, whether it is already connected (and to which route), position in mm (IPort.GlobalPlacement, unverified) and the nominal diameter or duct size when Renga reports it. Objects without ports return ports=null.",
    kind: "read",
    input: { element_id: elementId.optional(), unique_id: uniqueId.optional() },
    handler: async (args, ctx) => call(ctx, "mep.ports", target(args)),
  }),

  defineTool({
    name: "renga_get_style_parameters",
    title: "Parameters of a style",
    description:
      "Lists the parameters (settings) of one style: e.g. for a door style the casing, lining, threshold, transom, material; for a window style the frame and mullion thicknesses. Values are raw API values (Length in mm). 'style' is a name (a unique part is enough) or id; collections as in renga_get_object_types. Use it before renga_create_style.",
    kind: "read",
    input: {
      collection: z.string().min(1).max(64).describe("Style collection, e.g. DoorStyles, WindowStyles, ColumnStyles."),
      style: z.union([z.string().min(1).max(256), z.number().int().positive()]),
    },
    handler: async (args, ctx) => call(ctx, "styles.parameters", args),
  }),

  defineTool({
    name: "renga_get_levels",
    title: "Levels",
    description: "Lists levels (Level objects, ILevel) sorted by elevation, with elevation in mm and the number of objects on each level.",
    kind: "read",
    input: { count_objects: z.boolean().default(true) },
    handler: async (args, ctx) => call(ctx, "levels.list", args),
  }),

  defineTool({
    name: "renga_get_spaces",
    title: "Rooms",
    description: "Lists rooms (Room objects, IRoom) with room name, number, level and area/volume quantities. " + UNITS_NOTE,
    kind: "read",
    input: {
      level_ids: levelIds.optional(),
      include_quantities: z.boolean().default(true),
      ...paginationShape(200, 1000),
    },
    handler: async (args, ctx) => call(ctx, "rooms.list", args),
  }),

  defineTool({
    name: "renga_get_categories",
    title: "Object types and categories",
    description:
      "Lists object types present in the model with counts, MEP category entities (IProject.*Categories) and, optionally, the full catalog of SDK object types. Renga uses object types where Revit uses categories.",
    kind: "read",
    input: {
      include_catalog: z.boolean().default(false).describe("Include all SDK entity types."),
      include_mep_categories: z.boolean().default(true),
    },
    handler: async (args, ctx) => call(ctx, "types.categories", args),
  }),

  defineTool({
    name: "renga_get_object_types",
    title: "Styles (object types)",
    description:
      "Lists styles — Renga's equivalent of element types — from project collections such as DoorStyles, WindowStyles, BeamStyles, ColumnStyles, EquipmentStyles, PipeStyles, Assemblies, Profiles.",
    kind: "read",
    input: {
      collections: z.array(z.string().min(1).max(64)).max(40).optional().describe("Collection names, e.g. DoorStyles, WindowStyles (default: all)."),
      limit_per_collection: z.number().int().min(1).max(1000).default(200),
    },
    handler: async (args, ctx) => call(ctx, "styles.list", args),
  }),

  defineTool({
    name: "renga_get_materials",
    title: "Project materials",
    description: "Lists project materials (IProject.Materials) and layered materials with their layers. Density and thickness are raw API values.",
    kind: "read",
    input: {
      include_layers: z.boolean().default(true),
      limit: z.number().int().min(1).max(1000).default(500),
    },
    handler: async (args, ctx) => call(ctx, "materials.list", args),
  }),

  defineTool({
    name: "renga_get_project_properties",
    title: "Project properties",
    description:
      "Lists properties registered in the project (IPropertyManager): GUID, name, type, unit, enumeration items and the object types (present in the model) they are assigned to, plus project/building/site property values.",
    kind: "read",
    input: { include_assignments: z.boolean().default(true) },
    handler: async (args, ctx) => call(ctx, "project.properties", args),
  }),

  defineTool({
    name: "renga_get_model_statistics",
    title: "Model statistics",
    description:
      "Groups objects by type and/or level and optionally sums quantities per group (e.g. NetVolume in m3, NetArea in m2). Objects whose quantity cannot be calculated are counted in without_value.",
    kind: "read",
    input: {
      ...filterShape,
      group_by: z.array(z.enum(["type", "level"])).max(2).default(["type"]),
      sum_quantities: quantityNames.max(10).optional(),
    },
    handler: async (args, ctx) => call(ctx, "model.statistics", args),
  }),

  defineTool({
    name: "renga_search_elements",
    title: "Search objects",
    description:
      "Finds objects matching conditions on name, mark, type, level, property values, parameter values or quantities (operators: equals, contains, regex, gt/gte/lt/lte, exists, empty, in, ...). Combine conditions with match=all or any. Returns matching objects with the compared values.",
    kind: "read",
    input: {
      ...filterShape,
      conditions: z.array(conditionSchema).max(20).default([]),
      match: z.enum(["all", "any"]).default("all"),
      case_sensitive: z.boolean().default(false),
      ...paginationShape(100, 1000),
    },
    handler: async (args, ctx) => call(ctx, "elements.search", args),
  }),
];
