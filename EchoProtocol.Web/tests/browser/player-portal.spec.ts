import { expect, test, type BrowserContext } from "@playwright/test";

const fixture = "http://127.0.0.1:3422/__portal";
const order = "17000000-0000-0000-0000-000000000001";
const ledger = "17000000-0000-0000-0000-000000000002";

async function signIn(context: BrowserContext) {
  const payload = Buffer.from(JSON.stringify({ sub: "portal-fixture", unique_name: "Portal QA", role: "PLAYER",
    exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: "http://127.0.0.1:3421" }]);
}

test("mobile dashboard links to profile and wallet and uses server progression", async ({ page, context, request }) => {
  await request.post(fixture, { data: {} });
  await signIn(context);
  await page.goto("/dashboard");
  await expect(page.getByText("Còn 120 XP để lên cấp 4")).toBeVisible();
  const performance = page.getByRole("heading", { name: "Thành tích", exact: true }).locator("..");
  await expect(performance.getByRole("term")).toHaveText(["Trận đã chơi", "Trận thắng", "Tỷ lệ thắng"]);
  await expect(performance.getByRole("definition")).toHaveText(["9", "4", "44,4%"]);
  const recent = page.getByRole("heading", { name: "Trận gần nhất", exact: true }).locator("..");
  await expect(recent.getByText("Cơ sở nghiên cứu", { exact: true })).toBeVisible();
  await expect(recent.getByText("Thắng", { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Xem hồ sơ" }).click();
  await expect(page.getByRole("heading", { name: "Người chơi QA" })).toBeVisible();
  await expect(page.getByRole("progressbar", { name: "Tiến độ lên cấp" })).toHaveAttribute("max", "200");
  await expect(page.getByText("Vật phẩm mốc kế tiếp", { exact: false }).filter({ visible: true })).toBeVisible();
  await expect(page.getByText("Vật phẩm mốc cũ · Cấp 2")).toBeHidden();
  await page.getByText("Tất cả mốc quyền mua").click();
  await expect(page.getByText("Vật phẩm mốc cũ · Cấp 2")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Ngoại hình miễn phí theo cấp" })).toBeVisible();

  await page.goBack();
  await page.getByRole("link", { name: "Mở ví" }).click();
  await expect(page.getByRole("heading", { name: "Ví", exact: true })).toBeVisible();
  for (const width of [390, 768, 1280]) {
    await page.setViewportSize({ width, height: 844 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  }

  await request.post(fixture, { data: { mode: "cap" } });
  await page.goto("/profile");
  await expect(page.getByText("Đã đạt cấp tối đa")).toBeVisible();
  await expect(page.getByRole("progressbar")).toHaveCount(0);
  await request.post(fixture, { data: { mode: "missing" } });
  await page.goto("/dashboard");
  await expect(page.getByText("Chưa có dữ liệu tiến độ lên cấp.")).toBeVisible();
});

test("wallet history keeps pagination and ledger filters on mobile and defers support codes to details", async ({ page, context, request }) => {
  await request.post(fixture, { data: {} });
  await signIn(context);
  await page.goto("/wallet");
  const tabs = page.getByRole("navigation", { name: "Mục trong Ví" });
  await expect(tabs.getByRole("link", { name: "Nạp Credits", exact: true })).toHaveAttribute("aria-current", "page");
  await expect(page.getByRole("heading", { name: "500 Credits" })).toBeVisible();
  await expect(page.getByText("PAYOS", { exact: true })).toHaveCount(0);

  await tabs.getByRole("link", { name: "Lịch sử nạp" }).click();
  await page.getByRole("link", { name: "Trang sau" }).click();
  await expect(page).toHaveURL("/wallet/history?page=2");
  await expect(page.getByText("Đang chờ cấp phát")).toBeVisible();
  await expect(page.getByText(order, { exact: true })).toHaveCount(0);
  await page.getByRole("link", { name: "Gói 500 Credits" }).click();
  await expect(page.getByText("Đang chờ cộng Credits vào ví.")).toBeVisible();
  await expect(page.getByText(order, { exact: true })).toBeHidden();
  await page.getByText("Mã đơn để tra cứu").click();
  await expect(page.getByText(order, { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "← Lịch sử thanh toán" }).click();
  await expect(page).toHaveURL("/wallet/history?page=2");

  await tabs.getByRole("link", { name: "Lịch sử mua" }).click();
  await expect(page.getByText("Công cụ đội")).toBeVisible();
  await expect(page.getByText(/Gói 24 giờ · Hết hạn lúc/)).toBeVisible();
  await page.getByRole("link", { name: "Trang sau" }).click();
  await expect(page).toHaveURL("/wallet/history/purchases?page=2");

  await tabs.getByRole("link", { name: "Biến động số dư" }).click();
  await expect(page.getByText("Số dư mở sổ", { exact: true })).toBeVisible();
  await expect(page.getByText("200 Credits", { exact: true }).first()).toBeVisible();
  await page.getByText("Lọc biến động số dư").click();
  await page.getByRole("combobox", { name: "Loại giao dịch" }).selectOption("EVENT_GIFT");
  await page.getByLabel("Từ ngày", { exact: true }).fill("08/12/2026");
  await page.getByLabel("Đến hết ngày", { exact: true }).fill("08/12/2026");
  await page.getByRole("button", { name: "Lọc", exact: true }).click();
  await expect(page).toHaveURL(/type=EVENT_GIFT/);
  await expect.poll(async () => (await (await request.get(fixture)).json()).data)
    .toMatchObject({ type: "EVENT_GIFT", fromUtc: "2026-12-07T17:00:00.000Z", toUtc: "2026-12-08T17:00:00.000Z" });
  await page.getByRole("link", { name: "Quà cuối tuần" }).click();
  await expect(page).toHaveURL(new RegExp("/wallet/ledger/" + ledger));
  await expect(page.getByText("200 → 275 Credits")).toBeVisible();
  await page.getByRole("link", { name: "← Biến động số dư" }).click();
  await expect(page.getByRole("combobox", { name: "Loại giao dịch" })).toHaveValue("EVENT_GIFT");
  await expect(page.getByLabel("Từ ngày", { exact: true })).toHaveValue("08/12/2026");
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);
});

test("public top-up keeps the selected pack through sign-in and old history links still work", async ({ page, context, request }) => {
  await request.post(fixture, { data: {} });
  await page.goto("/topup");
  await page.getByRole("article").filter({ has: page.getByRole("heading", { name: "750 Credits" }) })
    .getByRole("link", { name: "Chọn gói" }).click();
  await expect(page).toHaveURL("/login?next=%2Fwallet%3Fproduct%3DWALLET_COIN_750");
  await page.getByLabel("Tên đăng nhập").fill("portal-player");
  await page.getByLabel("Mật khẩu", { exact: true }).fill("fixture-only");
  await page.getByRole("button", { name: "Đăng nhập", exact: true }).click();
  await expect(page).toHaveURL("/wallet?product=WALLET_COIN_750");
  await expect(page.getByRole("heading", { name: "750 Credits" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "500 Credits" })).toHaveCount(0);
  await page.getByRole("link", { name: "Xem tất cả gói" }).click();
  await expect(page.getByRole("heading", { name: "500 Credits" })).toBeVisible();

  await context.clearCookies();
  await page.goto("/wallet/history/purchases?page=2");
  await expect(page).toHaveURL("/login?next=%2Fwallet%2Fhistory%2Fpurchases%3Fpage%3D2");
});
