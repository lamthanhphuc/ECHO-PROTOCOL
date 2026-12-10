import { fillVietnamTime } from "./support/vietnam-time";
import { expect, test } from "@playwright/test";

test.use({ timezoneId: "America/Los_Angeles" });

const fixture = "http://127.0.0.1:3422/__reconciliation";
const order = "16000000-0000-0000-0000-000000000001";
const credit = "16000000-0000-0000-0000-000000000002";
const purchaseReceipt = "16000000-0000-0000-0000-000000000003";
const item = "13100000-0000-0000-0000-000000000098";

test.beforeEach(async ({ context }) => {
  const payload = Buffer.from(JSON.stringify({ sub: "reconciliation-fixture", role: "ADMIN", unique_name: "Admin",
    exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: "http://127.0.0.1:3421" }]);
});

test("finance cards distinguish paid cash from actual Credits and link to reconciled orders", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: true } });
  await page.goto("/admin/finance");
  await expect(page.getByRole("heading", { name: "Nạp và chi tiêu" })).toBeVisible();
  await expect(page.getByText("Tiền nạp đã xác nhận").locator("..")).toContainText(/50[. ]000/);
  await expect(page.getByText("Credits đã cộng từ nạp").locator("..")).toContainText("500");
  await expect(page.getByText("Credits đã chi mua vật phẩm").locator("..")).toContainText("50");
  await expect(page.getByRole("img", { name: "Field Scanner" })).toBeVisible();
  await page.getByRole("link", { name: "Xem thanh toán", exact: true }).click();
  await expect(page).toHaveURL(/dateBy=paid/);
  await expect(page.getByRole("columnheader", { name: /Số tiền/ })).toBeVisible();
  await expect(page.getByText("Đã cộng 100 Credits")).toBeVisible();
});

test("historical payment labels use stored Credits when the current catalog changes", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: true, changedPack: true } });
  try {
    await page.goto("/admin/payments");
    await page.getByRole("button", { name: "Lọc Gói nạp hoặc vật phẩm" }).click();
    await expect(page.getByRole("option", { name: "Gói 400 Credits" })).toHaveCount(1);
    await page.keyboard.press("Escape");
    await expect(page.getByText("Đã cộng 100 Credits")).toBeVisible();
    await page.getByRole("link", { name: "Gói 100 Credits" }).click();
    await expect(page.getByRole("heading", { name: "Chi tiết đơn thanh toán" })).toBeVisible();
    await expect(page.getByText("Gói 100 Credits", { exact: true })).toBeVisible();
  } finally {
    await request.post(fixture, { data: { fulfilled: true } });
  }
});

