import { expect, test } from "@playwright/test";
import policies from "../../src/content/policies.json";

test.describe.configure({ mode: "serial" });
const fixture = "http://127.0.0.1:3422/__fixture";
const token = (expired = false, sub = "fixture") => ["fixture", Buffer.from(JSON.stringify({ sub, unique_name: "Player", role: "PLAYER", exp: Math.floor(Date.now() / 1000) + (expired ? -300 : 3600) })).toString("base64url"), "fixture"].join(".");

for (const acceptance of [null, "old", policies.bundleVersion]) {
  test(`portal acceptance: ${acceptance ?? "missing"}`, async ({ page, context, request }) => {
    await request.post(fixture, { data: { acceptance } });
    await context.addCookies([{ name: "echo_session", value: token(), url: "http://127.0.0.1:3421" }]);
    await page.goto("/dashboard");
    if (acceptance === policies.bundleVersion) {
      await expect(page).toHaveURL(/\/dashboard$/);
      await page.goto("/agreements");
      await expect(page).toHaveURL(/\/dashboard$/);
    } else {
      await expect(page).toHaveURL(/\/agreements$/);
      await expect(page.getByRole("checkbox")).toHaveCount(6);
      for (const checkbox of await page.getByRole("checkbox").all()) await checkbox.check();
      await page.getByRole("button", { name: "Xác nhận và tiếp tục" }).click();
      await expect(page).toHaveURL(/\/dashboard$/);
      await page.reload();
      await expect(page).toHaveURL(/\/dashboard$/);
    }
  });
}

test("policy changes during review reload current documents without redirect loop", async ({ page, context, request }) => {
  await request.post(fixture, { data: {} });
  await context.addCookies([{ name: "echo_session", value: token(), url: "http://127.0.0.1:3421" }]);
  await page.goto("/agreements");
  const submit = page.getByRole("button", { name: "Xác nhận và tiếp tục" });
  await expect(submit).toBeEnabled();
  await expect(page.getByText(policies.documents[0].titleVi, { exact: true })).toBeVisible();
  expect((await request.post(fixture, { data: { version: "renewed-version" } })).ok()).toBe(true);
  for (const checkbox of await page.getByRole("checkbox").all()) await checkbox.check();
  await submit.click();
  await expect(page.getByText("Renewed agreement fixture", { exact: true })).toBeVisible();
  await expect(page.getByRole("checkbox").first()).not.toBeChecked();
  await expect(submit).toBeEnabled();
  for (const checkbox of await page.getByRole("checkbox").all()) await checkbox.check();
  await submit.click();
  await expect(page).toHaveURL(/\/dashboard$/);
  const { data } = await (await request.get(fixture)).json();
  expect(data.submissions).toEqual([
    { bundleVersion: policies.bundleVersion, status: 409 },
    { bundleVersion: "renewed-version", status: 200 },
  ]);
});

test("anonymous and expired sessions cannot enter consent or protected portal", async ({ page, context }) => {
  expect((await context.request.get("/api/bff/agreements")).status()).toBe(401);
  await page.goto("/agreements"); await expect(page).toHaveURL(/\/login$/);
  await context.addCookies([{ name: "echo_session", value: token(true), url: "http://127.0.0.1:3421" }]);
  await page.goto("/dashboard"); await expect(page).toHaveURL(/\/login\?expired=1/);
  expect((await context.request.get("/api/bff/agreements")).status()).toBe(401);
});

test("player portal refreshes wallet and top-ups and protects another player's order", async ({ page, context, request }) => {
  const base = "http://127.0.0.1:3421";
  const orderPath = "/api/bff/payments/orders/fixture-owner-payment";
  const signIn = (value: string) => context.addCookies([{ name: "echo_session", value, url: base }]);
  expect((await request.post(fixture, { data: { acceptance: policies.bundleVersion } })).ok()).toBe(true);
  await signIn(token());
  await page.goto("/profile");
  await expect(page.getByRole("heading", { name: "Portal fixture owner" })).toBeVisible();
  await page.goto("/wallet/history/purchases");
  await expect(page.getByText("Fixture owner purchase", { exact: true })).toBeVisible();
  await page.goto("/wallet/history");
  const topUp = page.getByRole("row").filter({ hasText: "fixture-owner-payment" });
  await expect(topUp.getByText("Chờ thanh toán")).toBeVisible();
  await page.goto("/dashboard");
  await expect(page.getByText("100 xu", { exact: true })).toBeVisible();

  expect((await request.post(fixture, { data: { acceptance: policies.bundleVersion, fulfilled: true } })).ok()).toBe(true);
  await page.evaluate(() => localStorage.setItem("walletBalance", "999999"));
  await page.reload();
  await expect(page.getByText("180 xu", { exact: true })).toBeVisible();
  await page.goto("/wallet/history");
  await expect(topUp.getByText("Đã hoàn tất")).toBeVisible();
  expect((await (await context.request.get(orderPath)).json()).data.status).toBe("FULFILLED");

  await signIn(token(false, "fixture-peer"));
  await page.reload();
  await expect(topUp).toHaveCount(0);
  const denied = await context.request.get(orderPath);
  expect(denied.status()).toBe(403);
  expect(await denied.text()).not.toContain("Fixture wallet top-up");
});
