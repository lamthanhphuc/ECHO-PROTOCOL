import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { expect, test, type BrowserContext } from "@playwright/test";

const origin = "http://127.0.0.1:3421";
const fixture = "http://127.0.0.1:3422";
const order = "14000000-0000-0000-0000-000000000005";

async function signIn(context: BrowserContext, role: "PLAYER" | "ADMIN") {
  const payload = Buffer.from(JSON.stringify({ sub: role === "ADMIN" ? "commerce-admin-fixture" : "commerce-fixture",
    unique_name: role, role, exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: origin }]);
}

test("review eight portal states against a separate screenshot directory", async ({ page, context, request }) => {
  const output = process.env.ECHO_CAPTURE_DIR;
  const reference = process.env.ECHO_REFERENCE_DIR;
  test.skip(!output, "Set ECHO_CAPTURE_DIR for visual review");
  if (!output) return;
  mkdirSync(output, { recursive: true });
  await page.clock.setFixedTime(new Date("2026-12-12T12:00:00Z"));
  const capture = async (name: string) => {
    await page.waitForLoadState("networkidle");
    await page.evaluate(async () => {
      await document.fonts.ready;
      await Promise.all(Array.from(document.images, image => {
        image.loading = "eager";
        return image.decode();
      }));
      await new Promise<void>(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve())));
    });
    const file = name + ".png";
    const bytes = await page.screenshot({ animations: "disabled", caret: "hide" });
    // Exclusive creation protects previous runs, including the reference set.
    writeFileSync(join(output, file), bytes, { flag: "wx" });
    if (reference) expect.soft(bytes.equals(readFileSync(join(reference, file))), file).toBe(true);
  };

  await signIn(context, "ADMIN");
  await page.setViewportSize({ width: 1366, height: 768 });
  await request.post(fixture + "/__commerce");
  await request.post(fixture + "/__operations", { data: { inProgress: true, paymentsUnavailable: true } });
  await page.goto("/admin");
  await expect(page.getByRole("link", { name: /Trận đang diễn ra/ })).toContainText("1");
  await capture("partial");
  await request.post(fixture + "/__operations", { data: { inProgress: true, expiredMatch: true } });
  await page.goto("/admin/matches/14000000-0000-0000-0000-000000000002");
  await expect(page.getByText("Không còn hoạt động", { exact: true })).toBeVisible();
  await capture("stale");
  await page.goto("/admin/economy");
  await expect(page.getByText("Cấu hình mặc định", { exact: true })).toBeVisible();
  await capture("editor");

  await page.setViewportSize({ width: 390, height: 844 });
  await request.post(fixture + "/__operations", { data: { username: "W".repeat(100) } });
  await page.goto("/admin/users/14000000-0000-0000-0000-000000000003");
  await page.getByText("W".repeat(100), { exact: true }).first().waitFor();
  await capture("long-name");
  await page.goto("/admin/activity/matches?days=7");
  await page.getByRole("table", { name: "Lượt chơi và kết quả theo bản đồ" }).waitFor();
  await capture("mobile-report");

  await signIn(context, "PLAYER");
  await page.goto("/shop");
  const buy = page.getByRole("button", { name: "Mua", exact: true }).first();
  await buy.waitFor();
  await capture("shop");
  await buy.click();
  await page.getByRole("dialog").waitFor();
  await capture("overlay");
  await page.addInitScript((id) => sessionStorage.setItem("echo.pendingPaymentOrderId", id), order);
  await page.route("**/api/bff/payments/orders/" + order, route => route.fulfill({
    json: { success: true, data: { paymentOrderId: order, status: "PAID", fulfillmentKind: "WALLET_CREDIT" } },
  }));
  await page.goto("/wallet/payment/return?status=FULFILLED");
  await expect(page.getByRole("heading", { name: "Đã nhận tiền · Đang xử lý đơn" })).toBeVisible();
  await capture("payment");
});
