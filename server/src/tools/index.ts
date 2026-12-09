import { auditTools } from "./audit.js";
import { exportTools } from "./export.js";
import type { ToolDefinition } from "./framework.js";
import { readTools } from "./read.js";
import { writeTools } from "./write.js";

/** All tools exposed by the server (write tools are registered only when writes are enabled). */
export const allTools: ToolDefinition[] = [...readTools, ...writeTools, ...exportTools, ...auditTools];
