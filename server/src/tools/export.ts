import { mkdir, stat, writeFile } from "node:fs/promises";
import { basename, join } from "node:path";
import { z } from "zod";
import { loadSnapshot } from "../audit/snapshot.js";
import { ErrorCode, ToolError } from "../errors/codes.js";
import { buildColumns, sanitizeFileName, toCsv, toJsonRows } from "../export/tabular.js";
import { filterShape, quantityNames } from "../schemas/common.js";
import { compact, defineTool, type ToolContext } from "./framework.js";

const mappingFile = z
  .string()
  .min(1)
  .max(200)
  .optional()
  .describe("File name (not a path) inside RENGA_MCP_IFC_MAPPING_DIR.");

/** Resolves a mapping file name inside RENGA_MCP_IFC_MAPPING_DIR; never accepts paths. */
async function resolveMappingFile(ctx: ToolContext, param: string, name: string | undefined): Promise<string | undefined> {
  if (name === undefined) {
    return undefined;
  }
  if (!ctx.config.ifcMappingDir) {
    throw new ToolError(ErrorCode.ExportNotConfigured, `${param} needs RENGA_MCP_IFC_MAPPING_DIR: set it to the directory with Renga IFC mapping files.`);
  }
  if (basename(name) !== name || name.includes("..")) {
    throw new ToolError(ErrorCode.InvalidArgument, `${param} must be a file name without directories.`);
  }
  const path = join(ctx.config.ifcMappingDir, name);
  try {
    if (!(await stat(path)).isFile()) {
      throw new ToolError(ErrorCode.InvalidArgument, `${param}: ${name} is not a file.`);
    }
  } catch (e) {
    if (e instanceof ToolError) {
      throw e;
    }
    throw new ToolError(ErrorCode.NotFound, `${param}: ${name} was not found in RENGA_MCP_IFC_MAPPING_DIR.`);
  }
  return path;
}

