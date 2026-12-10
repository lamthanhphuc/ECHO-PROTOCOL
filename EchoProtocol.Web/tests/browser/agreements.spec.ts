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


test("mobile consent links unchecked items to their errors and keeps selections after a save failure", async ({ page, context, request }) => {
  await request.post(fixture, { data: {} });
  await context.addCookies([{ name: "echo_session", value: token(), url: "http://127.0.0.1:3421" }]);
  await page.goto("/agreements");
  const submit = page.getByRole("button", { name: "Xác nhận và tiếp tục" });
  await expect(submit).toBeEnabled();
  const document = page.locator("details").first();
  await document.locator("summary").press("Enter");
  await expect(document.locator("p")).toBeVisible();
  await expect(document.locator("p")).not.toBeEmpty();
  const ageGroup = page.getByRole("group", { name: "Độ tuổi và cảnh báo" });
  const legalGroup = page.getByRole("group", { name: "Điều khoản và chính sách" });
  const age = ageGroup.getByRole("checkbox", { name: "Tôi đã đủ 18 tuổi." });
  const terms = legalGroup.getByRole("checkbox", { name: "Tôi đồng ý Điều khoản sử dụng." });
  await age.check();
  await terms.check();
  await submit.press("Enter");
  await expect(age).toBeChecked();
  await expect(terms).toBeChecked();
  const warning = ageGroup.getByRole("checkbox", { name: /Tôi đã xem cảnh báo/ });
  await expect(warning).toBeFocused();
  await expect(warning).toHaveAccessibleDescription("Xác nhận bạn đã đọc cảnh báo nội dung.");
  await expect(legalGroup.getByRole("checkbox", { name: "Tôi đồng ý Chính sách giao dịch." }))
    .toHaveAccessibleDescription("Xác nhận đồng ý Chính sách giao dịch.");
  expect((await (await request.get(fixture)).json()).data.submissions).toEqual([]);

  for (const checkbox of await page.getByRole("checkbox").all()) await checkbox.check();
  await page.route("**/api/bff/agreements", route => route.fulfill({ status: 503, json: { success: false } }));
  await submit.press("Enter");
  await expect(page.getByText("Chưa thể lưu xác nhận. Vui lòng thử lại.")).toBeVisible();
  for (const checkbox of await page.getByRole("checkbox").all()) await expect(checkbox).toBeChecked();
  await page.unroute("**/api/bff/agreements");
  await submit.press("Enter");
  await expect(page).toHaveURL(/\/dashboard$/);
});