test("transaction navigation, filters and receipt links preserve context", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: true } });
  await page.goto("/admin/payments");
  const nav = page.getByRole("navigation", { name: "Đối soát giao dịch" });
  await expect(nav.getByRole("link", { name: "Thanh toán" })).toHaveAttribute("aria-current", "page");

  const desktopNav = page.getByRole("navigation", { name: "Điều hướng quản trị", exact: true });
  if (await desktopNav.isVisible()) {
    await expect(desktopNav.getByRole("link", { name: "Giao dịch", exact: true })).toHaveAttribute("aria-current", "page");
    await expect(desktopNav.getByRole("link", { name: "Thanh toán", exact: true })).toHaveCount(0);
  }

  const status = page.getByRole("button", { name: "Lọc Trạng thái" });
  await status.focus();
  await page.keyboard.press("Enter");
  const statusDialog = page.getByRole("dialog", { name: "Lọc Trạng thái" });
  await expect(statusDialog.getByRole("combobox")).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(statusDialog).toBeHidden();
  await expect(status).toBeFocused();
  await status.click();
  await statusDialog.getByRole("combobox").selectOption("FULFILLED");
  await statusDialog.getByRole("button", { name: "Áp dụng bộ lọc" }).click();

  await page.getByRole("button", { name: "Lọc Ngày tạo" }).click();
  const date = page.getByRole("dialog", { name: "Lọc Ngày tạo" });
  await fillVietnamTime(date, "Từ ngày", "2026-12-08T16:00");
  await fillVietnamTime(date, "Đến ngày", "2026-12-08T17:00");
  await date.getByRole("button", { name: "Áp dụng bộ lọc" }).click();

  const filters = page.getByRole("form", { name: "Bộ lọc nâng cao" });
  await expect(filters.getByLabel("Đơn vị thanh toán")).toBeHidden();
  await page.getByText("Tra cứu theo mã", { exact: true }).click();
  await filters.getByLabel("Đơn vị thanh toán").fill("PAYOS");
  await filters.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect(page.getByText("Đang dùng 4 điều kiện")).toBeVisible();
  await expect.poll(async () => (await (await request.get(fixture)).json()).data.searches["/api/admin/payments"])
    .toMatchObject({ status: "FULFILLED", fromUtc: "2026-12-08T09:00:00.000Z", toUtc: "2026-12-08T10:00:59.999999Z", provider: "PAYOS" });
  await page.getByRole("link", { name: "Trang sau" }).click();
  await expect(page).toHaveURL(/page=2$/);
  const pageNumber = page.getByRole("spinbutton", { name: "Chọn trang từ 1 đến 2" });
  await expect(pageNumber).toHaveValue("2");
  const pageNumberTextWidth = await pageNumber.evaluate(input => {
    const style = getComputedStyle(input);
    return input.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
  });
  expect(pageNumberTextWidth).toBeGreaterThanOrEqual(32);
  const listUrl = page.url();
  const table = page.getByRole("table");
  await expect(table.getByRole("columnheader", { name: /Số tiền/ })).toBeVisible();
  expect(await table.evaluate(el => el.parentElement!.scrollWidth <= el.parentElement!.clientWidth)).toBeTruthy();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);

  await table.getByRole("link", { name: "Gói 100 Credits" }).click();
  await expect(page.getByRole("heading", { name: "Chi tiết đơn thanh toán" })).toBeVisible();
  const detailUrl = page.url();
  const summary = page.locator('dl[aria-label="Tóm tắt thanh toán"]');
  await expect(summary).toContainText("Số tiền đã trả");
  await expect(summary).toContainText(/15[. ]000/);
  await expect(summary).toContainText("100 Credits");
  await expect(summary).toContainText("Đã hoàn tất");
  await expect(page.getByText("Đã cộng Credits", { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Xem giao dịch cộng Credits" }).click();
  await expect(page).toHaveURL(new RegExp("/wallet-transactions/" + credit));
  await expect(page.getByText("+100 Credits", { exact: true })).toBeVisible();
  await expect(page.getByText(credit, { exact: true })).toBeHidden();
  await page.getByText("Thông tin kỹ thuật", { exact: true }).click();
  await expect(page.getByText(credit, { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "← Chi tiết đơn thanh toán" }).click();
  await expect(page).toHaveURL(detailUrl);
  await page.getByRole("link", { name: "← Danh sách thanh toán" }).click();
  await expect(page).toHaveURL(listUrl);
  await expect(filters.getByLabel("Đơn vị thanh toán")).toHaveValue("PAYOS");
  await page.reload();
  await expect(filters.getByLabel("Đơn vị thanh toán")).toHaveValue("PAYOS");

  await nav.getByRole("link", { name: "Cộng và trừ Credits" }).click();
  await page.getByRole("button", { name: "Lọc Giao dịch", exact: true }).click();
  const transaction = page.getByRole("dialog", { name: "Lọc Giao dịch", exact: true });
  await transaction.getByRole("combobox", { name: "Loại giao dịch" }).selectOption("PAYMENT_FULFILLMENT");
  await transaction.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect(page).toHaveURL(/type=PAYMENT_FULFILLMENT/);
  await table.getByRole("link", { name: "Nạp Credits · Gói 100 Credits" }).click();
  await page.getByRole("link", { name: "← Cộng và trừ Credits" }).click();
  await expect(page).toHaveURL(/type=PAYMENT_FULFILLMENT/);

  await nav.getByRole("link", { name: "Mua vật phẩm" }).click();
  await page.getByText("Tra cứu theo mã", { exact: true }).click();
  await filters.getByLabel("Mã vật phẩm").fill(item);
  await filters.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect(page).toHaveURL(new RegExp("shopItemId=" + item));
  await expect(table.getByRole("columnheader", { name: /Trạng thái/ })).toHaveCount(0);
  await table.getByRole("link", { name: "Limited Coat" }).click();
  await expect(page).toHaveURL(new RegExp("/wallet-transactions/" + purchaseReceipt));
  await expect(nav.getByRole("link", { name: "Mua vật phẩm" })).toHaveAttribute("aria-current", "page");
  await expect(page.getByRole("heading", { name: "Chi tiết lượt mua" })).toBeVisible();
  await expect(page.getByText("-50 Credits", { exact: true })).toBeVisible();
  await page.goBack();
  await expect(filters.getByLabel("Mã vật phẩm")).toHaveValue(item);
  await page.goForward();
  await expect(nav.getByRole("link", { name: "Mua vật phẩm" })).toHaveAttribute("aria-current", "page");
  await page.getByRole("link", { name: "← Mua vật phẩm" }).click();
  await page.getByRole("link", { name: "Xóa bộ lọc" }).click();
  await expect(page).toHaveURL(/\/admin\/purchases$/);
  await expect(filters.getByLabel("Mã vật phẩm")).toBeHidden();
});

test("Vietnam time and server ranges remain consistent across the three lists", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: true, includeZero: true } });
  await page.goto("/admin/payments?fromUtc=2026-12-08T09%3A00%3A00Z&toUtc=2026-12-08T10%3A00%3A00Z&page=2");
  await expect(page.getByRole("table")).toContainText("08/12/2026 17:00");
  await page.getByRole("button", { name: "Lọc Ngày tạo" }).click();
  const date = page.getByRole("dialog", { name: "Lọc Ngày tạo" });
  await expect(date.getByLabel("Từ ngày · Ngày", { exact: true })).toHaveValue("08/12/2026");
  await expect(date.getByLabel("Đến ngày · Ngày", { exact: true })).toHaveValue("08/12/2026");
  await expect(date.getByLabel("Từ ngày · Giờ")).toHaveValue("16");
  await expect(date.getByLabel("Đến ngày · Giờ")).toHaveValue("17");
  await date.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect.poll(async () => (await (await request.get(fixture)).json()).data.searches["/api/admin/payments"])
    .toMatchObject({ fromUtc: "2026-12-08T09:00:00Z", toUtc: "2026-12-08T10:00:00Z" });
  await page.getByRole("button", { name: "Lọc Người dùng" }).click();
  const user = page.getByRole("dialog", { name: "Lọc Người dùng" });
  await user.getByLabel("Tên tài khoản hoặc tên hiển thị").fill("host");
  await user.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await page.getByRole("button", { name: "Lọc Số tiền" }).click();
  const money = page.getByRole("dialog", { name: "Lọc Số tiền" });
  await money.getByLabel("Từ", { exact: true }).fill("15000");
  await money.getByLabel("Đến", { exact: true }).fill("15000");
  await money.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect.poll(async () => (await (await request.get(fixture)).json()).data.searches["/api/admin/payments"])
    .toMatchObject({ username: "host", minAmount: "15000", maxAmount: "15000", page: "1" });

  await page.goto("/admin/wallet-transactions");
  let table = page.getByRole("table");
  const zero = table.getByRole("cell", { name: "0 Credits", exact: true });
  await expect(zero).toBeVisible();
  await expect(zero).not.toHaveClass(/text-emerald|text-rose/);
  await page.getByRole("button", { name: "Lọc Thay đổi Credits" }).click();
  const sign = page.getByRole("dialog", { name: "Lọc Thay đổi Credits" });
  await sign.getByLabel("Cộng hoặc trừ").selectOption("unchanged");
  await sign.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect(table.getByRole("cell", { name: "+100 Credits", exact: true })).toHaveCount(0);
  await expect(zero).toBeVisible();

  await page.goto("/admin/purchases");
  table = page.getByRole("table");
  await page.getByRole("button", { name: "Lọc Vật phẩm" }).click();
  const product = page.getByRole("dialog", { name: "Lọc Vật phẩm" });
  await product.getByLabel("Tên vật phẩm").fill("Coat");
  await product.getByLabel("Danh mục").selectOption("CHARACTER_OUTFIT");
  await product.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await page.getByRole("button", { name: "Lọc Credits đã trả" }).click();
  const price = page.getByRole("dialog", { name: "Lọc Credits đã trả" });
  await price.getByLabel("Từ", { exact: true }).fill("51");
  await price.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect(table.getByText("Không có lượt mua phù hợp")).toBeVisible();
  await page.getByRole("button", { name: "Lọc Credits đã trả" }).click();
  await price.getByRole("link", { name: "Bỏ lọc credits đã trả" }).click();
  await expect(table.getByRole("link", { name: "Limited Coat" })).toBeVisible();
  await expect(page).toHaveURL(/category=CHARACTER_OUTFIT/);
});

