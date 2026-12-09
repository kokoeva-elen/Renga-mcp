import { appendFile, mkdir, stat, rename } from "node:fs/promises";
import { dirname } from "node:path";
import type { Logger } from "./logger.js";

export interface JournalEntry {
  tool: string;
  request_id?: string | undefined;
  arguments: unknown;
  status: string;
  result: unknown;
}

/**
 * Append-only JSON-lines journal of applied model changes (before/after values from the
 * bridge). Failures to write the journal never fail the tool; they are logged instead.
 */
export class ChangeJournal {
  constructor(
    private readonly path: string | null,
    private readonly log: Logger,
    private readonly maxBytes = 20 * 1024 * 1024,
  ) {}

  get location(): string | null {
    return this.path;
  }

  async append(entry: JournalEntry): Promise<boolean> {
    if (!this.path) {
      return false;
    }
    try {
      await mkdir(dirname(this.path), { recursive: true });
      await this.rotateIfNeeded(this.path);
      const line = JSON.stringify({ ts: new Date().toISOString(), ...entry }) + "\n";
      await appendFile(this.path, line, { encoding: "utf8" });
      return true;
    } catch (e) {
      this.log.warn("Could not write the change journal", { path: this.path, error: (e as Error).message });
      return false;
    }
  }

  private async rotateIfNeeded(path: string): Promise<void> {
    try {
      const s = await stat(path);
      if (s.size > this.maxBytes) {
        await rename(path, path + "." + Date.now() + ".bak");
      }
    } catch {
      // file does not exist yet
    }
  }
}
