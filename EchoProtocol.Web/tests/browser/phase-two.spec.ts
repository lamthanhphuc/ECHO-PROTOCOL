import { test, expect } from "@playwright/test";

test("profile returns JSON on missing or rejected sessions", async ({ page, baseURL }) => {
  const request = page.request;
  const profile = "/api/bff/player/profile";
  const fixture = "http://127.0.0.1:3422/__audit-read";
  const missing = await request.get(profile);
  expect(missing.status()).toBe(401);
  expect((await missing.json()).success).toBe(false);
  const login = await request.post("/api/auth/login", {
    headers: { origin: baseURL! }, data: { username: "portal-player", password: "fixture" },
  });
  expect(login.ok()).toBeTruthy();
  try {
    await request.post(fixture, { data: { path: "/api/player/me", status: 401 } });
    const rejected = await request.get(profile);
    expect(rejected.status()).toBe(401);
    expect((await rejected.json()).success).toBe(false);
    expect((await request.get("/api/bff/admin/chat-words")).status()).toBe(403);
    await page.goto("/profile");
    await expect(page).toHaveURL("/login?expired=1&next=%2Fprofile");
  } finally {
    await request.post(fixture, { data: {} });
  }
});

test("player logout requests revocation and reports a local-only logout when refused", async ({ context, baseURL }) => {
  const request = context.request;
  const fixture = "http://127.0.0.1:3422/__audit-read";
  const headers = { origin: baseURL! };
  try {
    for (const status of [200, 403]) {
      const login = await request.post("/api/auth/login", { headers, data: { username: "portal-player", password: "fixture" } });
      expect(login.ok()).toBeTruthy();
      await request.post(fixture, { data: { path: "/api/auth/logout-current", status } });
      const response = await request.post("/api/auth/logout", { headers, maxRedirects: 0 });
      expect(response.status()).toBe(303);
      expect(response.headers().location).toBe(status === 200 ? "/login" : "/login?logout=local");
      expect((await context.cookies()).some(cookie => cookie.name === "echo_session")).toBe(false);
    }
  } finally {
    await request.post(fixture, { data: {} });
  }
});

test("mutations require the public origin before validation", async ({ request, baseURL }) => {
  for (const path of ["auth/login", "auth/register", "auth/logout", "bff/payments/orders",
    "bff/payments/orders/example/checkout", "bff/agreements", "bff/player/loadout",
    "bff/player/purchase", "bff/player/cosmetics/equip", "bff/admin/chat-words", "bff/player/avatar"]) {
    for (const origin of [undefined, "https://external.invalid"]) {
      const response = await request.fetch("/api/" + path, {
        method: path.endsWith("avatar") ? "PUT" : "POST", headers: origin ? { origin } : {}, data: {}, maxRedirects: 0,
      });
      expect(response.status(), path).toBe(403);
      expect(response.headers()["set-cookie"]).toBeUndefined();
    }
  }
  const valid = await request.post("/api/auth/login", { headers: { origin: baseURL! }, data: {} });
  expect(valid.status()).toBe(400);
});
