import { asString, evaluateCondition, fieldLabel, isEmpty, readField, safeRegex } from "./conditions.js";
import type { FieldRef, Finding, Rule, SnapshotElement } from "./types.js";

/** What the bridge snapshot must contain to evaluate a set of rules. */
export interface SnapshotRequest {
  types: string[] | null;
  properties: string[];
  parameters: string[];
  quantities: string[];
  include_materials: boolean;
  include_mark: boolean;
}

export function snapshotRequestFor(rules: Rule[]): SnapshotRequest {
  const properties = new Set<string>();
  const parameters = new Set<string>();
  const quantities = new Set<string>();
  let includeMaterials = false;
  let includeMark = false;
  let allTypes = false;
  const types = new Set<string>();

  const addField = (f: FieldRef) => {
    if (f.field === "mark") {
      includeMark = true;
    }
    if (!f.key) {
      return;
    }
    if (f.field === "property") {
      properties.add(f.key);
    } else if (f.field === "parameter") {
      parameters.add(f.key);
    } else if (f.field === "quantity") {
      quantities.add(f.key);
    }
  };

  for (const rule of rules) {
    if (!rule.types || rule.types.length === 0) {
      allTypes = true;
    } else {
      rule.types.forEach((t) => types.add(t));
    }
    switch (rule.kind) {
      case "required":
        rule.fields.forEach(addField);
        break;
      case "unique":
      case "pattern":
      case "allowed_values":
        addField(rule.field);
        break;
      case "consistency":
        addField(rule.key_field);
        addField(rule.dependent_field);
        break;
      case "material":
        includeMaterials = true;
        break;
      case "condition":
        [...rule.when, ...rule.require].forEach((c) => addField({ field: c.field, key: c.key }));
        break;
    }
  }
  return {
    types: allTypes ? null : [...types],
    properties: [...properties],
    parameters: [...parameters],
    quantities: [...quantities],
    include_materials: includeMaterials,
    include_mark: includeMark,
  };
}

export interface AuditSummary {
  elements_checked: number;
  findings_total: number;
  by_severity: Record<string, number>;
  by_rule: Record<string, number>;
}

export interface AuditResult {
  findings: Finding[];
  summary: AuditSummary;
}

function typeMatches(rule: Rule, el: SnapshotElement): boolean {
  if (!rule.types || rule.types.length === 0) {
    return true;
  }
  return rule.types.some((t) => t.toLowerCase() === el.type_name.toLowerCase() || t.replace(/[{}]/g, "").toLowerCase() === el.type_id.toLowerCase());
}

function finding(rule: Rule, el: SnapshotElement, code: string, message: string, field: string | null, observed: unknown, expected: unknown, recommendation: string): Finding {
  return {
    rule_id: rule.id,
    rule_code: code,
    message,
    element_id: el.id,
    unique_id: el.unique_id,
    type_name: el.type_name,
    element_name: el.name,
    level_name: el.level_name,
    field,
    observed: observed ?? null,
    expected: expected ?? null,
    severity: rule.severity,
    recommendation: rule.recommendation ?? recommendation,
    normative: rule.normative,
    reference: rule.reference ?? null,
  };
}

function normalizeKey(value: unknown, caseSensitive = false): string {
  const s = asString(value).trim();
  return caseSensitive ? s : s.toLocaleLowerCase();
}

