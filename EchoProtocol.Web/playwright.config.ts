import { defineConfig } from "@playwright/test";

const baseURL = "http://127.0.0.1:3421";

export default defineConfig({
  testDir: "./tests/browser",
  use: { baseURL },
  webServer: {
    // Match the Docker runner layout so the standalone server can serve the built assets.
    command: [
      `node -e "const { cpSync } = require('node:fs'); cpSync('public', '.next/standalone/public', { recursive: true }); cpSync('.next/static', '.next/standalone/.next/static', { recursive: true });"`,
      "node .next/standalone/server.js",
    ].join(" && "),
    url: baseURL,
    env: { HOSTNAME: "127.0.0.1", PORT: "3421" },
  },
});