export const exportTools = [
  defineTool({
    name: "renga_export_data",
    title: "Export model data (JSON / CSV)",
    description:
      "Exports objects with selected properties, parameters, quantities and materials as JSON or CSV. destination=inline returns the data in the result (small exports); destination=file writes into the server's export directory (RENGA_MCP_EXPORT_DIR) and returns the file path. CSV uses UTF-8 with BOM; units are in the column headers. Does not change the model.",
    kind: "local",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
    input: {
      format: z.enum(["json", "csv"]).default("csv"),
      destination: z.enum(["inline", "file"]).default("inline"),
      file_name: z.string().min(1).max(120).optional().describe("File name without directories (extension added automatically)."),
      overwrite: z.boolean().default(false),
      csv_delimiter: z.enum([";", ",", "\t"]).default(";").describe("';' suits Excel with Russian regional settings."),
      ...filterShape,
      properties: z.array(z.string().min(1).max(256)).max(50).default([]),
      all_properties: z.boolean().default(false).describe("Include every property of each object (JSON only)."),
      parameters: z.array(z.string().min(1).max(256)).max(50).default([]),
      quantities: quantityNames.max(20).default([]),
      include_materials: z.boolean().default(false),
      include_mark: z.boolean().default(true),
      max_elements: z.number().int().min(1).max(100_000).default(2_000),
    },
    handler: async (args, ctx) => {
      if (args.destination === "file" && !ctx.config.exportDir) {
        throw new ToolError(ErrorCode.ExportNotConfigured, "File export is disabled: set RENGA_MCP_EXPORT_DIR to an absolute directory path.");
      }
      if (args.all_properties && args.format === "csv") {
        throw new ToolError(ErrorCode.InvalidArgument, "all_properties is supported only for format=json; list the properties for CSV.");
      }
      const max = Math.min(args.max_elements, ctx.config.maxAuditElements);
      const snapshot = await loadSnapshot(
        ctx.bridge,
        {
          properties: args.properties,
          parameters: args.parameters,
          quantities: args.quantities,
          include_materials: args.include_materials,
          include_mark: args.include_mark,
          all_properties: args.all_properties,
        },
        { types: args.types, level_ids: args.level_ids, ids: args.ids, name_contains: args.name_contains },
        max,
      );
      const columns = buildColumns(snapshot.elements, args);
      const meta = {
        format: args.format,
        rows: snapshot.elements.length,
        total_matched: snapshot.total_matched,
        truncated: snapshot.truncated,
        columns: columns.map((c) => c.header),
        units: snapshot.units,
      };

      const content =
        args.format === "csv"
          ? toCsv(snapshot.elements, columns, args.csv_delimiter)
          : JSON.stringify({ exported_at: new Date().toISOString(), ...meta, elements: args.all_properties ? snapshot.elements : toJsonRows(snapshot.elements, columns) }, null, 2);

      if (args.destination === "inline") {
        return { ...meta, content };
      }

      let fileName: string;
      try {
        fileName = sanitizeFileName(args.file_name ?? `renga-export-${new Date().toISOString().replace(/[:.]/g, "-")}`, args.format);
      } catch (e) {
        throw new ToolError(ErrorCode.InvalidArgument, (e as Error).message);
      }
      const dir = ctx.config.exportDir!;
      const path = join(dir, fileName);
      await mkdir(dir, { recursive: true });
      try {
        await writeFile(path, content, { encoding: "utf8", flag: args.overwrite ? "w" : "wx" });
      } catch (e) {
        const err = e as NodeJS.ErrnoException;
        if (err.code === "EEXIST") {
          throw new ToolError(ErrorCode.InvalidArgument, `File ${fileName} already exists. Use overwrite=true or another file_name.`);
        }
        throw new ToolError(ErrorCode.OperationFailed, `Could not write ${path}: ${err.message}`);
      }
      ctx.log.info("Exported model data", { path, rows: meta.rows });
      return { ...meta, file_path: path, bytes: Buffer.byteLength(content, "utf8") };
    },
  }),

  defineTool({
    name: "renga_export_ifc",
    title: "Export the project to IFC (Renga exporter)",
    description:
      "Exports the open project to IFC4 with Renga's own exporter (IProject.ExportToIfc2 with IIfcExportSettings, as in the Renga SDK sample ExportIfcDwgDxf). The file is written into RENGA_MCP_EXPORT_DIR. Optional mapping files (IFC parameter mapping, type mapping, object-to-layer mapping) are referenced by file name inside RENGA_MCP_IFC_MAPPING_DIR; export options that are not given keep Renga's defaults. Does not change the model. Large models can take minutes; other Renga requests wait meanwhile. Use dry_run=true to validate the paths first.",
    kind: "read",
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true, openWorldHint: false },
    input: {
      file_name: z.string().min(1).max(120).describe("Output file name without directories; .ifc is appended if missing."),
      overwrite: z.boolean().default(false).describe("Replace an existing file with the same name."),
      parameter_mapping_file: mappingFile,
      type_mapping_file: mappingFile,
      layer_mapping_file: mappingFile,
      approximate_curves: z.boolean().optional().describe("Approximate curves with lines and arcs."),
      voids_as_reference: z.boolean().optional().describe("Export 'Body' openings and holes as 'Reference'."),
      split_layered_material_into_parts: z.boolean().optional().describe("Split objects with layered materials into parts."),
      geometric_representation_without_cutting: z.boolean().optional().describe("Export object geometry without cutting."),
      dry_run: z.boolean().default(false).describe("Only validate paths and settings; nothing is exported."),
    },
    handler: async (args, ctx) => {
      if (!ctx.config.exportDir) {
        throw new ToolError(ErrorCode.ExportNotConfigured, "IFC export is disabled: set RENGA_MCP_EXPORT_DIR to an absolute directory path.");
      }
      let fileName: string;
      try {
        fileName = sanitizeFileName(args.file_name, "ifc");
      } catch (e) {
        throw new ToolError(ErrorCode.InvalidArgument, (e as Error).message);
      }
      await mkdir(ctx.config.exportDir, { recursive: true });
      const params = compact({
        file_path: join(ctx.config.exportDir, fileName),
        overwrite: args.overwrite,
        ifc_version: "IFC4",
        parameter_mapping_file: await resolveMappingFile(ctx, "parameter_mapping_file", args.parameter_mapping_file),
        type_mapping_file: await resolveMappingFile(ctx, "type_mapping_file", args.type_mapping_file),
        layer_mapping_file: await resolveMappingFile(ctx, "layer_mapping_file", args.layer_mapping_file),
        approximate_curves: args.approximate_curves,
        voids_as_reference: args.voids_as_reference,
        split_layered_material_into_parts: args.split_layered_material_into_parts,
        geometric_representation_without_cutting: args.geometric_representation_without_cutting,
        dry_run: args.dry_run,
      });
      const result = await ctx.bridge.request<Record<string, unknown>>("project.export_ifc", params, { timeoutMs: ctx.config.ifcExportTimeoutMs });
      if (!args.dry_run) {
        ctx.log.info("Exported IFC", { path: params.file_path, size_bytes: result.size_bytes, duration_ms: result.duration_ms });
      }
      return result;
    },
  }),
];
