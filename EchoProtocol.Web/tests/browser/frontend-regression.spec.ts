import { expect, test, type BrowserContext, type Page } from "@playwright/test";

const fixture = "http://127.0.0.1:3422";

async function signIn(context: BrowserContext, sub: string, role: "ADMIN" | "PLAYER") {
  const payload = Buffer.from(JSON.stringify({ sub, role, unique_name: role,
    exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: "http://127.0.0.1:3421" }]);
}

async function openPage(page: Page, path: string, heading: string) {
  await page.goto(path);
  await expect(page.getByRole("heading", { name: heading, exact: true, level: 1 }), path).toBeVisible();
  const width = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(width, path).toBeLessThanOrEqual(1);
}

test("admin reporting, configuration and account screens render at the current viewport", async ({ page, context, request }) => {
  await request.post(fixture + "/__configuration", { data: { balanceDefaults: true } });
  await signIn(context, "commerce-admin-fixture", "ADMIN");
  for (const [path, heading] of [
    ["/admin/remote-fixed?create=1", "Tạo cấu hình trận"],
    ["/admin/remote-fixed/fixture-expedition", "fixture-expedition"],
    ["/admin/remote-fixed?mapId=Salvage_SciFi&version=fixture-draft", "Cấu hình trận"],
  ]) await openPage(page, path, heading);
  await openPage(page, "/admin/balance-analytics", "Báo cáo trận đấu");
  await expect(page.getByText("Trận có AI đánh giá", { exact: true })).toBeVisible();
  await expect(page.getByRole("row").filter({ hasText: "Giữ nguyên độ khó" })).toBeVisible();
  await expect(page.getByRole("cell", { name: "1 thắng / 1 trận (100%)" })).toBeVisible();
  await expect(page.getByText("Hoàn tác đã xác nhận", { exact: false })).toBeHidden();
  await expect(page.getByText("Chi tiết điều chỉnh", { exact: true })).toBeVisible();
  await page.getByText("Chi tiết điều chỉnh", { exact: true }).click();
  await expect(page.getByText("Chờ thời điểm phù hợp để đổi độ khó · 1 trận")).toBeVisible();
  await openPage(page, "/admin/ai-profile", "Cách tính hồ sơ AI");
  const projection = { scores: [{ dimension: "Survival", matchScore: 75, updatedScore: 63 }],
    countedNoise: 20, objectiveSpeed: null, historyMatches: 5, historyOpportunities: 20,
    historyMaxAgeDays: 30, historyHalfLifeDays: 7, thirtyDayHistoryWeight: .05 };
  await page.route("**/api/bff/admin/ai-profile/preview", route => route.fulfill({ json: {
    success: true, data: { before: projection, after: projection, previewFingerprint: "fixture-preview" },
  } }));
  const publish = page.getByRole("button", { name: "Áp dụng cho hồ sơ mới" });
  await expect(publish).toBeDisabled();
  await page.getByRole("button", { name: "Xem điểm trước và sau" }).click();
  await expect(page.getByRole("heading", { name: "Sau thay đổi" })).toBeVisible();
  await expect(publish).toBeEnabled();
  await page.getByLabel("Điểm hồ sơ trước trận").fill("65");
  await expect(publish).toBeDisabled();

  await request.post(fixture + "/__operations");
  for (const [path, heading] of [
    ["/admin", "Tổng quan vận hành"],
    ["/admin/matches", "Phòng và trận đấu"],
    ["/admin/users", "Người dùng"],
    ["/admin/announcements", "Thông báo trong game"],
    ["/admin/shop-promotions", "Sự kiện và ưu đãi"],
  ]) await openPage(page, path, heading);
});

test("public routes and player portal stay within the viewport", async ({ page, context, request }) => {
  await request.post(fixture + "/__portal", { data: {} });
  for (const [path, heading] of [
    ["/", "ECHO PROTOCOL"], ["/topup", "Các gói nạp Credits"],
    ["/this-route-does-not-exist", "Không tìm thấy trang"],
  ]) await openPage(page, path, heading);

  await signIn(context, "portal-fixture", "PLAYER");
  await page.goto("/admin");
  await expect(page).toHaveURL("/dashboard");
  for (const [path, heading] of [
    ["/dashboard", "Tổng quan"], ["/profile", "Hồ sơ"], ["/wallet", "Ví"],
    ["/wallet/history", "Lịch sử thanh toán"], ["/wallet/history/purchases", "Lịch sử mua vật phẩm"],
    ["/wallet/ledger", "Biến động số dư"], ["/wallet/payment/cancel", "Bạn đã rời trang thanh toán"],
  ]) await openPage(page, path, heading);
  await request.post(fixture + "/__commerce");
  await signIn(context, "commerce-fixture", "PLAYER");
  await openPage(page, "/shop", "Cửa hàng");
  await openPage(page, "/inventory", "Kho đồ");
});

test("admin loading, empty state and retry recover without losing the current filter", async ({ page, context, request }) => {
  const state = (input: Record<string, string | number | boolean>) => request.post(fixture + "/__audit-read", { data: input });
  const path = "/api/admin/users";
  await request.post(fixture + "/__operations");
  await signIn(context, "commerce-admin-fixture", "ADMIN");

  try {
    await state({ path, delay: 1400, empty: true });
    await page.goto("/admin/users?search=absent", { waitUntil: "commit" });
    await expect(page.getByText("Đang tải dữ liệu quản trị…")).toBeVisible();
    await expect(page.getByText("Không tìm thấy người dùng")).toBeVisible();
    await expect(page.getByText("Đang tải dữ liệu quản trị…")).toHaveCount(0);

    await state({ path, status: 503 });
    await page.goto("/admin/users?search=qa");
    await expect(page.getByRole("heading", { name: "Không tải được trang" })).toBeVisible();
    await state({});
    await page.getByRole("button", { name: "Thử lại", exact: true }).click();
    await expect(page.getByRole("link", { name: "Host QA" })).toBeVisible();
    await expect(page).toHaveURL("/admin/users?search=qa");
  } finally {
    await state({});
  }
});


test("public and player pages show a recoverable message during a backend outage", async ({ page, context, request }) => {
  const state = (path?: string) => request.post(fixture + "/__audit-read", { data: { path, status: 503 } });
  const unavailable = page.getByRole("heading", { name: "Không thể tải dữ liệu" });
  try {
    await state("/api/payments/catalog");
    await page.goto("/topup");
    await expect(unavailable).toBeVisible();
    await state();
    await page.getByRole("button", { name: "Thử lại", exact: true }).click();
    await expect(page.getByRole("heading", { name: "Các gói nạp Credits" })).toBeVisible();
    await expect(page).toHaveURL("/topup");

    await request.post(fixture + "/__portal", { data: {} });
    await signIn(context, "portal-fixture", "PLAYER");
    await state("/api/player/me");
    await page.goto("/wallet?product=WALLET_COIN_750");
    await expect(unavailable).toBeVisible();
    await state();
    await page.getByRole("button", { name: "Thử lại", exact: true }).click();
    await expect(page.getByRole("heading", { name: "750 Credits" })).toBeVisible();
    await expect(page).toHaveURL("/wallet?product=WALLET_COIN_750");
  } finally {
    await state();
  }
});
