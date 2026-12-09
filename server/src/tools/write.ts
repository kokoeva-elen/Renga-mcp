import { z } from "zod";
import { ErrorCode, ToolError } from "../errors/codes.js";
import { dryRunField, elementId, elementIds, guid, objectTypes, requestIdField, scalar, writeModeField } from "../schemas/common.js";
import { compact, defineTool, runWrite } from "./framework.js";

const UNITS =
  "Values use MCP units: Length mm, Area m2, Volume m3, Mass kg, Angle degrees; Logical: true/false/\"indeterminate\"; Enumeration: one of the allowed items.";

const propertyItem = z.object({
  element_id: elementId,
  property: z.string().min(1).max(256).describe("Property name or GUID (see renga_get_project_properties)."),
  value: scalar.optional(),
  reset: z.boolean().optional().describe("true: clear the value (IProperty.ResetValue) instead of setting it."),
});

/** Coordinate or displacement in mm (bridge limit: ±10 km). */
const coordinate = z.number().finite().min(-10_000_000).max(10_000_000);
const planPoint = z.object({ x: coordinate, y: coordinate });
const spacePoint = z.object({ x: coordinate, y: coordinate, z: coordinate.default(0) });

const styleSpec = z.union([z.string().min(1).max(256), z.number().int().min(0)]);
const styleCollections = [
  "BeamStyles", "ColumnStyles", "DoorStyles", "DuctAccessoryStyles", "DuctFittingStyles", "DuctStyles", "ElectricalCircuitLineStyles",
  "ElectricalConductorStyles", "ElectricDistributionBoardStyles", "EquipmentStyles", "HoleStyles", "LightingFixtureStyles",
  "MechanicalEquipmentStyles", "PipeAccessoryStyles", "PipeFittingStyles", "PipeStyles", "PlateStyles", "PlumbingFixtureStyles",
  "RebarStyles", "WindowStyles", "WiringAccessoryStyles",
] as const;
const lengthMm = z.number().finite().min(0).max(100_000);
const styleIds = z.array(z.number().int().min(1)).max(20);
const endpoint = z.object({
  element_id: elementId,
  port: z.number().int().min(-1).max(1000).describe("Port index from renga_get_ports; -1 only for a Route object."),
});

function requireConfirm(condition: boolean, confirm: boolean | undefined, message: string): void {
  if (condition && confirm !== true) {
    throw new ToolError(ErrorCode.ConfirmationRequired, message);
  }
}

