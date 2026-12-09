import type { Condition } from "../schemas/common.js";
import type { FieldCell, FieldRef, SnapshotElement } from "./types.js";

/** Value of a field on a snapshot element. `exists=false` when the object does not have the field. */
export interface FieldValue {
  exists: boolean;
  value: unknown;
}

export function fieldLabel(ref: FieldRef): string {
  return ref.key ? `${ref.field}:${ref.key}` : ref.field;
}

/** Snapshot key for a field (the bridge keys properties/parameters/quantities by the requested key). */
export function readField(el: SnapshotElement, ref: FieldRef): FieldValue {
  switch (ref.field) {
    case "name":
      return { exists: true, value: el.name };
    case "mark":
      return el.mark === undefined || el.mark === null ? { exists: false, value: null } : { exists: true, value: el.mark };
    case "type":
      return { exists: true, value: el.type_name };
    case "level":
      return el.level_name ? { exists: true, value: el.level_name } : { exists: false, value: null };
    case "property":
      return cell(el.properties?.[ref.key ?? ""] as FieldCell | undefined);
    case "parameter":
      return cell(el.parameters?.[ref.key ?? ""]);
    case "quantity":
      return cell(el.quantities?.[ref.key ?? ""]);
  }
}

function cell(c: FieldCell | undefined): FieldValue {
  if (!c || c.exists === false) {
    return { exists: false, value: null };
  }
  return { exists: true, value: c.has_value === false ? null : (c.value ?? null) };
}

export function isEmpty(value: unknown): boolean {
  return value === null || value === undefined || (typeof value === "string" && value.trim() === "");
}

export function asString(value: unknown): string {
  if (value === null || value === undefined) {
    return "";
  }
  return typeof value === "string" ? value : String(value);
}

function toNumber(value: unknown): number | null {
  if (typeof value === "number" && Number.isFinite(value)) {
    return value;
  }
  if (typeof value === "string" && value.trim() !== "" && Number.isFinite(Number(value))) {
    return Number(value);
  }
  return null;
}

function nearlyEqual(a: number, b: number): boolean {
  return Math.abs(a - b) <= 1e-9 * Math.max(1, Math.abs(a), Math.abs(b));
}

function equalValues(actual: unknown, expected: unknown, caseSensitive: boolean): boolean {
  if (typeof expected === "number") {
    const a = toNumber(actual);
    return a !== null && nearlyEqual(a, expected);
  }
  if (typeof expected === "boolean") {
    return actual === expected || asString(actual).toLowerCase() === String(expected);
  }
  const e = asString(expected);
  const a = asString(actual);
  return caseSensitive ? a === e : a.toLocaleLowerCase() === e.toLocaleLowerCase();
}

/**
 * Same semantics as the bridge (Services/ConditionEvaluator.cs): missing values never satisfy
 * positive comparisons; not_equals / not_contains are satisfied by missing values.
 */
export function evaluateCondition(op: Condition["op"], field: FieldValue, expected: Condition["value"], caseSensitive = false): boolean {
  switch (op) {
    case "exists":
      return field.exists;
    case "not_exists":
      return !field.exists;
    case "empty":
      return !field.exists || isEmpty(field.value);
    case "not_empty":
      return field.exists && !isEmpty(field.value);
  }
  if (expected === undefined) {
    throw new Error(`Operator '${op}' requires 'value'.`);
  }
  if (!field.exists || field.value === null || field.value === undefined) {
    return op === "not_equals" || op === "not_contains";
  }
  const actual = field.value;
  const norm = (s: string) => (caseSensitive ? s : s.toLocaleLowerCase());
  switch (op) {
    case "equals":
      return equalValues(actual, expected, caseSensitive);
    case "not_equals":
      return !equalValues(actual, expected, caseSensitive);
    case "in":
      if (!Array.isArray(expected)) {
        throw new Error("Operator 'in' requires an array value.");
      }
      return expected.some((v) => equalValues(actual, v, caseSensitive));
    case "contains":
      return norm(asString(actual)).includes(norm(asString(expected)));
    case "not_contains":
      return !norm(asString(actual)).includes(norm(asString(expected)));
    case "starts_with":
      return norm(asString(actual)).startsWith(norm(asString(expected)));
    case "ends_with":
      return norm(asString(actual)).endsWith(norm(asString(expected)));
    case "regex":
      return safeRegex(asString(expected), caseSensitive ? "u" : "iu").test(asString(actual));
    case "gt":
    case "gte":
    case "lt":
    case "lte": {
      const a = toNumber(actual);
      if (typeof expected !== "number") {
        throw new Error(`Operator '${op}' requires a numeric value.`);
      }
      if (a === null) {
        return false;
      }
      return op === "gt" ? a > expected : op === "gte" ? a >= expected : op === "lt" ? a < expected : a <= expected;
    }
  }
}

/** Compiles a user regular expression with basic protection against catastrophic patterns. */
export function safeRegex(pattern: string, flags: string): RegExp {
  if (pattern.length > 500) {
    throw new Error("Regular expression is too long (max 500 characters).");
  }
  // Reject nested quantifiers such as (a+)+ or (a*)* that can backtrack exponentially.
  if (/\((?:[^()\\]|\\.)*[+*](?:[^()\\]|\\.)*\)\s*[+*{]/.test(pattern)) {
    throw new Error("Regular expression contains nested quantifiers and is not allowed.");
  }
  try {
    return new RegExp(pattern, flags);
  } catch (e) {
    throw new Error("Invalid regular expression: " + (e as Error).message);
  }
}
