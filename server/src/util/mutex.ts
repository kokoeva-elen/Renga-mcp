/** Minimal async mutex (FIFO). */
export class Mutex {
  private tail: Promise<void> = Promise.resolve();
  private locked = 0;

  get isLocked(): boolean {
    return this.locked > 0;
  }

  async runExclusive<T>(fn: () => Promise<T>): Promise<T> {
    let release!: () => void;
    const next = new Promise<void>((r) => (release = r));
    const previous = this.tail;
    this.tail = previous.then(() => next);
    this.locked++;
    await previous;
    try {
      return await fn();
    } finally {
      this.locked--;
      release();
    }
  }
}
