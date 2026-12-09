import type { FieldCell, SnapshotElement } from "../audit/types.js";

export interface Column {
  header: string;
  get: (el: SnapshotElement) => unknown;
}

function cellValue(c: FieldCell | Record<string, unknown> | undefined): unknown {
  if (!c || (c as FieldCell).exists === false) {
    return null;
  }
  const cell = c as FieldCell;
  return cell.has_value === false ? null : (cell.value ?? null);
}

function unitOf(rows: SnapshotElement[], pick: (el: SnapshotElement) => FieldCell | undefined): string | null {
  for (const r of rows) {
    const u = pick(r)?.unit;
    if (u) {
      return u;
    }
  }
  return null;
}

/** Column layout for exporting snapshot rows. Units are part of the header (e.g. "quantity:NetVolume [m3]"). */
export function buildColumns(
  rows: SnapshotElement[],
  spec: { properties: string[]; parameters: string[]; quantities: string[]; include_materials: boolean; include_mark: boolean },
): Column[] {
  const columns: Column[] = [
    { header: "id", get: (e) => e.id },
    { header: "unique_id", get: (e) => e.unique_id },
    { header: "type_name", get: (e) => e.type_name },
    { header: "name", get: (e) => e.name },
    { header: "level_name", get: (e) => e.level_name },
  ];
  if (spec.include_mark) {
    columns.push({ header: "mark", get: (e) => e.mark ?? null });
  }
  for (const key of spec.properties) {
    const unit = unitOf(rows, (e) => e.properties?.[key] as FieldCell | undefined);
    columns.push({ header: `property:${key}${unit ? ` [${unit}]` : ""}`, get: (e) => cellValue(e.properties?.[key]) });
  }
  for (const key of spec.parameters) {
    const unit = unitOf(rows, (e) => e.parameters?.[key]);
    columns.push({ header: `parameter:${key}${unit ? ` [${unit}]` : " [raw]"}`, get: (e) => cellValue(e.parameters?.[key]) });
  }
  for (const key of spec.quantities) {
    const unit = unitOf(rows, (e) => e.quantities?.[key]);
    columns.push({ header: `quantity:${key}${unit ? ` [${unit}]` : ""}`, get: (e) => cellValue(e.quantities?.[key]) });
  }
  if (spec.include_materials) {
    columns.push({ header: "material", get: (e) => e.material?.material_name ?? null });
    columns.push({ header: "layered_material", get: (e) => e.material?.layered_material_name ?? null });
  }
  return columns;
}

/**
 * RFC 4180 CSV with a UTF-8 BOM (Excel opens Cyrillic text correctly). Values starting with
 * = + - @ (and tab / CR) are prefixed with an apostrophe to prevent spreadsheet formula injection;
 * negative numbers are left intact because they are written as numbers.
 */
export function toCsv(rows: SnapshotElement[], columns: Column[], delimiter: string): string {
  const escape = (value: unknown): string => {
    if (value === null || value === undefined) {
      return "";
    }
    if (typeof value === "number") {
      return Number.isFinite(value) ? String(value) : "";
    }
    let s = typeof value === "string" ? value : typeof value === "boolean" ? String(value) : JSON.stringify(value);
    if (/^[=+\-@\t\r]/.test(s)) {
      s = "'" + s;
    }
    if (s.includes(delimiter) || s.includes('"') || s.includes("\n") || s.includes("\r")) {
      s = '"' + s.replace(/"/g, '""') + '"';
    }
    return s;
  };
  const lines = [columns.map((c) => escape(c.header)).join(delimiter)];
  for (const row of rows) {
    lines.push(columns.map((c) => escape(c.get(row))).join(delimiter));
  }
  return "﻿" + lines.join("\r\n") + "\r\n";
}

export function toJsonRows(rows: SnapshotElement[], columns: Column[]): Record<string, unknown>[] {
  return rows.map((r) => Object.fromEntries(columns.map((c) => [c.header, c.get(r) ?? null])));
}

/** Allows letters (incl. Cyrillic), digits, space, dot, dash, underscore and parentheses. */
export function sanitizeFileName(name: string, extension: "csv" | "json" | "ifc"): string {
  const base = name.replace(new RegExp(`\\.${extension}$`, "i"), "").trim();
  if (!/^[\p{L}\p{N} ._()-]{1,120}$/u.test(base) || base.startsWith(".") || base.includes("..")) {
    throw new Error("file_name may contain only letters, digits, spaces, '.', '_', '-', '(' and ')' (max 120 characters).");
  }
  return `${base}.${extension}`;
}
