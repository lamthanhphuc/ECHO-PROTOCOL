import { activeVietnamWindow, fillVietnamTime } from "./support/vietnam-time";
import { expect, test } from "@playwright/test";

test("admin opens an event gift, a game claim leaves a private receipt, and stock updates", async ({ page, context, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce", { data: { requireConsent: true } });
  const token = (role: "PLAYER" | "ADMIN") => ["fixture", Buffer.from(JSON.stringify({
    sub: role === "ADMIN" ? "commerce-admin-fixture" : "commerce-fixture", unique_name: role, role,
    exp: Math.floor(Date.now() / 1000) + 3600,
  })).toString("base64url"), "fixture"].join(".");
  const useAccount = (role: "PLAYER" | "ADMIN") => context.addCookies([
    { name: "echo_session", value: token(role), url: "http://127.0.0.1:3421" },
  ]);

  await useAccount("ADMIN");
  const { starts, ends } = activeVietnamWindow();
  await page.goto("/admin/event-gifts");
  const tabs = page.getByRole("navigation", { name: "Sự kiện và ưu đãi" });
  await expect(tabs.getByRole("link", { name: "Quà sự kiện" })).toHaveAttribute("aria-current", "page");
  await tabs.getByRole("link", { name: "Ưu đãi giờ vàng" }).click();
  await expect(page).toHaveURL(/\/admin\/shop-promotions$/);
  await expect(tabs.getByRole("link", { name: "Ưu đãi giờ vàng" })).toHaveAttribute("aria-current", "page");
  await page.reload();
  await expect(tabs.getByRole("link", { name: "Ưu đãi giờ vàng" })).toHaveAttribute("aria-current", "page");
  await page.goBack();
  await expect(tabs.getByRole("link", { name: "Quà sự kiện" })).toHaveAttribute("aria-current", "page");
  await page.goForward();
  await expect(tabs.getByRole("link", { name: "Ưu đãi giờ vàng" })).toHaveAttribute("aria-current", "page");
  const adminNav = page.getByRole("navigation", { name: /^Điều hướng quản trị(?: di động)?$/ });
  const mobileMenu = page.locator("summary").filter({ hasText: "Menu quản trị" });
  if (await mobileMenu.isVisible()) await mobileMenu.click();
  await expect(adminNav.getByRole("link", { name: "Sự kiện và ưu đãi", exact: true })).toHaveAttribute("aria-current", "page");
  await expect(adminNav.getByRole("link", { name: "Ưu đãi giờ vàng", exact: true })).toHaveCount(0);
  if (await mobileMenu.isVisible()) await mobileMenu.click();
  await tabs.getByRole("link", { name: "Quà sự kiện" }).click();
  const trigger = page.getByRole("button", { name: "Tạo đợt phát quà" });
  await expect(page.getByText("Chưa có đợt phát quà.")).toBeVisible();
  const recipients = page.getByText("Người nhận quà trong kỳ", { exact: true }).locator("..").locator("dd");
  await expect(recipients).toHaveText("0");
  await expect(page.getByRole("form", { name: "Tạo đợt phát quà" })).toHaveCount(0);
  await trigger.click();
  const create = page.getByRole("form", { name: "Tạo đợt phát quà" });
  await expect(create.getByRole("group", { name: "Lịch áp dụng", exact: true })).toBeVisible();
  await expect(create.getByText(/Giờ Việt Nam .*UTC\+7/)).toHaveCount(0);
  await create.getByRole("button", { name: "Hủy", exact: true }).click();
  await expect(trigger).toBeFocused();
  await trigger.click();
  await create.getByLabel("Tên tiếng Việt").fill("Quà cuối tuần");
  await create.getByLabel("Tên tiếng Anh").fill("Weekend gift");
  await create.getByLabel("Tổng suất").fill("4");
  await expect(create.getByText("200 Credits", { exact: true })).toBeVisible();
  await create.getByLabel("Tổng suất").fill("1");
  await fillVietnamTime(create, "Bắt đầu", starts);
  await fillVietnamTime(create, "Kết thúc", ends);
  const sent = page.waitForRequest(req => req.method() === "POST" && req.url().endsWith("/api/bff/admin/event-gifts"));
  await create.getByRole("button", { name: "Tạo đợt", exact: true }).click();
  expect((await sent).postDataJSON()).toMatchObject({
    startsAtUtc: new Date(starts.slice(0, 16) + ":00+07:00").toISOString(),
    endsAtUtc: new Date(ends.slice(0, 16) + ":00+07:00").toISOString(),
  });
  const row = page.getByRole("table", { name: "Danh sách phát quà" }).getByRole("row").filter({ hasText: "Quà cuối tuần" });
  await expect(row.getByText("50 Credits", { exact: true })).toBeVisible();
  await expect(row.getByText("Còn 1 suất")).toBeVisible();
  await row.getByRole("button", { name: "Chỉnh sửa" }).click();
  const edit = page.getByRole("form", { name: "Chỉnh Quà cuối tuần" });
  await edit.getByLabel("Credits mỗi suất").fill("75");
  await edit.getByRole("button", { name: "Lưu thay đổi" }).click();
  await expect(row.getByText("75 Credits", { exact: true })).toBeVisible();

  const claim = await request.post("http://127.0.0.1:3422/api/player/me/event-gifts/76c18478-a496-4312-91de-112233445566/claim", {
    headers: { Authorization: `Bearer ${token("PLAYER")}` }, data: { expectedVersion: 2 },
  });
  expect(claim.ok()).toBeTruthy();
  const { data: receipt } = await claim.json();
  expect(receipt.credits).toBe(75);
  await page.getByRole("button", { name: "Làm mới", exact: true }).click();
  await expect(row.getByText("Hết suất", { exact: true })).toBeVisible();
  await expect(row.getByText("1 / 1")).toBeVisible();
  await expect(row.getByText("Còn 0 suất")).toBeVisible();
  await expect(recipients).toHaveText("1");
  await expect(row.getByRole("cell", { name: "1", exact: true })).toBeVisible();
  const issued = row.getByRole("cell", { name: "75 Credits Trong kỳ 75 Credits" });
  await expect(issued).toBeVisible();
  await page.getByRole("combobox", { name: "Kỳ nhận quà" }).selectOption("7");
  await expect(page).toHaveURL(/event-gifts\?days=7$/);
  await expect(recipients).toHaveText("1");
  await row.getByRole("button", { name: "Chỉnh sửa" }).click();
  await edit.getByLabel("Credits mỗi suất").fill("125");
  await edit.getByRole("button", { name: "Lưu thay đổi" }).click();
  await expect(row.getByText("125 Credits", { exact: true })).toBeVisible();
  await expect(issued).toBeVisible();
  await expect(row.getByRole("link", { name: "Xem lượt nhận" })).toHaveAttribute("href", /type=EVENT_GIFT/);
  await page.getByRole("button", { name: "Lọc Tên đợt" }).click();
  await page.getByRole("dialog", { name: "Lọc Tên đợt" }).getByRole("searchbox").fill("Cuối tuần");
  await page.keyboard.press("Escape");
  await page.getByRole("button", { name: "Lọc Trạng thái" }).click();
  await page.getByRole("dialog", { name: "Lọc Trạng thái" }).getByRole("combobox").selectOption("OPEN");
  await expect(page.getByText("Không có kết quả phù hợp.")).toBeVisible();
  await page.keyboard.press("Escape");
  await page.getByRole("button", { name: "Xóa bộ lọc" }).click();
  await expect(row).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);

  await context.clearCookies();
  const receiptPath = "/wallet/ledger/" + receipt.receiptId;
  await page.goto(receiptPath);
  await expect(page).toHaveURL("/login?next=" + encodeURIComponent(receiptPath));
  await page.getByLabel("Tên đăng nhập").fill("receipt-player");
  await page.getByLabel("Mật khẩu", { exact: true }).fill("fixture-only");
  await page.getByRole("button", { name: "Đăng nhập", exact: true }).click();
  await expect(page).toHaveURL("/agreements?next=" + encodeURIComponent(receiptPath));
  const submitConsent = page.getByRole("button", { name: "Xác nhận và tiếp tục" });
  await expect(submitConsent).toBeEnabled();
  const checkboxes = page.getByRole("checkbox");
  await expect(checkboxes).toHaveCount(6);
  for (const checkbox of await checkboxes.all()) await checkbox.check();
  await submitConsent.click();
  await expect(page).toHaveURL(receiptPath);
  await expect(page.getByRole("heading", { name: "Quà cuối tuần" })).toBeVisible();
  await expect(page.getByText("100 → 175 Credits")).toBeVisible();
  await expect(page.getByText("Đã nhận 75 Credits từ quà sự kiện trong game.")).toBeVisible();
});
