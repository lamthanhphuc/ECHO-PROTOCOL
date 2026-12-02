import { defineConfig } from "@playwright/test";

const baseURL = "http://127.0.0.1:3421";

export const agreementBackend = {
  command: "node tests/browser/support/agreement-backend.mjs",
  url: "http://127.0.0.1:3422/api/agreements/documents",
};

export const standaloneWeb = {
  // Match the Docker runner layout so the standalone server can serve the built assets.
  command: [
    `node -e "const { cpSync } = require('node:fs'); cpSync('public', '.next/standalone/public', { recursive: true }); cpSync('.next/static', '.next/standalone/.next/static', { recursive: true });"`,
    "node .next/standalone/server.js",
  ].join(" && "),
  url: baseURL,
  env: {
    HOSTNAME: "127.0.0.1",
    PORT: "3421",
    BACKEND_API_URL: "http://127.0.0.1:3422",
    WEB_PUBLIC_ORIGIN: baseURL,
  },
};

export default defineConfig({
  testDir: "./tests/browser",
  use: { baseURL },
  webServer: [agreementBackend, standaloneWeb],
});
