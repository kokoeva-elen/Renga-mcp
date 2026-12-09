// Produces a single-file build of the MCP server (all npm dependencies inlined) for distribution
// without `npm install`: release/server/renga-mcp-server.mjs. Requires Node.js >= 20 at run time.
import { build } from "esbuild";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const serverRoot = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const outDir = join(serverRoot, "..", "release", "server");
const common = {
  bundle: true,
  platform: "node",
  target: "node20",
  format: "esm",
  sourcemap: false,
  legalComments: "eof",
  // Some dependencies are CommonJS and call require(); provide it in the ESM bundle.
  banner: { js: "import { createRequire as __cr } from 'node:module'; const require = __cr(import.meta.url);" },
  logLevel: "info",
};
// Smoke-test client (MCP client + stdio transport) for machines without node_modules.
await build({ ...common, entryPoints: [join(serverRoot, "scripts", "smoke.mjs")], outfile: join(outDir, "renga-mcp-smoke.mjs") });
const outfile = join(outDir, "renga-mcp-server.mjs");
await build({
  entryPoints: [join(serverRoot, "src", "index.ts")],
  outfile,
  ...common,
});
console.log("Bundle written to " + outfile);
