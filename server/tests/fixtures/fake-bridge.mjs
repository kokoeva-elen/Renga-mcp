// Scriptable stand-in for the bridge process, used by BridgeClient tests.
// Speaks the bridge protocol v1 over stdin/stdout. Behaviour is selected per request method.
import { createInterface } from "node:readline";

const mode = process.env.FAKE_BRIDGE_MODE ?? "normal";
const log = (m) => process.stderr.write(`fake-bridge: ${m}\n`);
const send = (obj) => process.stdout.write(JSON.stringify(obj) + "\n");

if (mode === "exit-immediately") {
  process.exit(7);
}
if (mode !== "no-ready") {
  const delay = Number(process.env.FAKE_BRIDGE_READY_DELAY_MS ?? 0);
  setTimeout(() => send({ v: 1, event: "ready", bridge_version: "fake", pid: process.pid }), delay);
}
log("started");

let writesInProgress = 0;
const rl = createInterface({ input: process.stdin });
rl.on("line", (line) => {
  let req;
  try {
    req = JSON.parse(line);
  } catch {
    send({ v: 1, id: null, ok: false, error: { code: "BRIDGE_PROTOCOL_ERROR", message: "bad json" } });
    return;
  }
  const p = req.params ?? {};
  switch (req.method) {
    case "echo":
      send({ v: 1, id: req.id, ok: true, result: { params: p, timeout_ms: req.timeout_ms } });
      break;
    case "slow":
      setTimeout(() => send({ v: 1, id: req.id, ok: true, result: { slept: p.ms } }), p.ms ?? 100);
      break;
    case "write.slow": {
      writesInProgress++;
      const overlap = writesInProgress > 1;
      setTimeout(() => {
        writesInProgress--;
        send({ v: 1, id: req.id, ok: true, result: { overlap } });
      }, p.ms ?? 50);
      break;
    }
    case "bridge.timeout":
      // The real bridge answers TIMEOUT itself shortly after the deadline.
      setTimeout(() => send({ v: 1, id: req.id, ok: false, error: { code: "TIMEOUT", message: "bridge timeout" } }), (req.timeout_ms ?? 100) + 50);
      break;
    case "hang":
      break; // never answers
    case "crash":
      process.exit(3);
      break;
    case "garbage":
      process.stdout.write("this is not json\n");
      process.stdout.write(JSON.stringify({ v: 9, id: req.id, ok: true }) + "\n");
      send({ v: 1, id: req.id, ok: true, result: { after_garbage: true } });
      break;
    case "huge":
      process.stdout.write(JSON.stringify({ v: 1, id: req.id, ok: true, result: { data: "x".repeat(p.size ?? 200000) } }) + "\n");
      break;
    case "split":
      // One response delivered in several chunks.
      {
        const text = JSON.stringify({ v: 1, id: req.id, ok: true, result: { split: true, text: "Стена" } }) + "\n";
        const buf = Buffer.from(text, "utf8");
        const third = Math.floor(buf.length / 3);
        process.stdout.write(buf.subarray(0, third));
        setTimeout(() => process.stdout.write(buf.subarray(third, third * 2)), 20);
        setTimeout(() => process.stdout.write(buf.subarray(third * 2)), 40);
      }
      break;
    case "fail":
      send({ v: 1, id: req.id, ok: false, error: { code: p.code ?? "NOT_FOUND", message: p.message ?? "failed", details: { x: 1 } } });
      break;
    default:
      send({ v: 1, id: req.id, ok: false, error: { code: "UNKNOWN_METHOD", message: "unknown " + req.method } });
  }
});
rl.on("close", () => {
  log("stdin closed");
  process.exit(0);
});
