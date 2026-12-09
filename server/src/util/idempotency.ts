/**
 * Remembers request_id keys of applied write operations for this server session, so that a
 * retried tool call (e.g. after a client-side timeout) is not applied twice.
 */
export class IdempotencyCache {
  private readonly entries = new Map<string, { at: number; summary: unknown }>();

  constructor(
    private readonly maxEntries = 500,
    private readonly ttlMs = 6 * 60 * 60 * 1000,
  ) {}

  key(tool: string, requestId: string): string {
    return tool + "\u0000" + requestId;
  }

  get(tool: string, requestId: string): unknown | undefined {
    const k = this.key(tool, requestId);
    const e = this.entries.get(k);
    if (!e) {
      return undefined;
    }
    if (Date.now() - e.at > this.ttlMs) {
      this.entries.delete(k);
      return undefined;
    }
    return e.summary;
  }

  /** Marks a key as in progress / done. Returns false when it already exists. */
  claim(tool: string, requestId: string, summary: unknown = { status: "in_progress" }): boolean {
    if (this.get(tool, requestId) !== undefined) {
      return false;
    }
    this.entries.set(this.key(tool, requestId), { at: Date.now(), summary });
    while (this.entries.size > this.maxEntries) {
      const oldest = this.entries.keys().next().value;
      if (oldest === undefined) {
        break;
      }
      this.entries.delete(oldest);
    }
    return true;
  }

  update(tool: string, requestId: string, summary: unknown): void {
    this.entries.set(this.key(tool, requestId), { at: Date.now(), summary });
  }

  release(tool: string, requestId: string): void {
    this.entries.delete(this.key(tool, requestId));
  }
}
