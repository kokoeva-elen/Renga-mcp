import assert from "node:assert/strict";
import { mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { describe, it } from "node:test";
import { defaultBridgeCandidates, defaultJournalPath, detectServerRoot, loadConfig, resolveBridgeCommand } from "../src/config/config.js";
import { LineSplitter, parseBridgeLine } from "../src/bridge/protocol.js";
import { Logger, parseLogLevel } from "../src/logging/logger.js";
import { Mutex } from "../src/util/mutex.js";
import { IdempotencyCache } from "../src/util/idempotency.js";
import { MemorySink, sleep } from "./helpers.js";

describe("bridge protocol parsing", () => {
  it("classifies responses, events and invalid lines", () => {
    assert.equal(parseBridgeLine('{"v":1,"event":"ready"}').kind, "event");
    const ok = parseBridgeLine('{"v":1,"id":"1","ok":true,"result":{}}');
    assert.equal(ok.kind, "response");
    assert.equal(parseBridgeLine("not json").kind, "invalid");
    assert.equal(parseBridgeLine("[1]").kind, "invalid");
    assert.equal(parseBridgeLine('{"v":2,"id":"1","ok":true}').kind, "invalid");
    assert.equal(parseBridgeLine('{"v":1,"id":"1"}').kind, "invalid");
    assert.equal(parseBridgeLine('{"v":1,"id":5,"ok":true}').kind, "invalid");
    assert.equal(parseBridgeLine('{"v":1,"id":"1","ok":false}').kind, "invalid");
    assert.equal(parseBridgeLine('{"v":1,"id":"1","ok":false,"error":{"code":"X","message":"m"}}').kind, "response");
  });

  it("splits lines across chunks, handles CRLF and multi-byte characters", () => {
    const lines: string[] = [];
    const s = new LineSplitter(1000, (l) => lines.push(l), () => assert.fail("no overflow expected"));
    const text = Buffer.from("первая\r\nвторая\n\nтре", "utf8");
    s.push(text.subarray(0, 5));
    s.push(text.subarray(5));
    s.push(Buffer.from("тья\n", "utf8"));
    assert.deepEqual(lines, ["первая", "вторая", "третья"]);
  });

  it("drops oversized lines and continues", () => {
    const lines: string[] = [];
    const overflows: number[] = [];
    const s = new LineSplitter(10, (l) => lines.push(l), (n) => overflows.push(n));
    s.push(Buffer.from("x".repeat(25) + "\nok\n"));
    assert.deepEqual(lines, ["ok"]);
    assert.equal(overflows.length, 1);
    assert.equal(overflows[0], 25);
  });
});

describe("configuration", () => {
  it("has safe defaults: read-only, no export dir", () => {
    const c = loadConfig({}, "/opt/renga-mcp/server");
    assert.equal(c.allowWrites, false);
    assert.equal(c.exportDir, null);
    assert.equal(c.timeoutMs, 60_000);
    assert.equal(c.bridgeEnv.RENGA_MCP_DEFAULT_TIMEOUT_MS, "60000");
  });

  it("parses booleans, integers and validates ranges", () => {
    const c = loadConfig({ RENGA_MCP_ALLOW_WRITES: "1", RENGA_MCP_TIMEOUT_MS: "5000", RENGA_MCP_LOG_LEVEL: "debug", RENGA_MCP_RENGA_PID: "42" }, "/x/server");
    assert.equal(c.allowWrites, true);
    assert.equal(c.timeoutMs, 5000);
    assert.equal(c.logLevel, "debug");
    assert.equal(c.bridgeEnv.RENGA_MCP_RENGA_PID, "42");
    assert.throws(() => loadConfig({ RENGA_MCP_TIMEOUT_MS: "5" }, "/x/server"), /RENGA_MCP_TIMEOUT_MS/);
    assert.throws(() => loadConfig({ RENGA_MCP_ALLOW_WRITES: "maybe" }, "/x/server"), /RENGA_MCP_ALLOW_WRITES/);
    assert.throws(() => loadConfig({ RENGA_MCP_EXPORT_DIR: "relative/dir" }, "/x/server"), /absolute/);
  });

  it("uses dotnet for a DLL bridge and finds an explicit path", () => {
    assert.deepEqual(resolveBridgeCommand("C:/b/RengaMcp.Bridge.dll"), { command: "dotnet", args: ["C:/b/RengaMcp.Bridge.dll"] });
    assert.deepEqual(resolveBridgeCommand("C:/b/RengaMcp.Bridge.exe"), { command: "C:/b/RengaMcp.Bridge.exe", args: [] });
    const dir = mkdtempSync(join(tmpdir(), "renga-mcp-"));
    const exe = join(dir, "RengaMcp.Bridge.exe");
    writeFileSync(exe, "");
    const c = loadConfig({ RENGA_MCP_BRIDGE_PATH: exe }, "/x/server");
    assert.equal(c.bridgeFound, true);
    assert.equal(c.bridgeCommand, exe);
  });

  it("finds the server root for compiled and bundled layouts and prefers local builds", () => {
    assert.equal(detectServerRoot("file:///repo/server/dist/config/config.js"), join("/repo", "server"));
    assert.equal(detectServerRoot("file:///repo/release/server/renga-mcp-server.mjs"), join("/repo", "server"));
    const candidates = defaultBridgeCandidates("/repo/server");
    assert.equal(candidates[0], join("/repo", "bridge", "bin", "RengaMcp.Bridge.exe"));
    assert.equal(candidates[candidates.length - 1], join("/repo", "release", "bridge", "RengaMcp.Bridge.dll"));
  });

  it("puts the journal under LOCALAPPDATA on Windows and can disable it", () => {
    assert.equal(defaultJournalPath({ LOCALAPPDATA: "C:\\Users\\u\\AppData\\Local" }, "win32"), join("C:\\Users\\u\\AppData\\Local", "RengaMcp", "changes.jsonl"));
    assert.equal(loadConfig({ RENGA_MCP_JOURNAL: "off" }, "/x/server").journalPath, null);
  });
});

describe("logging", () => {
  it("writes single lines to the given sink and respects the level", () => {
    const sink = new MemorySink();
    const log = new Logger("info", sink, "t");
    log.debug("hidden");
    log.info("hello\nworld", { a: 1 });
    log.raw("from bridge\r\n");
    assert.equal(sink.lines.length, 2);
    assert.match(sink.lines[0]!, /\[t\] INFO hello world \{"a":1\}/);
    assert.equal(sink.lines[1], "from bridge ");
    assert.equal(parseLogLevel("WARNING"), "warn");
    assert.equal(parseLogLevel(undefined), "info");
  });

  it("defaults to stderr, never stdout", () => {
    const log = new Logger();
    // @ts-expect-error private field inspected on purpose
    assert.equal(log.sink, process.stderr);
  });
});

describe("utilities", () => {
  it("mutex runs critical sections one at a time in order", async () => {
    const m = new Mutex();
    const order: number[] = [];
    let active = 0;
    await Promise.all(
      [1, 2, 3].map((n) =>
        m.runExclusive(async () => {
          active++;
          assert.equal(active, 1);
          await sleep(10);
          order.push(n);
          active--;
        }),
      ),
    );
    assert.deepEqual(order, [1, 2, 3]);
    assert.equal(m.isLocked, false);
  });

  it("mutex releases after errors", async () => {
    const m = new Mutex();
    await assert.rejects(m.runExclusive(async () => Promise.reject(new Error("x"))));
    assert.equal(await m.runExclusive(async () => 5), 5);
  });

  it("idempotency cache claims keys once and expires", async () => {
    const c = new IdempotencyCache(2, 30);
    assert.equal(c.claim("t", "key-0001"), true);
    assert.equal(c.claim("t", "key-0001"), false);
    assert.equal(c.claim("other", "key-0001"), true);
    c.claim("t", "key-0002");
    assert.equal(c.get("t", "key-0001"), undefined, "evicted beyond capacity");
    await sleep(40);
    assert.equal(c.get("t", "key-0002"), undefined, "expired");
  });
});
