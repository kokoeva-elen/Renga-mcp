import assert from "node:assert/strict";
import { after, describe, it } from "node:test";
import type { BridgeClient } from "../src/bridge/BridgeClient.js";
import { ToolError } from "../src/errors/codes.js";
import { fakeProcessClient, sleep } from "./helpers.js";

const clients: BridgeClient[] = [];
function client(env: Record<string, string> = {}, options = {}): BridgeClient {
  const c = fakeProcessClient(env, options);
  clients.push(c);
  return c;
}

async function rejectsWith(promise: Promise<unknown>, code: string): Promise<ToolError> {
  try {
    await promise;
  } catch (e) {
    assert.ok(e instanceof ToolError, "expected ToolError, got " + String(e));
    assert.equal(e.code, code, e.message);
    return e;
  }
  assert.fail("expected rejection with " + code);
}

after(async () => {
  await Promise.all(clients.map((c) => c.stop()));
});

describe("BridgeClient", () => {
  it("starts lazily, waits for ready and correlates responses", async () => {
    const c = client();
    assert.equal(c.state, "stopped");
    const [a, b] = await Promise.all([c.request<{ params: unknown }>("echo", { n: 1 }), c.request<{ params: unknown }>("echo", { n: 2 })]);
    assert.deepEqual(a.params, { n: 1 });
    assert.deepEqual(b.params, { n: 2 });
    assert.equal(c.state, "ready");
    assert.equal(c.status().bridge_version, "fake");
  });

  it("passes the timeout to the bridge", async () => {
    const c = client();
    const r = await c.request<{ timeout_ms: number }>("echo", {}, { timeoutMs: 1234 });
    assert.equal(r.timeout_ms, 1234);
  });

  it("maps bridge errors to ToolError with code and details", async () => {
    const c = client();
    const e = await rejectsWith(c.request("fail", { code: "NO_PROJECT", message: "no project" }), "NO_PROJECT");
    assert.deepEqual(e.details, { x: 1 });
  });

  it("reassembles responses split across chunks (UTF-8 safe)", async () => {
    const c = client();
    const r = await c.request<{ text: string }>("split");
    assert.equal(r.text, "Стена");
  });

  it("ignores garbage and wrong-version lines", async () => {
    const c = client();
    const r = await c.request<{ after_garbage: boolean }>("garbage");
    assert.equal(r.after_garbage, true);
  });

  it("forwards the bridge's own TIMEOUT error", async () => {
    const c = client();
    await rejectsWith(c.request("bridge.timeout", {}, { timeoutMs: 200 }), "TIMEOUT");
    // the bridge is still healthy afterwards
    assert.deepEqual((await c.request<{ params: unknown }>("echo", { ok: 1 })).params, { ok: 1 });
  });

  it("hard-times-out a hung bridge and restarts it on the next request", async () => {
    const c = client();
    await c.request("echo");
    const pid = c.status().bridge_pid;
    await rejectsWith(c.request("hang", {}, { timeoutMs: 200 }), "TIMEOUT");
    const r = await c.request<{ params: unknown }>("echo", { again: true });
    assert.deepEqual(r.params, { again: true });
    assert.notEqual(c.status().bridge_pid, pid);
  });

  it("rejects pending requests when the bridge crashes and recovers", async () => {
    const c = client();
    await c.request("echo");
    const slow = c.request("slow", { ms: 1000 });
    await rejectsWith(Promise.all([slow, c.request("crash")]), "BRIDGE_UNAVAILABLE");
    await sleep(50);
    const r = await c.request<{ params: unknown }>("echo", { recovered: true });
    assert.deepEqual(r.params, { recovered: true });
    assert.ok(Number(c.status().restarts) >= 1);
  });

  it("drops oversized lines without crashing", async () => {
    const c = client();
    await rejectsWith(c.request("huge", { size: 200_000 }, { timeoutMs: 300 }), "TIMEOUT");
  });

  it("fails fast when the bridge never becomes ready", async () => {
    const c = client({ FAKE_BRIDGE_MODE: "no-ready" }, { startupTimeoutMs: 300 });
    await rejectsWith(c.request("echo"), "BRIDGE_UNAVAILABLE");
    assert.equal(c.state, "failed");
  });

  it("reports a bridge that exits during startup", async () => {
    const c = client({ FAKE_BRIDGE_MODE: "exit-immediately" });
    const e = await rejectsWith(c.request("echo"), "BRIDGE_UNAVAILABLE");
    assert.match(e.message, /exited during startup/);
  });

  it("reports a missing executable", async () => {
    const { BridgeClient } = await import("../src/bridge/BridgeClient.js");
    const { createSpawner } = await import("../src/bridge/BridgeClient.js");
    const { quietLogger } = await import("./helpers.js");
    const c = new BridgeClient({
      spawn: createSpawner("/nonexistent/RengaMcp.Bridge.exe", [], {}),
      logger: quietLogger(),
      startupTimeoutMs: 2000,
      defaultTimeoutMs: 1000,
      writeTimeoutMs: 1000,
      maxInFlight: 2,
      maxMessageBytes: 1024,
    });
    await rejectsWith(c.request("echo"), "BRIDGE_UNAVAILABLE");
  });

  it("limits requests in flight", async () => {
    const c = client({}, { maxInFlight: 2 });
    await c.request("echo");
    const a = c.request("slow", { ms: 300 });
    const b = c.request("slow", { ms: 300 });
    await rejectsWith(c.request("echo"), "BRIDGE_BUSY");
    await Promise.all([a, b]);
  });

  it("serializes write requests", async () => {
    const c = client();
    const results = await Promise.all([1, 2, 3].map(() => c.request<{ overlap: boolean }>("write.slow", { ms: 60 }, { write: true })));
    assert.ok(results.every((r) => r.overlap === false));
  });

  it("refuses requests larger than the limit before sending", async () => {
    const c = client({}, { maxRequestBytes: 200 });
    await rejectsWith(c.request("echo", { text: "x".repeat(500) }), "LIMIT_EXCEEDED");
  });

  it("stops gracefully by closing stdin", async () => {
    const c = client();
    await c.request("echo");
    await c.stop();
    assert.equal(c.state, "stopped");
  });
});