test("transaction calendar and manual dates share Vietnam formatting and validation", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: true } });
  await page.goto("/admin/payments");
  await page.getByRole("button", { name: "Lọc Ngày tạo" }).click();
  const popup = page.getByRole("dialog", { name: "Lọc Ngày tạo" });
  const from = popup.getByLabel("Từ ngày · Ngày", { exact: true });
  await expect(from).toHaveAttribute("placeholder", "DD/MM/YYYY");
  const openCalendar = popup.getByRole("button", { name: "Mở lịch · Từ ngày · Ngày" });
  await openCalendar.focus();
  await page.keyboard.press("Enter");
  const calendar = popup.getByRole("dialog", { name: "Chọn ngày · Từ ngày · Ngày" });
  await expect(calendar).toBeVisible();
  const box = (await calendar.boundingBox())!;
  const viewport = page.viewportSize()!;
  expect(box.x).toBeGreaterThanOrEqual(0);
  expect(box.y).toBeGreaterThanOrEqual(0);
  expect(box.x + box.width).toBeLessThanOrEqual(viewport.width);
  expect(box.y + box.height).toBeLessThanOrEqual(viewport.height);
  await page.keyboard.press("Escape");
  await expect(calendar).toBeHidden();
  await expect(popup).toBeVisible();
  await from.click();
  await page.keyboard.type("07/12/2026");
  await expect(from).toBeFocused();
  await expect(from).toHaveValue("07/12/2026");
  await expect(calendar).toBeHidden();
  await openCalendar.click();
  await calendar.getByLabel("Năm").selectOption("2026");
  const month = calendar.getByLabel("Tháng", { exact: true });
  await month.selectOption("12");
  await expect(month.locator("option:checked")).toHaveText("12");
  await calendar.getByRole("button", { name: "08/12/2026" }).click();
  await expect(from).toHaveValue("08/12/2026");
  await expect(openCalendar).toBeFocused();
  await openCalendar.click();
  await expect(calendar.getByRole("button", { name: "08/12/2026" })).toBeFocused();
  await page.keyboard.press("ArrowRight");
  await expect(calendar.getByRole("button", { name: "09/12/2026" })).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(from).toHaveValue("09/12/2026");
  await from.fill("31/02/2026");
  await popup.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect(page).toHaveURL(/fromDate=31%2F02%2F2026/i);
  await page.getByRole("button", { name: "Lọc Ngày tạo" }).click();
  const invalid = page.getByRole("dialog", { name: "Lọc Ngày tạo" }).getByLabel("Từ ngày · Ngày", { exact: true });
  await expect(invalid).toHaveValue("31/02/2026");
  await expect(invalid).toHaveAttribute("aria-invalid", "true");
  await expect(invalid).toHaveAccessibleDescription("Chọn ngày giờ hợp lệ theo giờ Việt Nam.");
});