export const writeTools = [
  defineTool({
    name: "renga_set_element_property",
    title: "Set a property value",
    description:
      "Sets (or resets) one property value of one object inside a Renga operation (one undo step). Validates that the property is assigned to the object's type, the value type, units and enumeration items; computed (expression) properties are refused. " +
      UNITS,
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
    input: {
      element_id: elementId,
      property: z.string().min(1).max(256).describe("Property name or GUID."),
      value: scalar.optional(),
      reset: z.boolean().default(false),
      dry_run: dryRunField(false),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      if (!args.reset && args.value === undefined) {
        throw new ToolError(ErrorCode.InvalidArgument, "'value' is required unless reset=true.");
      }
      return runWrite(
        ctx,
        "renga_set_element_property",
        "properties.set",
        { mode: "atomic", items: [{ element_id: args.element_id, property: args.property, value: args.value, reset: args.reset }] },
        { dryRun: args.dry_run, requestId: args.request_id },
      );
    },
  }),

  defineTool({
    name: "renga_set_element_properties",
    title: "Set property values (batch)",
    description:
      "Sets property values of many objects. Every item is validated first; the report contains before/after values per item. mode=atomic applies all changes in one Renga operation and rolls everything back on any failure; mode=best_effort applies items one by one. Batches larger than the configured threshold require confirm=true. " +
      UNITS,
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
    input: {
      items: z.array(propertyItem).min(1).max(500),
      mode: writeModeField,
      dry_run: dryRunField(false),
      confirm: z.boolean().optional().describe("Required (true) to apply batches larger than the configured threshold."),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      requireConfirm(
        !args.dry_run && args.items.length > ctx.config.confirmBatchAbove,
        args.confirm,
        `Applying ${args.items.length} changes requires confirm=true (threshold ${ctx.config.confirmBatchAbove}). Run with dry_run=true first and review the result.`,
      );
      return runWrite(ctx, "renga_set_element_properties", "properties.set", { mode: args.mode, items: args.items }, { dryRun: args.dry_run, requestId: args.request_id });
    },
  }),

  defineTool({
    name: "renga_update_element",
    title: "Update object parameters",
    description:
      "Updates built-in parameters (IParameter, e.g. WallHeight, DoorWidth) of one object (element_id) or of several objects with the same values (element_ids, up to 100), in one Renga operation. Read-only parameters are refused. Parameter values are raw API values: Length parameters are millimetres (documented); for other parameter types check renga_get_element_parameters first.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
    input: {
      element_id: elementId.optional(),
      element_ids: elementIds(100).optional().describe("Apply the same parameters to all these objects."),
      parameters: z
        .array(z.object({ parameter: z.string().min(1).max(256).describe("SDK parameter name (e.g. WallHeight) or GUID."), value: scalar }))
        .min(1)
        .max(50),
      mode: writeModeField,
      dry_run: dryRunField(false),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      if ((args.element_id === undefined) === (args.element_ids === undefined)) {
        throw new ToolError(ErrorCode.InvalidArgument, "Pass exactly one of element_id or element_ids.");
      }
      const ids = args.element_ids ?? [args.element_id as number];
      return runWrite(
        ctx,
        "renga_update_element",
        "parameters.set",
        { mode: args.mode, items: ids.flatMap((id) => args.parameters.map((p) => ({ element_id: id, parameter: p.parameter, value: p.value }))) },
        { dryRun: args.dry_run, requestId: args.request_id },
      );
    },
  }),

  defineTool({
    name: "renga_create_element",
    title: "Create an object",
    description:
      "Creates a model object of a given type (IModel.CreateNewEntityArgs + CreateObject) on a host (for most objects: the level id). Following the Renga SDK sample ObjectCreation: Door, Window, Opening, Hole, Duct, Pipe, ElectricalCircuitLine, ElectricDistributionBoard, LightingFixture, WiringAccessory and duct/pipe accessories and fittings need a host object (e.g. the wall); Style: pass 'style' (name or id from renga_get_object_types). Doors and windows require a style choice — without a style Renga draws them as an empty opening (pass style: \"none\" only if an empty opening is wanted); Equipment, MechanicalEquipment and PlumbingFixture require a style; the dry run lists the styles available for the type; drawing objects and linked files (IfcModel, Image, Model3D, ReferenceDrawing) are not supported. Geometry (mm, plan coordinates from the project origin; pass one): 'baseline' {start, end} — straight wall (verified on Renga 9.3); 'path' [points] — open polyline for stairs, ramps, and for walls and wall foundations, which become a chain of objects, one per segment (verified on Renga 9.3); 'contour' [points] — closed outline for floors, roofs, rooms and openings (host: the floor) — verified on Renga 9.3 (IMath.CreateCompositeCurve2D + IBaseline2DObject.SetBaseline, as in the SDK sample Baseline2DObjectEditing); 'baseline_3d' {start, end with z} — beams (z relative to the level, verified); 'placement' {x, y, z, rotation_deg} — columns, foundations, railings, equipment, and doors and windows in their host wall (set at creation through INewEntityArgs.Placement3D; z relative to the level). Plates have no plan contour in the API. Without geometry the object gets Renga's default. The result is read back in 'verification'; the undo section says whether Ctrl+Z reverts it. If Renga ignores the requested geometry, the creation is rolled back and nothing is left in the model.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: false },
    input: {
      type: z.string().min(1).max(64).describe("SDK object type name (e.g. Column, Wall, Equipment) or type GUID."),
      host_object_id: z.number().int().positive().optional().describe("Host object id: a Level id for most objects, the host wall for doors/windows/openings."),
      style: styleSpec.optional().describe("Style by name (case-insensitive; a unique part of the name is enough) or id, or \"none\". See renga_get_object_types."),
      style_id: z.number().int().positive().optional().describe("Style id (alternative to 'style')."),
      baseline: z
        .object({ start: planPoint, end: planPoint })
        .optional()
        .describe("Straight baseline of a linear object (wall etc.), mm in plan from the project origin."),
      path: z
        .array(planPoint)
        .min(2)
        .max(200)
        .optional()
        .describe("Open polyline (≥ 2 points), mm in plan: stairs, ramps; walls and wall foundations become one object per segment."),
      contour: z
        .array(planPoint)
        .min(3)
        .max(200)
        .optional()
        .describe("Closed outline (≥ 3 points; the closing segment is added), mm in plan: floors, roofs, rooms, openings (host: the floor)."),
      baseline_3d: z
        .object({ start: spacePoint, end: spacePoint })
        .optional()
        .describe("3D baseline of a beam: x, y in plan from the project origin, z relative to the level (mm)."),
      placement: z
        .object({
          x: coordinate,
          y: coordinate,
          z: coordinate.default(0).describe("mm above the level (placement elevation; the vertical offset is a separate parameter)."),
          rotation_deg: z.number().min(-360).max(360).default(0).describe("Rotation in plan, degrees counter-clockwise from the X axis."),
        })
        .optional()
        .describe("Insertion point of an object placed on a level (column, equipment...)."),
      dry_run: dryRunField(false),
      request_id: requestIdField,
    },
    handler: async (args, ctx) =>
      runWrite(ctx, "renga_create_element", "elements.create", {
        type: args.type,
        host_object_id: args.host_object_id,
        style: args.style,
        style_id: args.style_id,
        baseline: args.baseline,
        path: args.path,
        contour: args.contour,
        baseline_3d: args.baseline_3d,
        placement: args.placement,
      }, {
        dryRun: args.dry_run,
        requestId: args.request_id,
      }),
  }),

  defineTool({
    name: "renga_delete_element",
    title: "Delete objects",
    description:
      "Deletes objects by id (IModel.DeleteObjectById) in one Renga operation. Dependent objects (e.g. windows in a wall) are deleted too — the dry run lists them. Defaults to dry_run=true; applying requires dry_run=false AND confirm=true. At most 50 objects per call.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: true, idempotentHint: false },
    input: {
      element_ids: elementIds(50),
      dry_run: dryRunField(true),
      confirm: z.boolean().optional().describe("Must be true to actually delete."),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      requireConfirm(!args.dry_run, args.confirm, "Deleting objects requires confirm=true. Review the dry-run result (including dependent objects) first.");
      return runWrite(ctx, "renga_delete_element", "elements.delete", { element_ids: args.element_ids }, { dryRun: args.dry_run, requestId: args.request_id });
    },
  }),

  defineTool({
    name: "renga_move_elements",
    title: "Move objects",
    description:
      "Moves objects by dx, dy, dz (mm) in one Renga operation. Objects with a straight plan baseline (walls...) are moved by rebuilding the baseline (plan only: change the vertical offset parameter to move them up or down); objects with an insertion point by IPlacement3D.Move + ILevelObject.SetPlacement. Pinned objects are refused; doors and windows cannot be moved through the API (delete and create them again). If Renga does not apply the move, the operation is rolled back. The dry run shows old and new coordinates; the result is read back in 'verification'. Defaults to dry_run=true; applying requires dry_run=false AND confirm=true. At most 50 objects per call.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: false },
    input: {
      element_ids: elementIds(50),
      dx: coordinate.default(0),
      dy: coordinate.default(0),
      dz: coordinate.default(0),
      dry_run: dryRunField(true),
      confirm: z.boolean().optional().describe("Must be true to actually move."),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      requireConfirm(!args.dry_run, args.confirm, "Moving objects requires confirm=true. Review the dry-run result (old and new coordinates) first.");
      return runWrite(ctx, "renga_move_elements", "elements.move", { element_ids: args.element_ids, dx: args.dx, dy: args.dy, dz: args.dz }, {
        dryRun: args.dry_run,
        requestId: args.request_id,
      });
    },
  }),

  defineTool({
    name: "renga_connect_mep_system",
    title: "Connect two ports with a pipe, duct or electrical line",
    description:
      "Asks Renga to build an engineering connection between two ports (IEngineeringObjectConnector.CreatePipeSystemConnection / CreateDuctSystemConnection / CreateElectricalSystemConnection): Renga generates the route, segments and fittings itself. Endpoints are {element_id, port} from renga_get_ports; port=-1 is allowed only for a Route object (connect to the route). The system category decides the discipline: pipe (DomesticColdWater, DomesticHotWater, DomesticSewerage, WaterHeating, ...), duct (Ventilation, Exhaust, ...) or electrical (LightingCircuit, PowerCircuit, OtherElectricalSystem). Both ports must accept the category and be free. " +
      "Modes: dry_run=true (default) only validates; preview=true runs the connection in Renga, reports what was created and rolls it back (the model is unchanged); dry_run=false with confirm=true applies it as one undo step. The operation is rolled back when Renga creates nothing or a port stays unconnected. Keep style lists short: Renga may reject long fitting lists. A generated route is not an engineering design: check slopes, clashes and penetrations.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: false },
    input: {
      system_category: z.enum([
        "DomesticColdWater", "DomesticHotWater", "DomesticSewerage", "DomesticGasSupply", "WaterFireExtinguishing", "WaterHeating",
        "GasFireExtinguishing", "StormDrain", "IndustrialColdWater", "IndustrialHotWater", "IndustrialSewerage", "OtherPipeSystem",
        "Ventilation", "Exhaust", "Pressurization", "SmokeExhaust", "Vacuum", "OtherDuctSystem",
        "LightingCircuit", "PowerCircuit", "OtherElectricalSystem",
      ]),
      source: endpoint.describe("Start: object and port index."),
      target: endpoint.describe("End: object and port index."),
      height_main_mm: lengthMm.optional().describe("Height of the main line above the level (IPipe/Duct/ElectricalSystemConnectionParameters)."),
      height_branch_mm: lengthMm.optional().describe("Height of branches (pipe/duct only)."),
      offset_main_mm: lengthMm.optional(),
      offset_branch_mm: lengthMm.optional().describe("Pipe/duct only."),
      consider_enclosing_structures_main: z.boolean().optional(),
      consider_enclosing_structures_branch: z.boolean().optional().describe("Pipe/duct only."),
      styles_main: styleIds.optional().describe("Pipe / duct / circuit line style ids for the main line (renga_get_object_types / styles)."),
      styles_branch: styleIds.optional().describe("Pipe/duct only."),
      insulation_main: z.number().int().min(0).optional().describe("Insulation style id for main styles (0 = none)."),
      insulation_branch: z.number().int().min(0).optional(),
      fitting_styles: styleIds.optional().describe("Pipe/duct only. Fitting style ids; keep the list short."),
      preview: z.boolean().default(false).describe("true: execute in Renga, report the result and roll back."),
      dry_run: dryRunField(true),
      confirm: z.boolean().optional().describe("Must be true to apply (dry_run=false)."),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      const { preview, dry_run, confirm, request_id, ...params } = args;
      if (preview) {
        // Executed in Renga and always rolled back: serialised with writes, not journaled.
        return ctx.bridge.request<Record<string, unknown>>("mep.connect", compact({ ...params, preview: true, dry_run: true }), { write: true });
      }
      requireConfirm(!dry_run, confirm, "Creating an engineering connection requires confirm=true. Run with dry_run=true or preview=true first.");
      return runWrite(ctx, "renga_connect_mep_system", "mep.connect", params, { dryRun: dry_run, requestId: request_id });
    },
  }),

  defineTool({
    name: "renga_set_roof_slopes",
    title: "Change roof slopes",
    description:
      "Changes edges of one roof (IRoofSlopes) in one Renga operation. Edge index i is the i-th edge of the roof contour (see renga_get_element_geometry: baseline and roof_slopes). For each edge: shape ('single_slope' or 'gable'), slope_angle (degrees), slope_level (mm) and overhang (mm); a gable edge takes no angle or level. Units follow the documentation and are reported as unverified until checked against the Renga UI. The result returns slopes before and after; check the roof in 3D: a successful call does not prove the roof closes as intended. Defaults to dry_run=true; applying requires dry_run=false AND confirm=true.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
    input: {
      element_id: elementId,
      edges: z
        .array(
          z.object({
            index: z.number().int().min(0).max(199),
            shape: z.enum(["single_slope", "gable"]).optional(),
            slope_angle: z.number().finite().min(0).max(89).optional(),
            slope_level: coordinate.optional(),
            overhang: z.number().finite().min(0).max(10_000).optional(),
          }),
        )
        .min(1)
        .max(200),
      dry_run: dryRunField(true),
      confirm: z.boolean().optional().describe("Must be true to apply."),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      requireConfirm(!args.dry_run, args.confirm, "Changing roof slopes requires confirm=true. Review the dry-run result first.");
      return runWrite(ctx, "renga_set_roof_slopes", "roof.set_slopes", { element_id: args.element_id, edges: args.edges }, {
        dryRun: args.dry_run,
        requestId: args.request_id,
      });
    },
  }),

  defineTool({
    name: "renga_set_element_style",
    title: "Change the style of objects",
    description:
      "Sets the style of objects (DoorStyleId, WindowStyleId, ColumnStyleId, BeamStyleId, EquipmentStyleId...) in one Renga operation, e.g. to turn a door drawn as an empty opening into a real door. 'style' is a style name (case-insensitive; a unique part of the name is enough), a style id or \"none\". All objects must use the same style collection (only doors, or only windows...). The dry run shows the current and the new style of each object. Defaults to dry_run=true; applying requires dry_run=false AND confirm=true. At most 50 objects.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
    input: {
      element_ids: elementIds(50),
      style: styleSpec,
      dry_run: dryRunField(true),
      confirm: z.boolean().optional().describe("Must be true to apply."),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      requireConfirm(!args.dry_run, args.confirm, "Changing styles requires confirm=true. Review the dry-run result first.");
      return runWrite(ctx, "renga_set_element_style", "styles.assign", { element_ids: args.element_ids, style: args.style }, {
        dryRun: args.dry_run,
        requestId: args.request_id,
      });
    },
  }),

  defineTool({
    name: "renga_create_style",
    title: "Create a style (experimental)",
    description:
      "EXPERIMENTAL. Door and window styles cannot be created (refused): their filling (leaves/полотно, sashes) is not in the API, and a door style without a leaf crashed Renga — create those in Renga and edit them with renga_set_style_parameters. Creates an empty style with a name in a project style collection (IEntityCollection.Create, style entity type in INewEntityArgs.TypeIdS). Its settings are changed afterwards, one step at a time, with renga_set_style_parameters. In a test on Renga 9.3 Renga crashed shortly after an API-created door style was edited: use only in a test project, after the user has saved their work, and tell the user. A new door or window style gets Renga's default filling (leaves and glazing are not API parameters). Applying requires dry_run=false, confirm=true AND experimental=true.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: false },
    input: {
      collection: z.enum(styleCollections),
      name: z.string().min(1).max(256),
      category_id: z.number().int().positive().optional().describe("Category id for category-based styles (equipment...)."),
      experimental: z.boolean().optional().describe("Must be true to create (acknowledges the crash risk)."),
      dry_run: dryRunField(true),
      confirm: z.boolean().optional().describe("Must be true to create."),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      requireConfirm(!args.dry_run, args.confirm, "Creating a style requires confirm=true. Review the dry-run result first.");
      return runWrite(
        ctx,
        "renga_create_style",
        "styles.create",
        { collection: args.collection, name: args.name, category_id: args.category_id, experimental: args.experimental },
        { dryRun: args.dry_run, requestId: args.request_id },
      );
    },
  }),

  defineTool({
    name: "renga_set_style_parameters",
    title: "Change style parameters",
    description:
      "Changes parameters of one existing style (its IParameterContainer) in one Renga operation, e.g. a door style's lining, threshold, casing, transom, material; lengths in mm, must be positive. Some parameters exist only after another one is switched on (e.g. lining dimensions after Lining=true): change one feature per call and read 'became_writable'. List parameters: Casing and TransomConstruction accept the item text (Наличники: \"Нет\", \"Снаружи\", \"Изнутри\", \"Изнутри и снаружи\"; Тип фрамуги: \"Нет\", \"Глухая\", \"Остеклённая\") mapped by a table verified on Renga 9.3; other list parameters accept only codes already used by some style of the same collection. Recommended order for a new door style (verified on Renga 9.3): create it, then switch on one feature per call (Lining, Casing, TransomConstruction...) — Renga fills in default dimensions — then change the dimensions. The result compares requested and actual values after Apply. Defaults to dry_run=true; applying requires dry_run=false AND confirm=true. Changing a style changes every object that uses it.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
    input: {
      collection: z.string().min(1).max(64).describe("Style collection, e.g. DoorStyles, WindowStyles."),
      style: styleSpec,
      parameters: z.array(z.object({ parameter: z.string().min(1).max(256), value: scalar })).min(1).max(30),
      dry_run: dryRunField(true),
      confirm: z.boolean().optional().describe("Must be true to apply."),
      request_id: requestIdField,
    },
    handler: async (args, ctx) => {
      requireConfirm(!args.dry_run, args.confirm, "Changing a style requires confirm=true: it changes every object that uses the style.");
      return runWrite(ctx, "renga_set_style_parameters", "styles.set_parameters", { collection: args.collection, style: args.style, parameters: args.parameters }, {
        dryRun: args.dry_run,
        requestId: args.request_id,
      });
    },
  }),

  defineTool({
    name: "renga_create_custom_property",
    title: "Create a project property",
    description:
      "Registers a new property in the project (IPropertyManager.CreatePropertyDescription + RegisterPropertyS2) and optionally assigns it to object types. Types: Double, String, Angle, Area, Boolean, Enumeration, Integer, Length, Logical, Mass, Volume. Enumeration requires enum_items.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: false },
    input: {
      name: z.string().min(1).max(256),
      type: z.enum(["Double", "String", "Angle", "Area", "Boolean", "Enumeration", "Integer", "Length", "Logical", "Mass", "Volume"]),
      id: guid.optional().describe("Property GUID (generated when omitted). Use a fixed GUID to keep the same property across projects."),
      enum_items: z.array(z.string().min(1).max(256)).max(500).optional(),
      assign_to_types: objectTypes.optional(),
      dry_run: dryRunField(false),
      request_id: requestIdField,
    },
    handler: async (args, ctx) =>
      runWrite(
        ctx,
        "renga_create_custom_property",
        "properties.register",
        { name: args.name, type: args.type, id: args.id, enum_items: args.enum_items, assign_to_types: args.assign_to_types },
        { dryRun: args.dry_run, requestId: args.request_id },
      ),
  }),

  defineTool({
    name: "renga_assign_property",
    title: "Assign a property to object types",
    description:
      "Assigns a registered project property to object types (IPropertyManager.AssignPropertyToTypeS). In Renga properties are assigned to object TYPES, not to individual objects; after assignment every object of the type has the property.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
    input: {
      property: z.string().min(1).max(256).describe("Property name or GUID."),
      types: objectTypes.min(1),
      dry_run: dryRunField(false),
      request_id: requestIdField,
    },
    handler: async (args, ctx) =>
      runWrite(ctx, "renga_assign_property", "properties.assign", { property: args.property, types: args.types }, { dryRun: args.dry_run, requestId: args.request_id }),
  }),

  defineTool({
    name: "renga_save_project",
    title: "Save the project",
    description:
      "Saves the open project to its existing file (IProject.Save). Projects that were never saved need 'Save as' in Renga first. Requires confirm=true.",
    kind: "write",
    annotations: { readOnlyHint: false, destructiveHint: true, idempotentHint: true },
    input: {
      confirm: z.boolean().optional().describe("Must be true to save."),
      dry_run: dryRunField(false),
    },
    handler: async (args, ctx) => {
      requireConfirm(!args.dry_run, args.confirm, "Saving the project requires confirm=true.");
      return runWrite(ctx, "renga_save_project", "project.save", {}, { dryRun: args.dry_run });
    },
  }),
];
