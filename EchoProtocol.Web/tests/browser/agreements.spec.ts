import { expect, test } from "@playwright/test";
import policies from "../../src/content/policies.json";

test.describe.configure({ mode: "serial" });
const fixture = "http://127.0.0.1:3422/__fixture";
const token = (expired = false) => ["fixture", Buffer.from(JSON.stringify({ sub: "fixture", unique_name: "Player", role: "PLAYER", exp: Math.floor(Date.now() / 1000) + (expired ? -300 : 3600) })).toString("base64url"), "fixture"].join(".");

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
  await request.post(fixture, { data: { version: "renewed-version" } });
  for (const checkbox of await page.getByRole("checkbox").all()) await checkbox.check();
  const submit = page.getByRole("button", { name: "Xác nhận và tiếp tục" });
  const isSubmission = (response: import("@playwright/test").Response) =>
    new URL(response.url()).pathname === "/api/bff/agreements" && response.request().method() === "POST";
  const [staleAttempt] = await Promise.all([
    page.waitForResponse(isSubmission),
    page.waitForEvent("load"),
    submit.click(),
  ]);
  expect(staleAttempt.status()).toBe(409);
  await expect(page.getByRole("checkbox").first()).not.toBeChecked();
  for (const checkbox of await page.getByRole("checkbox").all()) await checkbox.check();
  const [renewal] = await Promise.all([page.waitForResponse(isSubmission), submit.click()]);
  expect(renewal.request().postDataJSON()).toMatchObject({ bundleVersion: "renewed-version" });
  expect(renewal.status()).toBe(200);
  await expect(page).toHaveURL(/\/dashboard$/);
});

test("anonymous and expired sessions cannot enter consent or protected portal", async ({ page, context }) => {
  expect((await context.request.get("/api/bff/agreements")).status()).toBe(401);
  await page.goto("/agreements"); await expect(page).toHaveURL(/\/login$/);
  await context.addCookies([{ name: "echo_session", value: token(true), url: "http://127.0.0.1:3421" }]);
  await page.goto("/dashboard"); await expect(page).toHaveURL(/\/login\?expired=1/);
  expect((await context.request.get("/api/bff/agreements")).status()).toBe(401);
});
