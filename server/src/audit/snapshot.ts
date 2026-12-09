import type { BridgeLike } from "../tools/framework.js";
import type { SnapshotRequest } from "./engine.js";
import type { SnapshotElement } from "./types.js";

export interface SnapshotFilter {
  types?: string[] | undefined;
  level_ids?: number[] | undefined;
  ids?: number[] | undefined;
  name_contains?: string | undefined;
}

export interface LoadedSnapshot {
  elements: SnapshotElement[];
  total_matched: number;
  truncated: boolean;
  pages: number;
  units: unknown;
}

interface SnapshotPage {
  total_matched: number;
  has_more: boolean;
  elements: SnapshotElement[];
  units?: unknown;
}

/** Loads model.snapshot page by page, up to maxElements. */
export async function loadSnapshot(
  bridge: BridgeLike,
  request: Partial<SnapshotRequest> & { all_properties?: boolean },
  filter: SnapshotFilter,
  maxElements: number,
  pageSize = 1000,
): Promise<LoadedSnapshot> {
  const elements: SnapshotElement[] = [];
  let offset = 0;
  let total = 0;
  let pages = 0;
  let units: unknown = null;
  const types = filter.types ?? request.types ?? undefined;
  for (;;) {
    const limit = Math.min(pageSize, maxElements - elements.length);
    if (limit <= 0) {
      break;
    }
    const page = await bridge.request<SnapshotPage>("model.snapshot", {
      ...(types && types.length > 0 ? { types } : {}),
      ...(filter.level_ids ? { level_ids: filter.level_ids } : {}),
      ...(filter.ids ? { ids: filter.ids } : {}),
      ...(filter.name_contains ? { name_contains: filter.name_contains } : {}),
      properties: request.properties ?? [],
      parameters: request.parameters ?? [],
      quantities: request.quantities ?? [],
      include_materials: request.include_materials ?? false,
      include_mark: request.include_mark ?? true,
      all_properties: request.all_properties ?? false,
      offset,
      limit,
    });
    pages++;
    total = page.total_matched;
    units = page.units ?? units;
    elements.push(...page.elements);
    offset += page.elements.length;
    if (!page.has_more || page.elements.length === 0) {
      break;
    }
  }
  return { elements, total_matched: total, truncated: elements.length < total, pages, units };
}
