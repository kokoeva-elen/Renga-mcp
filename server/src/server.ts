import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import type { ServerConfig } from "./config/config.js";
import { ChangeJournal } from "./logging/changeJournal.js";
import type { Logger } from "./logging/logger.js";
import { allTools } from "./tools/index.js";
import { registerTools, type BridgeLike, type ToolContext } from "./tools/framework.js";
import { IdempotencyCache } from "./util/idempotency.js";

export const SERVER_NAME = "renga-mcp-server";
export const SERVER_VERSION = "0.3.0";

const INSTRUCTIONS = `Tools for the Renga BIM system (the model currently open in a running Renga on this Windows computer).
- Start with renga_get_connection_status, then renga_get_model_summary.
- Object ids (element_id) are valid only for the current project session; unique_id survives reopening.
- Users do not see element ids in Renga: describe objects by name, style, mark and level, and ask the user to select an object in Renga (renga_get_active_selection) instead of asking for an id.
- Coordinates: x, y in mm from the project origin; z of an insertion point is relative to the level and excludes the vertical offset (see vertical_extent for bottom and top). Results marked 'unverified' have not yet been confirmed on a live Renga: say so.
- Units: length mm, area m2, volume m3, mass kg, angle degrees. Parameters (IParameter) are raw API values: only Length parameters are documented as mm.
- Properties are assigned to object TYPES in Renga, not to individual objects.
- Styles are Renga's element types. When creating doors, windows, columns, beams or equipment, pick a style from renga_get_object_types (offer the user the list when the choice is not obvious); a door or window without a style is drawn as an empty opening. renga_set_element_style changes the style of existing objects; renga_create_style creates a new one.
- Before changing the model, run the write tool with dry_run=true and show the plan to the user.
- After a change, read the 'undo' section of the result: tell the user whether Ctrl+Z in Renga can revert it (recorded_in_renga_undo).
- Large results: use filters and offset/limit.`;

export function createServer(config: ServerConfig, bridge: BridgeLike, log: Logger): { server: McpServer; tools: string[]; context: ToolContext } {
  const server = new McpServer({ name: SERVER_NAME, version: SERVER_VERSION }, { instructions: INSTRUCTIONS });
  const context: ToolContext = {
    bridge,
    config,
    log: log.child("tools"),
    journal: new ChangeJournal(config.journalPath, log.child("journal")),
    idempotency: new IdempotencyCache(),
  };
  const tools = registerTools(server, allTools, context);
  return { server, tools, context };
}
