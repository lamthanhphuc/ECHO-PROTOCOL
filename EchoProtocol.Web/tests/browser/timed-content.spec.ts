import { activeVietnamWindow, fillVietnamTime } from "./support/vietnam-time";
import { expect, test, type BrowserContext } from "@playwright/test";

function token(role: "ADMIN" | "PLAYER") {
  return ["fixture", Buffer.from(JSON.stringify({
    sub: role === "ADMIN" ? "commerce-admin-fixture" : "commerce-fixture",
    unique_name: role, role, exp: Math.floor(Date.now() / 1000) + 3600,
  })).toString("base64url"), "fixture"].join(".");
}

const useAccount = (context: BrowserContext, role: "ADMIN" | "PLAYER") =>
  context.addCookies([{ name: "echo_session", value: token(role), url: "http://127.0.0.1:3421" }]);

test("admin creates a skin promotion and checkout preserves the discount on the receipt", async ({ page, context, request }) => {
  const { starts, ends } = activeVietnamWindow();
  await request.post("http://127.0.0.1:3422/__commerce");
  await useAccount(context, "ADMIN");
  const auditRead = "http://127.0.0.1:3422/__audit-read";
  await request.post(auditRead, { data: { path: "/api/admin/shop-promotions", status: 503 } });
  try {
    await page.goto("/admin/shop-promotions");
    await expect(page.getByText("Chưa tải được danh sách ưu đãi. Làm mới để thử lại.")).toBeVisible();
  } finally {
    await request.post(auditRead, { data: {} });
  }
  await page.getByRole("button", { name: "Làm mới", exact: true }).click();
  await expect(page.getByText("Chưa có ưu đãi nào.")).toBeVisible();
  await page.getByRole("button", { name: "Tạo ưu đãi", exact: true }).click();
  const create = page.getByRole("form", { name: "Tạo ưu đãi" });
  await expect(create.getByRole("group", { name: "Lịch áp dụng", exact: true })).toBeVisible();
  await expect(create.getByText(/Giờ Việt Nam .*UTC\+7/)).toHaveCount(0);
  await create.getByRole("combobox", { name: "Vật phẩm" }).selectOption({ label: "Limited Coat" });
  await expect(create.getByText("100 Credits", { exact: true })).toBeVisible();
  await create.getByLabel("Giá ưu đãi (Credits)").fill("100");
  await fillVietnamTime(create, "Bắt đầu", starts);
  await fillVietnamTime(create, "Kết thúc", ends);
  await create.getByRole("button", { name: "Tạo ưu đãi" }).click();
  await expect(create.getByRole("alert")).toHaveText("Giá ưu đãi phải thấp hơn giá thường hiện tại.");
  await create.getByLabel("Giá ưu đãi (Credits)").fill("70");
  await expect(create.getByText("30%", { exact: true })).toBeVisible();
  await create.getByRole("button", { name: "Tạo ưu đãi" }).click();
  const row = page.getByRole("table", { name: "Danh sách ưu đãi" }).getByRole("row").filter({ hasText: "Limited Coat" });
  await expect(row.getByText("Giá thường hiện tại 100 Credits")).toBeVisible();
  await expect(row.getByText("70 Credits · Giảm 30%")).toBeVisible();
  await expect(row.getByText("Đang diễn ra", { exact: true })).toBeVisible();
  await expect(row.getByText("0 lượt mua", { exact: true })).toBeVisible();
  await expect(row.getByText("2 → 0", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Lọc Thời gian" }).click();
  const time = page.getByRole("dialog", { name: "Lọc Thời gian" });
  await time.getByLabel("Từ ngày", { exact: true }).fill("01/01/2099");
  await time.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect(page.getByText("Không có kết quả phù hợp.")).toBeVisible();
  await page.getByRole("button", { name: "Xóa bộ lọc" }).click();
  await expect(row).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);

  await useAccount(context, "PLAYER");
  await page.goto("/shop");
  await expect(page.getByText(/100 → 70 Credits/)).toBeVisible();
  await expect(page.getByText(/Giờ vàng còn \d/)).toBeVisible();

  const quote = "**/api/bff/player/purchase/quote?*";
  await page.getByRole("button", { name: "Mua", exact: true }).last().click();
  const confirm = page.getByRole("button", { name: "Xác nhận mua", exact: true });
  await expect(confirm).toBeVisible();
  await page.route(quote, async (route) => {
    const response = await route.fetch();
    const result = await response.json();
    await route.fulfill({ response, json: { ...result, data: { ...result.data, price: 100, promotion: null } } });
  });
  let purchaseCount = 0;
  page.on("request", (sent) => {
    if (sent.method() === "POST" && sent.url().endsWith("/api/bff/player/purchase")) purchaseCount++;
  });
  await confirm.click();
  await expect(page.getByRole("status").filter({ hasText: "Giá hoặc số suất vừa thay đổi" })).toBeVisible();
  await expect(page.getByRole("link", { name: "100 Credits", exact: true }).or(
    page.getByRole("group", { name: "Số dư Credits" }).getByText("100 Credits", { exact: true }))).toBeVisible();
  expect(purchaseCount).toBe(0);
  await page.unroute(quote);
  await page.getByRole("button", { name: "Mua", exact: true }).last().click();
  await confirm.click();
  await expect(page.getByRole("link", { name: "30 Credits", exact: true }).or(
    page.getByRole("group", { name: "Số dư Credits" }).getByText("30 Credits", { exact: true }))).toBeVisible();
  await page.goto("/inventory?source=purchased");
  await page.getByRole("link", { name: "Xem giao dịch" }).click();
  await expect(page.getByText(/Giá gốc 100 Credits.*Giảm 30 Credits.*Đã trả 70 Credits/)).toBeVisible();

  await useAccount(context, "ADMIN");
  await page.goto("/admin/shop-promotions");
  await expect(row.getByText("1 lượt mua", { exact: true })).toBeVisible();
  await expect(row.getByText("Đã trả 70 Credits", { exact: true })).toBeVisible();
  await expect(row.getByText("Giảm 30 Credits", { exact: true })).toBeVisible();
  await expect(row.getByText("2 → 1", { exact: true })).toBeVisible();
  await expect(row.getByText("Giảm 50%", { exact: true })).toBeVisible();
});

test("announcement rejection explains the cause and keeps the draft", async ({ page, context, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce");
  await useAccount(context, "ADMIN");
  await page.goto("/admin/announcements?create=1");
  const form = page.getByRole("form", { name: "Đăng thông báo" });
  const { starts, ends } = activeVietnamWindow();
  await form.getByLabel("Tiêu đề tiếng Việt").fill("Lịch sự kiện");
  await form.getByLabel("Tiêu đề tiếng Anh").fill("Event");
  await form.getByLabel("Nội dung tiếng Việt").fill("Khám phá");
  await form.getByLabel("Nội dung tiếng Anh").fill("Explore");
  await fillVietnamTime(form, "Bắt đầu", starts);
  await fillVietnamTime(form, "Kết thúc", ends);
  for (const [status, message] of [
    [400, "Nội dung hoặc thời gian chưa hợp lệ."],
    [400, "Chọn quà sự kiện có thời gian trùng với lịch thông báo."],
    [409, "Thông báo đã thay đổi. Hãy tải lại."],
  ] as const) {
    await page.route("**/api/bff/admin/announcements", route =>
      route.fulfill({ status, json: { success: false, message } }), { times: 1 });
    await form.getByRole("button", { name: "Đăng thông báo" }).click();
    await expect(form.getByRole("alert")).toHaveText(message);
    await expect(form.getByLabel("Tiêu đề tiếng Việt")).toHaveValue("Lịch sự kiện");
  }
});

test("admin publishes a bilingual game announcement and sees when it is read", async ({ page, context, request }) => {
  const { starts, ends } = activeVietnamWindow();
  await request.post("http://127.0.0.1:3422/__commerce");
  await useAccount(context, "ADMIN");
  const seededGift = await context.request.post("/api/bff/admin/event-gifts", {
    headers: { Origin: "http://127.0.0.1:3421" },
    data: { titleVi: "Quà Khám phá", titleEn: "Expedition gift", credits: 50, quantity: 1,
      startsAtUtc: starts + "+07:00", endsAtUtc: ends + "+07:00" },
  });
  expect(seededGift.ok()).toBeTruthy();
  const { data: gift } = await seededGift.json();
  await page.goto("/admin/announcements");
  await page.getByRole("button", { name: "Đăng thông báo", exact: true }).click();
  const publish = page.getByRole("form", { name: "Đăng thông báo" });
  await publish.getByLabel("Quà sự kiện liên kết").selectOption({ label: "Quà Khám phá" });
  await publish.getByRole("checkbox", { name: /Khóa tạo phòng và bắt đầu trận/ }).check();
  await publish.getByLabel("Tiêu đề tiếng Việt").fill("Khám phá cuối tuần");
  await publish.getByLabel("Tiêu đề tiếng Anh").fill("Weekend Expedition");
  await publish.getByLabel("Nội dung tiếng Việt").fill("Tập hợp trong phòng chờ.");
  await publish.getByLabel("Nội dung tiếng Anh").fill("Meet in the lobby.");
  await fillVietnamTime(publish, "Bắt đầu", starts);
  await fillVietnamTime(publish, "Kết thúc", ends);
  await publish.getByRole("button", { name: "Đăng thông báo" }).click();
  const maintenance = page.getByRole("dialog", { name: "Áp dụng lịch bảo trì" });
  await expect(maintenance).toContainText("người chơi không thể tạo phòng hoặc bắt đầu trận");
  await maintenance.getByRole("button", { name: "Hủy", exact: true }).click();
  await expect(publish.getByLabel("Tiêu đề tiếng Việt")).toHaveValue("Khám phá cuối tuần");
  await publish.getByRole("button", { name: "Đăng thông báo" }).click();
  await maintenance.getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByRole("table", { name: "Danh sách thông báo" })).toContainText("Khám phá cuối tuần");

  const headers = { Authorization: `Bearer ${token("PLAYER")}` };
  const list = await request.get("http://127.0.0.1:3422/api/player/me/announcements", { headers });
  const { data: [notice] } = await list.json();
  expect(notice.bodyEn).toBe("Meet in the lobby.");
  expect(notice.eventGiftId).toBe(gift.id);
  expect(notice.blocksNewMatches).toBe(true);
  expect(notice.isRead).toBe(false);
  const receipt = await request.post(`http://127.0.0.1:3422/api/player/me/announcements/${notice.id}/read`, {
    headers, data: { expectedVersion: notice.version },
  });
  expect(receipt.ok()).toBeTruthy();
  await page.getByRole("button", { name: "Tải lại lượt đọc" }).click();
  await expect(page.getByRole("row", { name: /Khám phá cuối tuần/ }).getByRole("cell", { name: "1", exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Xem trước · Khám phá cuối tuần" }).click();
  const preview = page.getByRole("dialog", { name: "Xem trước · Khám phá cuối tuần" });
  await expect(preview).toContainText("Meet in the lobby.");
  await preview.getByRole("button", { name: "Đóng", exact: true }).click();

  const auditRead = "http://127.0.0.1:3422/__audit-read";
  await request.post(auditRead, { data: { path: "/api/admin/event-gifts", status: 503 } });
  try {
    await page.reload();
    await expect(page.getByRole("table", { name: "Danh sách thông báo" })).toContainText("Khám phá cuối tuần");

    const editPath = "/api/bff/admin/announcements/" + notice.id;
    await page.route("**" + editPath, route => route.fulfill({ json: { success: true, data: { id: notice.id } } }));
    await page.getByRole("button", { name: "Chỉnh sửa · Khám phá cuối tuần" }).click();
    const edit = page.getByRole("form", { name: "Chỉnh sửa thông báo" });
    const giftSelect = edit.getByLabel("Quà sự kiện liên kết");
    await expect(giftSelect).toBeDisabled();
    await expect(giftSelect).toHaveValue(gift.id);
    await expect(edit.getByText("Chưa tải được danh sách quà. Bạn vẫn có thể lưu thông báo.")).toBeVisible();
    const save = page.waitForRequest(sent => sent.method() === "POST" && new URL(sent.url()).pathname === editPath);
    await edit.getByRole("button", { name: "Lưu thay đổi" }).click();
    await maintenance.getByRole("button", { name: "Xác nhận", exact: true }).click();
    expect((await save).postDataJSON().eventGiftId).toBe(gift.id);
    await expect(page.getByText("Đã lưu thông báo.", { exact: true })).toBeVisible();

    await page.getByRole("button", { name: "Đăng thông báo", exact: true }).click();
    await expect(publish.getByLabel("Quà sự kiện liên kết")).toBeDisabled();
    await publish.getByLabel("Tiêu đề tiếng Việt").fill("Tin mới");
    await publish.getByLabel("Tiêu đề tiếng Anh").fill("News");
    await publish.getByLabel("Nội dung tiếng Việt").fill("Hẹn gặp trong game.");
    await publish.getByLabel("Nội dung tiếng Anh").fill("See you in the game.");
    await fillVietnamTime(publish, "Bắt đầu", starts);
    await fillVietnamTime(publish, "Kết thúc", ends);
    const create = page.waitForRequest(sent => sent.method() === "POST" && new URL(sent.url()).pathname === "/api/bff/admin/announcements");
    await publish.getByRole("button", { name: "Đăng thông báo" }).click();
    expect((await create).postDataJSON().eventGiftId).toBeNull();
    await expect(page.getByRole("table", { name: "Danh sách thông báo" })).toContainText("Tin mới");
  } finally {
    await request.post(auditRead, { data: {} });
  }
});