test("payment lookup accepts order and provider transaction IDs and retains both on return", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: true } });
  await page.goto("/admin/payments");
  const filters = page.getByRole("form", { name: "Bộ lọc nâng cao" });
  await page.getByText("Tra cứu theo mã", { exact: true }).click();
  const orderInput = filters.getByLabel("Mã đơn thanh toán", { exact: true });
  const transactionInput = filters.getByLabel("Mã giao dịch tại cổng thanh toán", { exact: true });
  const apply = filters.getByRole("button", { name: "Áp dụng bộ lọc" });
  await orderInput.fill("wrong");
  await apply.click();
  await expect(page.getByRole("alert").filter({ hasText: "Mã đơn thanh toán chưa đúng định dạng." })).toBeVisible();
  await expect(orderInput).toBeVisible();
  await orderInput.fill(order);
  await transactionInput.fill("not-this-payment");
  await apply.click();
  await expect(page.getByText("Không có đơn thanh toán phù hợp")).toBeVisible();
  await transactionInput.fill("provider-event-fixture");
  await apply.click();
  await page.getByRole("link", { name: "Gói 100 Credits" }).click();
  await page.getByRole("link", { name: "← Danh sách thanh toán" }).click();
  await expect(orderInput).toHaveValue(order);
  await expect(transactionInput).toHaveValue("provider-event-fixture");
});