/** Evaluates rules against snapshot elements. Pure function: no I/O, deterministic order. */
export function runAudit(rules: Rule[], elements: SnapshotElement[]): AuditResult {
  const findings: Finding[] = [];
  for (const rule of rules) {
    const scope = elements.filter((e) => typeMatches(rule, e));
    switch (rule.kind) {
      case "required":
        for (const el of scope) {
          for (const f of rule.fields) {
            const v = readField(el, f);
            if (!v.exists) {
              findings.push(
                finding(rule, el, "MISSING_FIELD", `${fieldLabel(f)} is not available on this object`, fieldLabel(f), null, "present and filled",
                  f.field === "property" ? "Assign the property to this object type (renga_assign_property) and fill it in." : "Check that the object type supports this field."),
              );
            } else if (isEmpty(v.value)) {
              findings.push(finding(rule, el, "EMPTY_VALUE", `${fieldLabel(f)} is empty`, fieldLabel(f), v.value, "non-empty value", "Fill in the value."));
            }
          }
        }
        break;

      case "unique": {
        const groups = new Map<string, SnapshotElement[]>();
        for (const el of scope) {
          const v = readField(el, rule.field);
          if (rule.ignore_empty && (!v.exists || isEmpty(v.value))) {
            continue;
          }
          const scopeKey = rule.scope === "type" ? el.type_name : rule.scope === "level" ? String(el.level_id ?? "-") : "*";
          const key = scopeKey + "\u0000" + normalizeKey(v.value);
          groups.set(key, [...(groups.get(key) ?? []), el]);
        }
        for (const group of groups.values()) {
          if (group.length < 2) {
            continue;
          }
          for (const el of group) {
            const v = readField(el, rule.field).value;
            findings.push(
              finding(rule, el, "DUPLICATE_VALUE", `${fieldLabel(rule.field)} '${asString(v)}' is shared by ${group.length} objects (scope: ${rule.scope})`, fieldLabel(rule.field), v,
                "unique value", `Make the value unique. Other objects with this value: ${group.filter((g) => g !== el).map((g) => g.id).slice(0, 20).join(", ")}.`),
            );
          }
        }
        break;
      }

      case "pattern": {
        const re = safeRegex(rule.pattern, rule.case_sensitive ? "u" : "iu");
        for (const el of scope) {
          const v = readField(el, rule.field);
          if (!v.exists || isEmpty(v.value)) {
            if (!rule.allow_empty) {
              findings.push(finding(rule, el, "EMPTY_VALUE", `${fieldLabel(rule.field)} is empty`, fieldLabel(rule.field), v.value, rule.pattern, "Fill in the value."));
            }
            continue;
          }
          if (!re.test(asString(v.value))) {
            findings.push(
              finding(rule, el, "PATTERN_MISMATCH", `${fieldLabel(rule.field)} '${asString(v.value)}' does not match the required format`, fieldLabel(rule.field), v.value, rule.pattern,
                "Correct the value to match the required format."),
            );
          }
        }
        break;
      }

      case "allowed_values": {
        for (const el of scope) {
          const v = readField(el, rule.field);
          if (!v.exists || isEmpty(v.value)) {
            if (!rule.allow_empty) {
              findings.push(finding(rule, el, "EMPTY_VALUE", `${fieldLabel(rule.field)} is empty`, fieldLabel(rule.field), v.value, rule.values, "Fill in one of the allowed values."));
            }
            continue;
          }
          const ok = rule.values.some((allowed) => evaluateCondition("equals", v, allowed, true));
          if (!ok) {
            findings.push(
              finding(rule, el, "VALUE_NOT_ALLOWED", `${fieldLabel(rule.field)} '${asString(v.value)}' is not an allowed value`, fieldLabel(rule.field), v.value, rule.values,
                "Use one of the allowed values."),
            );
          }
        }
        break;
      }

      case "consistency": {
        const groups = new Map<string, SnapshotElement[]>();
        for (const el of scope) {
          const k = readField(el, rule.key_field);
          if (rule.ignore_empty_keys && (!k.exists || isEmpty(k.value))) {
            continue;
          }
          const key = normalizeKey(k.value);
          groups.set(key, [...(groups.get(key) ?? []), el]);
        }
        for (const group of groups.values()) {
          const values = new Map<string, number>();
          for (const el of group) {
            const key = normalizeKey(readField(el, rule.dependent_field).value, true);
            values.set(key, (values.get(key) ?? 0) + 1);
          }
          if (values.size < 2) {
            continue;
          }
          const [majority] = [...values.entries()].sort((a, b) => b[1] - a[1])[0]!;
          for (const el of group) {
            const dep = readField(el, rule.dependent_field).value;
            if (normalizeKey(dep, true) === majority) {
              continue;
            }
            findings.push(
              finding(rule, el, "INCONSISTENT_VALUE",
                `Objects with ${fieldLabel(rule.key_field)} '${asString(readField(el, rule.key_field).value)}' have different ${fieldLabel(rule.dependent_field)} values`,
                fieldLabel(rule.dependent_field), dep, majority === "" ? null : majority, "Align the value with the other objects of the group (the most common value is shown as expected)."),
            );
          }
        }
        break;
      }

      case "material":
        for (const el of scope) {
          const m = el.material;
          if (!m) {
            continue;
          }
          const supported = rule.require === "single" ? m.supports_material : rule.require === "layered" ? m.supports_layered_material : m.supports_material || m.supports_layered_material;
          if (!supported) {
            continue;
          }
          const ok = rule.require === "single" ? m.has_material : rule.require === "layered" ? m.has_layered_material : m.has_material || m.has_layered_material;
          if (!ok) {
            findings.push(
              finding(rule, el, "MISSING_MATERIAL", `No ${rule.require === "any" ? "" : rule.require + " "}material assigned`, "material",
                null, rule.require === "layered" ? "layered material" : "material", "Assign a material (or layered material) to the object or its style in Renga."),
            );
          }
        }
        break;

      case "condition":
        for (const el of scope) {
          const applies = rule.when.every((c) => evaluateCondition(c.op, readField(el, { field: c.field, key: c.key }), c.value));
          if (!applies) {
            continue;
          }
          for (const c of rule.require) {
            const v = readField(el, { field: c.field, key: c.key });
            if (!evaluateCondition(c.op, v, c.value)) {
              const label = fieldLabel({ field: c.field, key: c.key });
              findings.push(
                finding(rule, el, "CONDITION_FAILED", rule.message ?? `${label} must satisfy ${c.op}${c.value === undefined ? "" : " " + JSON.stringify(c.value)}`, label,
                  v.exists ? v.value : null, { op: c.op, value: c.value ?? null }, "Correct the value so that the rule is satisfied."),
              );
            }
          }
        }
        break;
    }
  }

  const bySeverity: Record<string, number> = {};
  const byRule: Record<string, number> = {};
  for (const f of findings) {
    bySeverity[f.severity] = (bySeverity[f.severity] ?? 0) + 1;
    byRule[f.rule_id] = (byRule[f.rule_id] ?? 0) + 1;
  }
  const order = { error: 0, warning: 1, info: 2 } as const;
  findings.sort((a, b) => order[a.severity] - order[b.severity] || a.rule_id.localeCompare(b.rule_id) || a.element_id - b.element_id);
  return { findings, summary: { elements_checked: elements.length, findings_total: findings.length, by_severity: bySeverity, by_rule: byRule } };
}
