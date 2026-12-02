import { defineConfig } from "@playwright/test";
import base from "./playwright.config";

export default defineConfig({
  ...base,
  testMatch: "agreements.spec.ts",
  workers: 1,
  webServer: [
    { command: "node tests/browser/support/agreement-backend.mjs", url: "http://127.0.0.1:3422/api/agreements/documents" },
    { ...base.webServer as object,
      command: "npm run build && node -e \"const{cpSync}=require('node:fs');cpSync('public','.next/standalone/public',{recursive:true});cpSync('.next/static','.next/standalone/.next/static',{recursive:true})\" && node .next/standalone/server.js",
      url: "http://127.0.0.1:3421",
      env: { HOSTNAME: "127.0.0.1", PORT: "3421", BACKEND_API_URL: "http://127.0.0.1:3422", WEB_PUBLIC_ORIGIN: "http://127.0.0.1:3421" },
    },
  ],
});