test("payment recovery requires verified evidence, confirms the retry and can recover after an error", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: false, verified: false } });
  await page.goto("/admin/payments/" + order);
  await expect(page.getByText("Đang chờ cộng Credits")).toBeVisible();
  const summary = page.locator('dl[aria-label="Tóm tắt thanh toán"]');
  await expect(summary).toContainText("Chưa cộng");
  await expect(summary).not.toContainText("100 Credits");
  const button = page.getByRole("button", { name: "Yêu cầu cấp lại" });
  await expect(button).toHaveCount(0);
  await expect(page.getByText("Chưa có xác nhận khớp với đơn này", { exact: false })).toBeVisible();

  await request.post(fixture, { data: { fulfilled: false } });
  await page.reload();
  await expect(page.getByRole("listitem").filter({ has: page.getByRole("heading", { name: "Thanh toán", exact: true }) }).getByText("Đã thanh toán")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Cộng Credits vào ví" })).toBeVisible();
  const history = page.getByText("Lịch sử từ cổng thanh toán · 1", { exact: true });
  const eventCode = page.locator("details").filter({ has: history }).getByText("provider-event-fixture", { exact: true });
  await expect(eventCode).toBeHidden();
  await history.click();
  await page.getByText("Mã giao dịch và thời gian xử lý", { exact: true }).click();
  await expect(eventCode).toBeVisible();
  await history.click();

  await button.click();
  await page.getByRole("dialog", { name: "Yêu cầu cấp lại", exact: true }).getByRole("button", { name: "Hủy", exact: true }).click();
  expect((await (await request.get(fixture)).json()).data.retries).toBe(0);
  await button.click();
  await page.getByRole("dialog", { name: "Yêu cầu cấp lại", exact: true }).getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByText("Chưa xác nhận được việc cấp lại", { exact: false })).toBeVisible();
  await expect(button).toBeEnabled();
  await button.click();
  await page.getByRole("dialog", { name: "Yêu cầu cấp lại", exact: true }).getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByText("Đã cộng Credits", { exact: true })).toBeVisible();
  await expect(button).toHaveCount(0);
  expect((await (await request.get(fixture)).json()).data.retries).toBe(2);
  await request.post(fixture, { data: { fulfilled: true } });
});
