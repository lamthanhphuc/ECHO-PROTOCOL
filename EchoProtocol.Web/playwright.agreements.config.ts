import { defineConfig } from "@playwright/test";
import base, { agreementBackend, standaloneWeb } from "./playwright.config";

export default defineConfig({
  ...base,
  testMatch: "agreements.spec.ts",
  workers: 1,
  webServer: [
    agreementBackend,
    { ...standaloneWeb, command: `npm run build && ${standaloneWeb.command}` },
  ],
});
