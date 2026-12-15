import { paymentProductOptions } from "../../src/lib/utils/transaction-query";
import { fillVietnamTime } from "./support/vietnam-time";
import { expect, test } from "@playwright/test";

test.use({ timezoneId: "America/Los_Angeles" });

const fixture = "http://127.0.0.1:3422/__reconciliation";
const order = "16000000-0000-0000-0000-000000000001";
const credit = "16000000-0000-0000-0000-000000000002";
const purchaseReceipt = "16000000-0000-0000-0000-000000000003";
const itemPayment = "16000000-0000-0000-0000-000000000006";
const player = "14000000-0000-0000-0000-000000000003";
const item = "13100000-0000-0000-0000-000000000098";

test.beforeEach(async ({ context }) => {
  const payload = Buffer.from(JSON.stringify({ sub: "reconciliation-fixture", role: "ADMIN", unique_name: "Admin",
    exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: "http://127.0.0.1:3421" }]);
});

test("finance cards distinguish paid cash from actual Credits and link to reconciled orders", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: true } });
  await page.goto("/admin?lang=en");
  await expect(page.getByRole("heading", { name: "Nạp tiền và mua vật phẩm" })).toBeVisible();
  await expect(page.getByRole("link", { name: "English" })).toHaveCount(0);
  await page.goto("/admin/finance");
  await expect(page.getByRole("heading", { name: "Nạp và chi" })).toBeVisible();
  await expect(page.getByText("Tiền nạp đã xác nhận", { exact: true }).locator("..")).toContainText(/50[. ]000/);
  await expect(page.getByText("Credits đã cộng từ nạp").locator("..")).toContainText("500");
  await expect(page.getByText("Credits đã chi mua vật phẩm").locator("..")).toContainText("100");
  await expect(page.getByRole("link", { name: "Field Scanner" })).toBeVisible();
  await expect(page.getByText("Trong đó, thuê dụng cụ", { exact: true }).locator("..")).toContainText("50 Credits");
  const items = page.getByRole("group", { name: "Credits thực trả theo vật phẩm" });
  await expect(items.locator("li").filter({ hasText: "Noise Maker" }).locator("strong")).toHaveText("0");
  await items.getByRole("button", { name: "Bảng số liệu" }).click();
  const itemSpending = page.getByRole("table", { name: "Credits thực trả theo vật phẩm" });
  await expect(itemSpending.getByRole("row", { name: /Field Scanner/ }).getByRole("cell", { name: "50", exact: true })).toBeVisible();
  await expect(itemSpending.getByRole("row", { name: /Noise Maker/ }).getByRole("cell", { name: "0", exact: true })).toBeVisible();
  await expect(page.getByText("Thay đổi trong kỳ").locator("..")).toContainText("525 Credits");
  await expect(page.getByText("Số tiền nạp trung bình").locator("..")).toContainText(/25[. ]000/);
  const creditTime = page.getByText("Thời gian cộng Credits trung bình").locator("..");
  await expect(creditTime).toContainText("1 phút 25 giây");
  await expect(creditTime).toContainText("2 đơn có biên nhận");
  const paymentSuccess = page.getByText("Tỷ lệ thanh toán thành công", { exact: true }).locator("..");
  await expect(paymentSuccess).toContainText("66,7%");
  await expect(paymentSuccess).toContainText("2 / 3 đơn đã có kết quả");
  const topUpActivity = page.getByRole("heading", { name: "Gói nạp và người nạp" }).locator("..");
  await expect(topUpActivity.getByText("Các gói đồng hạng")).toBeVisible();
  await expect(topUpActivity.getByText("Gói 750 Credits")).toBeVisible();
  await expect(topUpActivity.getByText("Gói 500 Credits")).toBeVisible();
  await expect(topUpActivity.getByText("1 đơn đã xác nhận", { exact: true })).toHaveCount(2);
  await expect(topUpActivity.getByText("Người nạp lần đầu", { exact: true }).locator("..").locator("dd")).toHaveText("1");
  await expect(topUpActivity.getByText("Người nạp lại", { exact: true }).locator("..").locator("dd")).toHaveText("1");
  const perPayer = topUpActivity.getByText("Mức nạp bình quân mỗi người đã nạp").locator("..");
  await expect(perPayer).toContainText(/25[. ]000/);
  await expect(perPayer).toContainText("2 người đã nạp");
  const firstTopUp = topUpActivity.getByText("Thời gian trung bình từ đăng ký đến lần nạp đầu").locator("..");
  await expect(firstTopUp).toContainText("1 ngày 2 giờ");
  await expect(firstTopUp).toContainText("1 người nạp lần đầu trong kỳ");
  const repeatTime = topUpActivity.getByText("Thời gian trung bình giữa hai lần nạp").locator("..");
  await expect(repeatTime).toContainText("30 phút");
  await expect(repeatTime).toContainText("1 cặp lần nạp liên tiếp có lần sau trong kỳ");
  await topUpActivity.getByText("Tiền nạp theo người", { exact: true }).click();
  const payerChart = topUpActivity.getByRole("group", { name: "Tiền nạp theo người · VND" });
  await expect(payerChart.locator("strong")).toHaveText(/30[. ]000/);
  await payerChart.getByRole("combobox").selectOption({ index: 1 });
  await expect(payerChart.locator("strong")).toHaveText(/85[. ]000/);
  await payerChart.getByRole("button", { name: "Bảng số liệu" }).click();
  const payerTable = topUpActivity.getByRole("table", { name: "Tiền nạp theo người" });
  const payer = payerTable.getByRole("row", { name: /Player QA/ });
  await expect(payer.getByRole("cell")).toHaveText([/30[. ]000/, /85[. ]000/]);
  await payer.getByRole("link", { name: "Player QA" }).click();
  await expect(page).toHaveURL(new RegExp("userId=" + player));
  await expect(payerChart).toBeVisible();
  if (await payerChart.getByRole("figure").isVisible()) await payerChart.getByRole("button", { name: "Bảng số liệu" }).click();
  await expect(payerTable.getByRole("row", { name: /Player QA/ })).toBeVisible();
  await page.getByRole("link", { name: "Xem tất cả người chơi" }).click();
  await expect(page).not.toHaveURL(/userId=/);
  await expect(page.getByRole("figure", { name: "Tiền nạp theo ngày · VND" })).toBeVisible();
  await expect(page.getByRole("figure", { name: "Credits vào và ra theo ngày" })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);
  if (process.env.ECHO_FINANCE_SCREENSHOTS)
    await page.screenshot({ path: process.env.ECHO_FINANCE_SCREENSHOTS + "/finance-" + test.info().project.name + ".png", fullPage: true });
  await expect(page.getByRole("link", { name: "English" })).toHaveCount(0);
  await page.goto("/admin/finance?lang=en");
  await expect(page.getByRole("heading", { name: "Nạp và chi" })).toBeVisible();
  const period = page.getByRole("combobox", { name: "Khoảng thời gian" });
  await period.selectOption("1");
  await expect(page).toHaveURL(/finance\?days=1$/);
  await expect(page.getByText("Số tiền nạp trung bình", { exact: true })).toHaveCount(1);
  await expect(page.getByText("Số tiền nạp trung bình", { exact: true }).locator("..")).toContainText("—");
  await expect(perPayer).toContainText("—");
  await expect(firstTopUp).toContainText("Chưa có lượt nạp đầu đủ dữ liệu để tính.");
  await expect(repeatTime).toContainText("Chưa có hai lần nạp liên tiếp để tính.");
  await expect(creditTime).toContainText("Chưa có đơn đủ dữ liệu để tính.");
  await expect(paymentSuccess).toContainText("Chưa có đơn đủ dữ liệu để tính tỷ lệ.");
  await expect(topUpActivity.getByText("Gói được nạp nhiều nhất").locator("..").locator("dd")).toHaveText("—");
  for (const name of ["Người nạp lần đầu", "Người nạp lại"])
    await expect(topUpActivity.getByText(name, { exact: true }).locator("..").locator("dd")).toHaveText("0");
  await expect(page.getByText("Credits trung bình mỗi lượt mua").locator("..")).toContainText("—");
  await expect(page.getByText("Chưa có lượt mua trong khoảng đã chọn.")).toBeVisible();
  await expect(page.getByText("Vật phẩm bán chạy nhất", { exact: true })).toHaveCount(0);
  await period.selectOption("30");
  await expect(page.getByText("Gói 500 Credits")).toBeVisible();
  await expect(page.getByText("Số tiền nạp trung bình", { exact: true })).toHaveCount(1);
  await page.getByRole("link", { name: "Chi tiết nạp tiền", exact: true }).click();
  await expect(page).toHaveURL(/dateBy=paid/);
  await expect(page.getByRole("columnheader", { name: /Số tiền/ })).toBeVisible();
  await expect(page.getByText("Đã cộng 100 Credits")).toBeVisible();
});

