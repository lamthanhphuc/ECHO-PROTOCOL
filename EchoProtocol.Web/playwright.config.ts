import { defineConfig } from "@playwright/test";

const baseURL = "http://127.0.0.1:3421";

export default defineConfig({
  testDir: "./tests/browser",
  use: { baseURL },
  webServer: {
    command: "node .next/standalone/server.js",
    url: baseURL,
    env: { HOSTNAME: "127.0.0.1", PORT: "3421" },
  },
});
