#!/usr/bin/env node
/**
 * Renga MCP server entry point (stdio transport).
 * stdout is reserved for MCP JSON-RPC; all diagnostics go to stderr.
 */
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { BridgeClient, createSpawner } from "./bridge/BridgeClient.js";
import { loadConfig } from "./config/config.js";
import { Logger, parseLogLevel } from "./logging/logger.js";
import { createServer, SERVER_VERSION } from "./server.js";

async function main(): Promise<void> {
  const bootLog = new Logger(parseLogLevel(process.env.RENGA_MCP_LOG_LEVEL));
  let config;
  try {
    config = loadConfig();
  } catch (e) {
    bootLog.error("Invalid configuration: " + (e as Error).message);
    process.exit(2);
  }
  const log = new Logger(config.logLevel);

  if (!config.bridgeFound) {
    log.warn("Bridge executable not found; Renga tools will report BRIDGE_UNAVAILABLE until it is built (scripts/build.ps1).", {
      command: config.bridgeCommand,
      args: config.bridgeArgs,
    });
  }

  const bridge = new BridgeClient({
    spawn: createSpawner(config.bridgeCommand, config.bridgeArgs, config.bridgeEnv),
    logger: log,
    startupTimeoutMs: config.startupTimeoutMs,
    defaultTimeoutMs: config.timeoutMs,
    writeTimeoutMs: config.writeTimeoutMs,
    maxInFlight: config.maxInFlight,
    maxMessageBytes: config.maxBridgeMessageBytes,
  });

  const { server, tools } = createServer(config, bridge, log);
  const transport = new StdioServerTransport();

  let shuttingDown = false;
  const shutdown = async (reason: string): Promise<void> => {
    if (shuttingDown) {
      return;
    }
    shuttingDown = true;
    log.info("Shutting down", { reason });
    try {
      await server.close();
    } catch (e) {
      log.warn("Error while closing the MCP server", { error: (e as Error).message });
    }
    await bridge.stop();
    process.exit(0);
  };

  process.on("SIGINT", () => void shutdown("SIGINT"));
  process.on("SIGTERM", () => void shutdown("SIGTERM"));
  process.stdin.on("end", () => void shutdown("stdin closed"));
  process.on("uncaughtException", (e) => {
    log.error("Uncaught exception", { error: e.message, stack: e.stack });
    void shutdown("uncaught exception");
  });
  process.on("unhandledRejection", (e) => log.error("Unhandled rejection", { error: String(e) }));

  await server.connect(transport);
  log.info(`Renga MCP server ${SERVER_VERSION} started`, { tools: tools.length, writes_enabled: config.allowWrites });
}

main().catch((e) => {
  process.stderr.write(`Fatal error: ${(e as Error).stack ?? String(e)}\n`);
  process.exit(1);
});