test("payment filter keeps historical product codes even with identical current credits", () => {
  const options = paymentProductOptions([{ productReference: "A", walletCredit: 400 }, { productReference: "B", walletCredit: 400 }],
    "C", ["A", "B", "C", "D"]);
  expect(options.map(row => row.value)).toEqual(["A", "B", "C", "D"]);
  expect(new Set(options.map(row => row.text)).size).toBe(4);
  expect(options[3].text).toContain("D");
});

test("historical payment labels use stored Credits when the current catalog changes", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: true, changedPack: true } });
  try {
    await page.goto("/admin/payments");
    await page.getByRole("button", { name: "Lọc Gói nạp hoặc vật phẩm" }).click();
    const option = page.getByRole("option", { name: /Gói 400 Credits hiện tại.*RECONCILIATION_PACK/ });
    await expect(option).toHaveCount(1);
    await option.locator("..").selectOption("RECONCILIATION_PACK");
    await page.getByRole("dialog", { name: "Lọc Gói nạp hoặc vật phẩm" }).getByRole("button", { name: "Áp dụng bộ lọc" }).click();
    await expect(page).toHaveURL(/productReference=RECONCILIATION_PACK/);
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

test("admin receipts open the exact holding and inventory filters use ownership status", async ({ page, request }) => {
  await request.post(fixture, { data: { fulfilled: true } });
  const inventory = `/admin/users/${player}?tab=inventory`;
  const target = page.locator("#inventory-item");
  const accountTabs = page.getByRole("navigation", { name: "Mục tài khoản" });
  const filters = page.getByRole("navigation", { name: "Lọc kho đồ" });
  const list = page.getByRole("list", { name: "Vật phẩm trong kho" });
  const names = list.locator("li p.font-semibold").filter({ hasNotText: /Đã trả/ });

  await page.goto("/admin/wallet-transactions/" + purchaseReceipt);
  await page.getByRole("link", { name: "Xem vật phẩm trong kho đồ" }).click();
  await expect(page).toHaveURL(inventory + "&walletTransactionId=" + purchaseReceipt + "#inventory-item");
  await expect(accountTabs.getByRole("link", { name: "Kho đồ" })).toHaveAttribute("aria-current", "page");
  await expect(target).toContainText("Limited Coat");
  await expect(target).toContainText("Đã trả 50 Credits");
  await expect(target).toContainText("Đã hết hạn thuê");
  await expect(target).toBeInViewport();
  await target.getByRole("link", { name: "Xem giao dịch" }).click();
  await expect(page).toHaveURL(new RegExp("/wallet-transactions/" + purchaseReceipt));

  await page.goto("/admin/payments/" + itemPayment);
  await page.getByRole("link", { name: "Xem vật phẩm trong kho đồ" }).click();
  await expect(target).toContainText("Ghost Companion");
  await expect(target).toContainText(/Đã trả 20\.000\s*₫/);

  await filters.getByRole("link", { name: "Đã mua" }).click();
  await expect(filters.getByRole("link", { name: "Đã mua" })).toHaveAttribute("aria-current", "page");
  await expect(names).toHaveText(["Noise Maker", "Ghost Companion", "Limited Coat"]);
  await expect(list.getByText("Đã trả 0 Credits", { exact: true })).toBeVisible();
  await filters.getByRole("link", { name: "Còn hiệu lực" }).click();
  await expect(names).toHaveText(["Field Scanner", "Noise Maker", "Ghost Companion"]);
  await filters.getByRole("link", { name: "Hết hạn thuê" }).click();
  await expect(names).toHaveText(["Limited Coat"]);
  await expect(page).toHaveURL(inventory + "&inventoryFilter=expired");
  await page.reload();
  await expect(names).toHaveText(["Limited Coat"]);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

  await request.post(fixture, { data: { fulfilled: true, inventoryRenewed: true } });
  await page.goto(inventory + "&walletTransactionId=" + purchaseReceipt + "#inventory-item");
  await expect(target).toHaveText("Vật phẩm của giao dịch này không còn trong kho hiện tại.");
  await expect(list.getByText("Đã trả 75 Credits", { exact: true })).toBeVisible();
  await filters.getByRole("link", { name: "Hết hạn thuê" }).click();
  await expect(page.getByText("Không có vật phẩm phù hợp.")).toBeVisible();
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
  const creditDelay = page.getByText(/Từ xác nhận đến cộng Credits/);
  await expect(creditDelay).toHaveCount(0);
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
  await expect(creditDelay).toHaveText("Từ xác nhận đến cộng Credits · 0 giây");
  await expect(button).toHaveCount(0);
  expect((await (await request.get(fixture)).json()).data.retries).toBe(2);
  await request.post(fixture, { data: { fulfilled: true } });
});

test("admin creates, edits and disables a top-up package with attributed history", async ({ page, request }) => {
  const setup = "http://127.0.0.1:3422/__packages";
  await request.post(setup, { data: {} });
  try {
    await page.goto("/admin/payment-packages");
    const table = page.getByRole("table", { name: "Gói nạp" });
    await expect(table.getByText("Credit pack 500")).toBeVisible();
    if (process.env.ECHO_PACKAGES_DIR) await page.screenshot({ path: process.env.ECHO_PACKAGES_DIR + "/packages.png" });
    await page.getByRole("button", { name: "Thêm gói nạp" }).click();
    const dialog = page.getByRole("dialog");
    await dialog.getByLabel("Tên gói").fill("Gói cuối tuần");
    await dialog.getByLabel("Giá bán (VND)").fill("40000");
    await dialog.getByLabel("Số Credits").fill("1050");
    await dialog.getByText("Lưu gói").click();
    await page.getByRole("button", { name: "Xác nhận" }).click();
    const edit = table.getByRole("button", { name: "Chỉnh sửa Gói cuối tuần" });
    await expect(edit).toBeVisible();
    await page.goto("/topup");
    await expect(page.getByText("Gói cuối tuần")).toBeVisible();
    await expect(page.getByRole("heading", { name: "1.050 Credits" })).toBeVisible();
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto("/admin/payment-packages");
    await edit.click();
    await dialog.getByLabel("Giá bán (VND)").fill("42000");
    await dialog.getByLabel("Số Credits").fill("1100");
    await dialog.getByLabel("Mở bán").uncheck();
    if (process.env.ECHO_PACKAGES_DIR) await page.screenshot({ path: process.env.ECHO_PACKAGES_DIR + "/edit-mobile.png" });
    await dialog.getByText("Lưu gói").click();
    await page.getByRole("button", { name: "Xác nhận" }).click();
    await expect(table.getByText("Ngừng bán")).toBeVisible();
    await expect(page.getByText(/Trước · Gói cuối tuần.*40.000.*1.050/)).toBeVisible();
    await expect(page.getByText(/Sau · Gói cuối tuần.*42.000.*1.100/)).toBeVisible();
    await expect(page.locator("ol").getByText("Admin", { exact: true })).toHaveCount(2);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.goto("/topup");
    await expect(page.getByText("Gói cuối tuần")).toHaveCount(0);
    await expect(page.getByRole("heading", { name: "500 Credits" })).toBeVisible();
  } finally {
    await request.post(setup, { data: { reset: true } });
  }
});
